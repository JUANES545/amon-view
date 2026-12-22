using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace WindowScatter;

internal enum SessionAccess { UserInstall, StandardAccount, ConfirmInApp, PolicyUnavailable, CanRestart, Administrator }
internal enum SessionLaunch { Standard, Manual, Restart }

internal static class AdministratorSession
{
    private const string Switch = "--administrator-session";
    internal const string AlreadyRunning = "Only one copy of Amon View can run at a time. Right-click its tray icon and choose Quit, then open Amon View (Protected) from Start. In Settings > General, choose Restart as administrator.";
    private const byte Ready = 1, Commit = 2, Accepted = 3;
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);
    private static string Marker(string endpoint) => endpoint + ".Administrator";
    private static string Channel(string endpoint, Guid ticket) => $"{Marker(endpoint)}.{ticket:N}";

    internal static SessionAccess Access { get; private set; }
    internal static bool Elevated => Access == SessionAccess.Administrator;

    internal static SessionLaunch ClassifyLaunch(int type, bool elevated, string[] args)
    {
        if (!elevated)
        {
            if (type == 2 || args.Contains(Switch)) throw new InvalidOperationException("Windows did not start an administrator session.");
            return SessionLaunch.Standard;
        }
        if (type != 2)
            throw new InvalidOperationException("Administrator sessions require a split-token Windows administrator with UAC enabled.");
        if (args.Length == 0 || SettingsActivation.IsRequested(args)) return SessionLaunch.Manual;
        if (TryParse(args, out _, out _)) return SessionLaunch.Restart;
        throw new InvalidOperationException("Start Amon View (Protected) from Start without extra arguments.");
    }

    internal static SessionLaunch Initialize(string[] args)
    {
        using var identity = WindowsIdentity.GetCurrent();
        int type = TokenValue(identity.AccessToken, 18); // TokenElevationType
        bool elevated = TokenValue(identity.AccessToken, 20) != 0; // TokenElevation
        var launch = ClassifyLaunch(type, elevated, args);
        if (launch != SessionLaunch.Standard)
        {
            ProtectedInstallation.VerifiedExecutable();
            if (ReadConsentPolicy(type) != SessionAccess.Administrator || !SameInteractiveUser(identity))
                throw new InvalidOperationException("Use the signed-in Windows administrator account in its own desktop session with UAC enabled.");
            if (launch == SessionLaunch.Restart)
            {
                if (!IsReserved(SettingsActivation.EndpointName()) || !TryParse(args, out int parentId, out _))
                    throw new InvalidOperationException("This restart request is no longer active. Try again from Settings > General.");
                using var parent = VerifyParent(parentId);
            }
            Access = SessionAccess.Administrator;
            return launch;
        }
        try
        {
            Access = ProtectedInstallation.IsRegistered() ? ReadConsentPolicy(type) : SessionAccess.UserInstall;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            Trace.TraceWarning($"Protected setup registration unavailable: 0x{error.HResult:X8}.");
            Access = SessionAccess.UserInstall;
        }
        return launch;
    }

    // A manual runas has no parent ticket. Check the desktop owner's token, not the elevated environment.
    private static bool SameInteractiveUser(WindowsIdentity identity)
    {
        nint shell = GetShellWindow();
        if (!Environment.UserInteractive || shell == 0 || GetWindowThreadProcessId(shell, out uint pid) == 0)
            return false;
        using var process = OpenProcess(0x1000, false, pid); // PROCESS_QUERY_LIMITED_INFORMATION
        return SameStandardAccount(process, identity) &&
            GetShellWindow() == shell && GetWindowThreadProcessId(shell, out uint current) != 0 && current == pid;
    }

    private static bool SameStandardAccount(SafeProcessHandle process, WindowsIdentity identity)
    {
        if (process.IsInvalid || !OpenProcessToken(process, 8, out var token)) return false;
        using (token)
        using (var owner = new WindowsIdentity(token.DangerousGetHandle()))
        {
            int session = TokenValue(identity.AccessToken, 12); // TokenSessionId
            return MatchesDesktop(identity.User, session, owner.User, TokenValue(token, 12), TokenValue(token, 18)) &&
                TokenValue(token, 20) == 0;
        }
    }

    internal static SafeProcessHandle VerifyParent(int parentId)
    {
        using var identity = WindowsIdentity.GetCurrent();
        var parent = OpenProcess(0x1000, false, (uint)parentId);
        try
        {
            var path = new System.Text.StringBuilder(32768);
            int length = path.Capacity;
            if (!SameStandardAccount(parent, identity) ||
                !QueryFullProcessImageNameW(parent, 0, path, ref length) ||
                !string.Equals(path.ToString(), Environment.ProcessPath, StringComparison.OrdinalIgnoreCase))
                throw new IOException("The restart must come from the same protected installation, account and desktop session.");
            return parent;
        }
        catch
        {
            parent.Dispose();
            throw;
        }
    }

    internal static bool MatchesDesktop(SecurityIdentifier? user, int session, SecurityIdentifier? owner, int desktopSession, int type) =>
        type == 3 && session > 0 && session == desktopSession && user != null && owner != null && user.Equals(owner);

    internal static SessionAccess Classify(int type, object? uac, object? prompt)
    {
        if (type is not (2 or 3)) return SessionAccess.StandardAccount;
        if (uac is not 1 || prompt is not int value || value is < 0 or > 5) return SessionAccess.PolicyUnavailable;
        if (type == 2) return SessionAccess.Administrator;
        return value == 0 ? SessionAccess.ConfirmInApp : SessionAccess.CanRestart;
    }

    internal static bool CanRequest(SessionAccess access) => access is SessionAccess.CanRestart or SessionAccess.ConfirmInApp;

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

    internal static (Mutex Instance, Mutex Reservation) ClaimManual(string endpoint)
    {
        var marker = new Mutex(false, Marker(endpoint), new NamedWaitHandleOptions(), out bool reserved);
        try
        {
            if (!reserved) throw new InvalidOperationException(AlreadyRunning);
            var instance = new Mutex(true, endpoint, new NamedWaitHandleOptions(), out bool created);
            if (created) return (instance, marker);
            instance.Dispose();
            throw new InvalidOperationException(AlreadyRunning);
        }
        catch
        {
            marker.Dispose();
            throw;
        }
    }

    // No resident helper. The standard instance owns both the registration and
    // this one-use rendezvous until its verified replacement has finished preflight.
    internal static async Task RestartAsync(nint owner, CancellationToken stop)
    {
        if (!CanRequest(Access) || owner == 0)
            throw new InvalidOperationException("This installation cannot request an administrator session.");
        string endpoint = SettingsActivation.EndpointName();
        using var marker = new Mutex(false, Marker(endpoint), new NamedWaitHandleOptions(), out bool created);
        if (!created) throw new InvalidOperationException("An administrator session is already starting.");
        var ticket = Guid.NewGuid();
        using var pipe = new NamedPipeServerStream(Channel(endpoint, ticket), PipeDirection.InOut, 1,
            PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        using var child = await Task.Run(() => RequestConsent(owner, ticket, stop), stop);
        await WaitForReplacementAsync(pipe, child, stop);
    }

    internal static async Task WaitForReplacementAsync(NamedPipeServerStream pipe, Process child, CancellationToken stop)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stop);
        // Allow time for the user's decision, but stop waiting immediately on refusal.
        deadline.CancelAfter(TimeSpan.FromMinutes(2));
        using (var waiting = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token))
        {
            var connection = pipe.WaitForConnectionAsync(waiting.Token);
            var exit = child.WaitForExitAsync(waiting.Token);
            var completed = await Task.WhenAny(connection, exit);
            waiting.Cancel();
            await completed;
            if (completed == exit)
            {
                if (child.ExitCode == 1223) throw new Win32Exception(1223);
                throw new IOException("The administrator process closed before the restart.");
            }
        }
        deadline.CancelAfter(Timeout);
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
        if (!CanRequest(access) || !SameInteractiveUser(identity))
            throw new InvalidOperationException("Use the signed-in Windows administrator account with UAC enabled.");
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
            // Keep the verified process object alive through the pipe PID check.
            using var parent = VerifyParent(parentId);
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

    internal static async Task ConfirmAsync(string name, int parentId)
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
    [DllImport("user32.dll")]
    private static extern nint GetShellWindow();
    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint window, out uint pid);
    [DllImport("kernel32.dll")]
    private static extern SafeProcessHandle OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern bool QueryFullProcessImageNameW(SafeProcessHandle process, uint flags, System.Text.StringBuilder path, ref int length);
    [DllImport("advapi32.dll")]
    private static extern bool OpenProcessToken(SafeProcessHandle process, uint access, out SafeAccessTokenHandle token);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe, out uint process);
}
