#if RUST_HYBRID_UI
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace WindowScatter;

internal static class RustSettingsActivation
{
    [DllImport(RustOverviewLibrary.Name, ExactSpelling = true)]
    private static extern uint amon_instance_claim(SafeWaitHandle mutex, out int owned);
    [DllImport(RustOverviewLibrary.Name, ExactSpelling = true)]
    private static extern uint amon_activation_request(SafePipeHandle pipe, SafeWaitHandle stop, out int warning);
    [DllImport(RustOverviewLibrary.Name, ExactSpelling = true)]
    private static extern uint amon_activation_receive(SafePipeHandle pipe, SafeWaitHandle stop, uint session, out int dispatch);
    [DllImport(RustOverviewLibrary.Name, ExactSpelling = true)]
    private static extern uint amon_activation_ack(SafePipeHandle pipe, SafeWaitHandle stop);

    internal static bool TryAcquire(Mutex mutex)
    {
        Check(amon_instance_claim(mutex.SafeWaitHandle, out int owned));
        return owned != 0;
    }

    internal static void Request(SafePipeHandle pipe, CancellationToken token)
    {
        uint error = amon_activation_request(pipe, token.WaitHandle.SafeWaitHandle, out int warning);
        if (warning == 1) Trace.TraceWarning("Windows did not identify the running Amon View instance for foreground activation.");
        if (warning == 2) Trace.TraceWarning("Windows did not grant the running Amon View instance foreground permission.");
        Check(error, token);
    }

    internal static bool Receive(SafePipeHandle pipe, uint session, CancellationToken token)
    {
        Check(amon_activation_receive(pipe, token.WaitHandle.SafeWaitHandle, session, out int dispatch), token);
        return dispatch != 0;
    }

    internal static void Acknowledge(SafePipeHandle pipe, CancellationToken token) =>
        Check(amon_activation_ack(pipe, token.WaitHandle.SafeWaitHandle), token);

    private static void Check(uint error, CancellationToken token = default)
    {
        if (error == 0) return;
        if (error == 995) token.ThrowIfCancellationRequested();
        throw new IOException($"Could not complete the Amon View activation operation (Windows error {error}).");
    }
}
#endif
