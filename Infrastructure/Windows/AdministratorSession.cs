using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace WindowScatter;

internal enum SessionAccess { UserInstall, StandardAccount, SilentElevation, PolicyUnavailable, CanRestart, Administrator }

internal static class AdministratorSession
{
    private const string Switch = "--administrator-session";
    internal const string SilentElevationMessage = "Windows is configured to elevate without prompting. Enable UAC notifications in Windows and reopen Amon View to use this option.";
    private const byte Ready = 1, Commit = 2, Accepted = 3;
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);
    private static string Marker(string endpoint) => endpoint + ".Administrator";
    private static string Channel(string endpoint, Guid ticket) => $"{Marker(endpoint)}.{ticket:N}";

    internal static SessionAccess Access { get; private set; }
    internal static bool Elevated => Access == SessionAccess.Administrator;

    internal static void Initialize(string[] args)
    {
        using var identity = WindowsIdentity.GetCurrent();
        int type = TokenValue(identity.AccessToken, 18); // TokenElevationType
        bool elevated = TokenValue(identity.AccessToken, 20) != 0; // TokenElevation
        if (elevated)
        {
            if (type != 2 || !TryParse(args, out _, out _) || !IsReserved(SettingsActivation.EndpointName()))
                throw new InvalidOperationException("Open Amon View normally, then use Settings > General to request an administrator session.");
            ProtectedInstallation.VerifiedExecutable();
            Access = SessionAccess.Administrator;
            return;
        }
        if (args.Contains(Switch))
            throw new InvalidOperationException("Windows did not start an administrator session.");
        try
        {
            Access = ProtectedInstallation.IsRegistered() ? ReadConsentPolicy(type) : SessionAccess.UserInstall;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            Trace.TraceWarning($"Protected setup registration unavailable: 0x{error.HResult:X8}.");
            Access = SessionAccess.UserInstall;
        }
    }

    internal static SessionAccess Classify(int type, object? uac, object? prompt)
    {
        if (type != 3) return SessionAccess.StandardAccount;
        if (uac is not 1) return SessionAccess.PolicyUnavailable;
        return prompt switch
        {
            0 => SessionAccess.SilentElevation,
            int value when value is >= 1 and <= 5 => SessionAccess.CanRestart,
            _ => SessionAccess.PolicyUnavailable
        };
    }

    private static SessionAccess ReadConsentPolicy(int type)
    {
        try
        {
            using var policy = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System");
            return Classify(type, policy?.GetValue("EnableLUA"), policy?.GetValue("ConsentPromptBehaviorAdmin"));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            Trace.TraceWarning($"Windows consent policy unavailable: 0x{error.HResult:X8}.");
            return SessionAccess.PolicyUnavailable;
        }
    }

    private static int TokenValue(SafeAccessTokenHandle token, int field)
    {
        if (!GetTokenInformation(token, field, out int value, sizeof(int), out int length) || length != sizeof(int))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Windows could not verify the Amon View access level.");
        return value;
    }

    internal static bool TryParse(string[] args, out int pid, out Guid ticket)
    {
        pid = 0;
        ticket = default;
        return args is [Switch, var id, var nonce] && int.TryParse(id, System.Globalization.NumberStyles.None,
            System.Globalization.CultureInfo.InvariantCulture, out pid) && pid > 0 &&
            Guid.TryParseExact(nonce, "N", out ticket) && ticket != Guid.Empty;
    }

    internal static bool IsReserved(string endpoint)
    {
        if (!Mutex.TryOpenExisting(Marker(endpoint), new NamedWaitHandleOptions(), out var marker)) return false;
        marker.Dispose();
        return true;
    }

    // No resident helper. The standard instance owns both the registration and
    // this one-use rendezvous until its verified replacement has finished preflight.
    internal static async Task RestartAsync(nint owner, CancellationToken stop)
    {
        if (Access != SessionAccess.CanRestart || owner == 0)
            throw new InvalidOperationException("This installation cannot request an administrator session.");
        string endpoint = SettingsActivation.EndpointName();
        using var marker = new Mutex(false, Marker(endpoint), new NamedWaitHandleOptions(), out bool created);
        if (!created) throw new InvalidOperationException("An administrator session is already starting.");
        var ticket = Guid.NewGuid();
        using var pipe = new NamedPipeServerStream(Channel(endpoint, ticket), PipeDirection.InOut, 1,
            PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        using var child = await Task.Run(() => RequestConsent(owner, ticket, stop), stop);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stop);
        deadline.CancelAfter(Timeout);
        await pipe.WaitForConnectionAsync(deadline.Token);
        if (!GetNamedPipeClientProcessId(pipe.SafePipeHandle, out uint client) || client != child.Id || child.HasExited)
            throw new IOException("Windows could not verify the new Amon View process.");
        await ExpectAsync(pipe, Ready, deadline.Token);
        await pipe.WriteAsync(new byte[] { Commit }, deadline.Token);
        await ExpectAsync(pipe, Accepted, deadline.Token);
        if (child.HasExited) throw new IOException("The administrator process exited before the restart.");
    }

    private static Process RequestConsent(nint owner, Guid ticket, CancellationToken stop)
    {
        string executable = ProtectedInstallation.VerifiedExecutable();
        using var identity = WindowsIdentity.GetCurrent();
        var access = ReadConsentPolicy(TokenValue(identity.AccessToken, 18));
        if (access != SessionAccess.CanRestart)
            throw new InvalidOperationException(access == SessionAccess.SilentElevation ? SilentElevationMessage :
                "Windows must require interactive consent for this session.");
        stop.ThrowIfCancellationRequested();
        return Process.Start(new ProcessStartInfo(executable)
        {
            UseShellExecute = true, Verb = "runas", WorkingDirectory = AppContext.BaseDirectory,
            ErrorDialogParentHandle = owner, ArgumentList = { Switch, Environment.ProcessId.ToString(), ticket.ToString("N") }
        }) ?? throw new InvalidOperationException("Windows did not start Amon View.");
    }

    internal static (Mutex Instance, Mutex Reservation) TakeOver(string[] args, string endpoint)
    {
        if (!Elevated || !TryParse(args, out int parentId, out var ticket))
            throw new InvalidOperationException("A standard Amon View session must request the restart.");
        var marker = Mutex.OpenExisting(Marker(endpoint), new NamedWaitHandleOptions());
        Mutex? instance = null;
        bool owned = false;
        try
        {
            instance = Mutex.OpenExisting(endpoint, new NamedWaitHandleOptions());
            ConfirmAsync(Channel(endpoint, ticket), parentId).GetAwaiter().GetResult();
            // Mutex ownership stays on the WPF thread. The old instance releases
            // this exact object only after removing its tray, shortcuts and pipe.
            try { owned = instance.WaitOne(Timeout); }
            catch (AbandonedMutexException) { owned = true; }
            if (!owned) throw new IOException("The standard instance did not finish closing.");
            return (instance, marker);
        }
        finally
        {
            if (!owned) { instance?.Dispose(); marker.Dispose(); }
        }
    }

    private static async Task ConfirmAsync(string name, int parentId)
    {
        using var deadline = new CancellationTokenSource(Timeout);
        using var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut,
            PipeOptions.Asynchronous, TokenImpersonationLevel.Anonymous);
        await pipe.ConnectAsync(deadline.Token).ConfigureAwait(false);
        // CurrentUserOnly on a .NET client compares token *owners*. A split
        // administrator's elevated owner can be Administrators, not their user SID.
        using var identity = WindowsIdentity.GetCurrent();
        if (identity.User == null || !identity.User.Equals(pipe.GetAccessControl().GetOwner(typeof(SecurityIdentifier))))
            throw new IOException("The Amon View restart channel changed.");
        SettingsActivation.VerifyServer(pipe.SafePipeHandle, parentId);
        await pipe.WriteAsync(new byte[] { Ready }, deadline.Token).ConfigureAwait(false);
        await ExpectAsync(pipe, Commit, deadline.Token).ConfigureAwait(false);
        await pipe.WriteAsync(new byte[] { Accepted }, deadline.Token).ConfigureAwait(false);
    }

    private static async Task ExpectAsync(Stream stream, byte expected, CancellationToken token)
    {
        var value = new byte[1];
        await stream.ReadExactlyAsync(value, token).ConfigureAwait(false);
        if (value[0] != expected) throw new IOException("Amon View did not confirm the requested restart.");
    }

    internal static bool IsFailure(Exception error) => error is Win32Exception or IOException or InvalidOperationException or
        UnauthorizedAccessException or System.Security.SecurityException or OperationCanceledException or
        WaitHandleCannotBeOpenedException or ArgumentException or NotSupportedException;

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool GetTokenInformation(SafeAccessTokenHandle token, int field, out int data, int size, out int length);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe, out uint process);
}
