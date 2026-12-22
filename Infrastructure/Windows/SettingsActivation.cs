using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;

namespace WindowScatter;

internal static class SettingsActivation
{
#if !RUST_HYBRID_UI
    private const byte Signal = 1;
#endif
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    internal static bool IsRequested(string[] args) => args is ["--settings"];

    internal static string EndpointName()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return $"MissionView.E983258E-4F39-4514-96FD-BCC8D270BAAF.Settings.{identity.User!.Value}.{SessionId()}";
    }

    internal static void VerifyServer(SafePipeHandle pipe, int? expected = null)
    {
        if (!GetNamedPipeServerProcessId(pipe, out uint pid) || pid == 0 || pid > int.MaxValue ||
            expected.HasValue && pid != expected.Value) throw new IOException("The Amon View activation channel changed.");
        try
        {
            using var server = Process.GetProcessById((int)pid);
            if (server.SessionId != SessionId() || Environment.ProcessPath is not { } current ||
                !string.Equals(server.MainModule?.FileName, current, StringComparison.OrdinalIgnoreCase))
                throw new IOException("Another copy of Amon View is running.");
        }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or InvalidOperationException or
            ArgumentException or NotSupportedException)
        {
            throw new IOException("Could not identify the Amon View activation server.", error);
        }
    }

    internal static async Task RequestAsync(string name)
    {
        using var timeout = new CancellationTokenSource(Timeout);
        using var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly, TokenImpersonationLevel.Identification);
        await pipe.ConnectAsync(timeout.Token).ConfigureAwait(false);
#if AMON_PRODUCTION
        VerifyServer(pipe.SafePipeHandle);
#endif

#if RUST_HYBRID_UI
        await Task.Run(() => RustSettingsActivation.Request(pipe.SafePipeHandle, timeout.Token)).ConfigureAwait(false);
#else
        // Transfer only the foreground permission Windows granted this launch, if any.
        if (!GetNamedPipeServerProcessId(pipe.SafePipeHandle, out uint pid) || pid == 0)
            Trace.TraceWarning("Windows did not identify the running Amon View instance for foreground activation.");
        else if (pid != (uint)Environment.ProcessId && !AllowSetForegroundWindow(pid))
            Trace.TraceWarning("Windows did not grant the running Amon View instance foreground permission.");

        byte[] signal = [Signal];
        await pipe.WriteAsync(signal, timeout.Token).ConfigureAwait(false);
        await pipe.ReadExactlyAsync(signal, timeout.Token).ConfigureAwait(false);
        if (signal[0] != Signal) throw new IOException("Amon View did not acknowledge the Settings request.");
#endif
    }

    internal static async Task ListenAsync(string name, Func<CancellationToken, Task> openSettings, CancellationToken stop)
    {
        int session = SessionId();
        try
        {
            while (!stop.IsCancellationRequested)
            {
                using var pipe = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync(stop).ConfigureAwait(false);
                using var request = CancellationTokenSource.CreateLinkedTokenSource(stop);
                request.CancelAfter(Timeout);
                try
                {
#if RUST_HYBRID_UI
                    if (!await Task.Run(() => RustSettingsActivation.Receive(pipe.SafePipeHandle, (uint)session, request.Token)).ConfigureAwait(false))
                        continue;
                    await openSettings(request.Token).ConfigureAwait(false);
                    await Task.Run(() => RustSettingsActivation.Acknowledge(pipe.SafePipeHandle, request.Token)).ConfigureAwait(false);
#else
                    if (!GetNamedPipeClientSessionId(pipe.SafePipeHandle, out uint clientSession) || clientSession != (uint)session)
                        continue;

                    var signal = new byte[1];
                    if (await pipe.ReadAsync(signal, request.Token).ConfigureAwait(false) != 1 || signal[0] != Signal)
                        continue;

                    await openSettings(request.Token).ConfigureAwait(false);
                    await pipe.WriteAsync(signal, request.Token).ConfigureAwait(false);
                    // Keep the connection alive until the launcher has read the acknowledgment.
                    await pipe.ReadAsync(signal, request.Token).ConfigureAwait(false);
#endif
                }
                catch (Exception error) when (!stop.IsCancellationRequested && (error is IOException or OperationCanceledException))
                {
                    Trace.TraceWarning($"Could not complete the Amon View Settings request: {Diagnostic(error, messageOnly: true)}");
                }
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Trace.TraceError($"Could not listen for Amon View Settings requests: {Diagnostic(error)}");
        }
    }

    private static int SessionId()
    {
        using var process = Process.GetCurrentProcess();
        return process.SessionId;
    }

    internal static string Diagnostic(Exception error, bool messageOnly = false)
#if RUST_HYBRID_UI
        => $"{error.GetType().Name} (0x{error.HResult:X8})";
#else
        => messageOnly ? error.Message : error.ToString();
#endif

    [DllImport("kernel32.dll")]
    private static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint processId);

#if !RUST_HYBRID_UI
    [DllImport("kernel32.dll")]
    private static extern bool GetNamedPipeClientSessionId(SafePipeHandle pipe, out uint sessionId);

    [DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(uint processId);
#endif
}
