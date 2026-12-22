using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using WindowScatter;
using Xunit;

public class SettingsActivationTests
{
    [Fact]
    public void ElevatedLaunchRequiresSplitTokenAndExactArguments()
    {
        string[] request = ["--administrator-session", "42", Guid.NewGuid().ToString("N")];
        Assert.Equal(SessionLaunch.Standard, AdministratorSession.ClassifyLaunch(3, false, ["--settings"]));
        Assert.Equal(SessionLaunch.Manual, AdministratorSession.ClassifyLaunch(2, true, []));
        Assert.Equal(SessionLaunch.Manual, AdministratorSession.ClassifyLaunch(2, true, ["--settings"]));
        Assert.Equal(SessionLaunch.Restart, AdministratorSession.ClassifyLaunch(2, true, request));
        Assert.Throws<InvalidOperationException>(() => AdministratorSession.ClassifyLaunch(3, false, request));
        Assert.Throws<InvalidOperationException>(() => AdministratorSession.ClassifyLaunch(1, true, []));
        Assert.Throws<InvalidOperationException>(() => AdministratorSession.ClassifyLaunch(2, true, ["--settings", "extra"]));
        Assert.Throws<InvalidOperationException>(() => AdministratorSession.ClassifyLaunch(2, true, [.. request, "--settings"]));
        Assert.Throws<InvalidOperationException>(() => AdministratorSession.ClassifyLaunch(2, true, ["--administrator-session"]));
    }

    [Fact]
    public void OnlyKnownPoliciesAndSplitTokensCanRequestAdministratorAccess()
    {
        Assert.Equal(SessionAccess.ConfirmInApp, AdministratorSession.Classify(3, 1, 0));
        Assert.Equal(SessionAccess.CanRestart, AdministratorSession.Classify(3, 1, 5));
        Assert.Equal(SessionAccess.StandardAccount, AdministratorSession.Classify(1, 1, 5));
        Assert.Equal(SessionAccess.PolicyUnavailable, AdministratorSession.Classify(3, 1, null));
        Assert.Equal(SessionAccess.PolicyUnavailable, AdministratorSession.Classify(3, 0, 5));
        Assert.Equal(SessionAccess.PolicyUnavailable, AdministratorSession.Classify(2, 0, 0));
        Assert.Equal(SessionAccess.PolicyUnavailable, AdministratorSession.Classify(2, 1, "0"));
    }

    [Fact]
    public void ManualLaunchNeverTakesOverAnExistingInstanceAndReleasesItsReservation()
    {
        string endpoint = $"MissionView.Fixture.{Guid.NewGuid():N}";
        using (var standard = new Mutex(false, endpoint, new NamedWaitHandleOptions()))
        {
            Assert.Throws<InvalidOperationException>(() => AdministratorSession.ClaimManual(endpoint));
            Assert.False(AdministratorSession.IsReserved(endpoint));
        }
        var (instance, marker) = AdministratorSession.ClaimManual(endpoint);
        using (instance)
        using (marker)
        {
            try
            {
                Assert.True(AdministratorSession.IsReserved(endpoint));
                Assert.Throws<InvalidOperationException>(() => AdministratorSession.ClaimManual(endpoint));
            }
            finally { instance.ReleaseMutex(); }
        }
        Assert.False(AdministratorSession.IsReserved(endpoint));
    }

    [Fact]
    public void AdministratorMustMatchTheInteractiveSplitAccountAndSession()
    {
        var user = new System.Security.Principal.SecurityIdentifier("S-1-5-21-1-2-3-1001");
        var other = new System.Security.Principal.SecurityIdentifier("S-1-5-21-1-2-3-1002");
        Assert.True(AdministratorSession.MatchesDesktop(user, 1, user, 1, 3));
        Assert.False(AdministratorSession.MatchesDesktop(user, 1, other, 1, 3));
        Assert.False(AdministratorSession.MatchesDesktop(user, 1, user, 2, 3));
        Assert.False(AdministratorSession.MatchesDesktop(user, 0, user, 0, 3));
        Assert.False(AdministratorSession.MatchesDesktop(user, 1, user, 1, 1));
        Assert.False(AdministratorSession.MatchesDesktop(user, 1, null, 1, 3));
    }

    [Theory]
    [InlineData(2)]
    [InlineData(9)]
    public async Task AdministratorHandoffRequiresAnExplicitCommitFromTheVerifiedParent(byte reply)
    {
        var name = $"MissionView.Fixture.{Guid.NewGuid():N}";
        // A hosted runner's default owner can be Administrators. Model the standard parent's user-owned pipe.
        using var identity = WindowsIdentity.GetCurrent();
        var user = Assert.IsType<SecurityIdentifier>(identity.User);
        var security = new PipeSecurity();
        security.SetOwner(user);
        security.AddAccessRule(new PipeAccessRule(user, PipeAccessRights.FullControl, AccessControlType.Allow));
        using var parent = NamedPipeServerStreamAcl.Create(name, PipeDirection.InOut, 1,
            PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 0, 0, security);
        Assert.Equal(user, parent.GetAccessControl().GetOwner(typeof(SecurityIdentifier)));
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var child = AdministratorSession.ConfirmAsync(name, Environment.ProcessId);
        await parent.WaitForConnectionAsync(stop.Token);
        var message = new byte[1];
        await parent.ReadExactlyAsync(message, stop.Token);
        Assert.Equal(1, message[0]);
        Assert.False(child.IsCompleted);
        await parent.WriteAsync(new[] { reply }, stop.Token);
        if (reply != 2)
        {
            await Assert.ThrowsAsync<System.IO.IOException>(() => child);
            return;
        }
        await parent.ReadExactlyAsync(message, stop.Token);
        Assert.Equal(3, message[0]);
        await child;
    }

    [Fact]
    public async Task RestartRefusesTheWrongClientBeforeSendingCommit()
    {
        string name = $"MissionView.Fixture.{Guid.NewGuid():N}";
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var parent = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        using var client = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous,
            TokenImpersonationLevel.Anonymous);
        using var expected = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
            System.IO.Path.Combine(Environment.SystemDirectory, "cmd.exe"))
        {
            Arguments = "/d /q /k", RedirectStandardInput = true, RedirectStandardOutput = true,
            CreateNoWindow = true, UseShellExecute = false
        })!;
        try
        {
            Assert.Throws<System.IO.IOException>(() => AdministratorSession.VerifyParent(expected.Id));
            var exchange = AdministratorSession.WaitForReplacementAsync(parent, expected, stop.Token);
            await client.ConnectAsync(stop.Token);
            var error = await Assert.ThrowsAsync<System.IO.IOException>(() => exchange);
            Assert.Contains("verify", error.Message);
        }
        finally
        {
            expected.StandardInput.Close();
            await expected.WaitForExitAsync(stop.Token);
        }
    }

    [Fact]
    public async Task RestartWaitCanBeCanceledBeforeAnyConnection()
    {
        using var parent = new NamedPipeServerStream($"MissionView.Fixture.{Guid.NewGuid():N}", PipeDirection.InOut, 1,
            PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        using var current = System.Diagnostics.Process.GetCurrentProcess();
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var exchange = AdministratorSession.WaitForReplacementAsync(parent, current, stop.Token);
        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => exchange);
    }

    [Fact]
    public async Task RestartChannelRequiresTheExactInitiatingProcess()
    {
        var name = $"MissionView.Fixture.{Guid.NewGuid():N}";
        using var server = new System.IO.Pipes.NamedPipeServerStream(name, System.IO.Pipes.PipeDirection.InOut, 1,
            System.IO.Pipes.PipeTransmissionMode.Byte, System.IO.Pipes.PipeOptions.Asynchronous | System.IO.Pipes.PipeOptions.CurrentUserOnly);
        using var client = new System.IO.Pipes.NamedPipeClientStream(".", name, System.IO.Pipes.PipeDirection.InOut,
            System.IO.Pipes.PipeOptions.Asynchronous, System.Security.Principal.TokenImpersonationLevel.Anonymous);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await Task.WhenAll(server.WaitForConnectionAsync(deadline.Token), client.ConnectAsync(deadline.Token));
        SettingsActivation.VerifyServer(client.SafePipeHandle, Environment.ProcessId);
        Assert.Throws<System.IO.IOException>(() => SettingsActivation.VerifyServer(client.SafePipeHandle, -1));
    }

    [Fact]
    public void RestartRequiresAnExactTicketAndIsNotASettingsActivation()
    {
        string nonce = Guid.NewGuid().ToString("N");
        string[] args = ["--administrator-session", "42", nonce];
        Assert.True(AdministratorSession.TryParse(args, out int pid, out var ticket));
        Assert.Equal(42, pid);
        Assert.Equal(nonce, ticket.ToString("N"));
        Assert.False(SettingsActivation.IsRequested(args));
        Assert.False(AdministratorSession.TryParse([.. args, "--settings"], out _, out _));
        Assert.False(AdministratorSession.TryParse(["--administrator-session", "0", nonce], out _, out _));
        Assert.False(AdministratorSession.TryParse(["--administrator-session", "42", @"C:\app.exe"], out _, out _));
        Assert.False(AdministratorSession.TryParse(["--settings"], out _, out _));
    }

    [Fact]
    public void ProtectedPathMustMatchTheMachineRegistrationExecutableAndPayloadDirectory()
    {
        const string root = @"C:\Program Files";
        const string directory = root + @"\Amon View Protected\";
        const string exe = directory + "MissionView.exe";
        string current = typeof(ProtectedInstallation).Assembly.GetName().Version!.ToString(3);
        Assert.True(ProtectedInstallation.Matches(root, exe, directory, exe, current));
        Assert.False(ProtectedInstallation.Matches(root, exe, directory, exe, "1.2.2"));
        Assert.False(ProtectedInstallation.Matches(root, exe, @"C:\Users\me\", exe, current));
        Assert.False(ProtectedInstallation.Matches(root, @"C:\Users\me\MissionView.exe", directory, exe, current));
        Assert.False(ProtectedInstallation.Matches(root, exe, directory, exe + ".old", current));
        Assert.False(ProtectedInstallation.Matches(@"\\server\apps", exe, directory, exe, current));
    }

    [Theory]
    [InlineData("O:BAD:(A;;FA;;;BA)(A;;FA;;;SY)(A;;FRFX;;;BU)", true)]
    [InlineData("O:BAD:(A;;FA;;;BA)(A;;FW;;;BU)", false)]
    [InlineData("O:BAD:(A;;FA;;;BA)(A;;WD;;;AU)", false)]
    [InlineData("O:BUD:(A;;FR;;;BU)", false)]
    [InlineData("O:BA", false)]
    public void ProtectedInstallRejectsWritableOrUnownedObjects(string sddl, bool expected)
        => Assert.Equal(expected, ProtectedInstallation.IsProtected(new System.Security.AccessControl.RawSecurityDescriptor(sddl)));

    [Theory]
    [InlineData(null, false)]
    [InlineData("--settings", true)]
    [InlineData("--update", false)]
    [InlineData("--settings extra", false)]
    public void OnlyAnExplicitSettingsLaunchOpensTheWindow(string? arguments, bool expected)
        => Assert.Equal(expected, SettingsActivation.IsRequested(arguments?.Split(' ') ?? []));

    [Fact]
    public async Task RapidRequestsReachTheSameListener()
    {
        string pipe = $"MissionView.Settings.Test.{Guid.NewGuid():N}";
        using var stop = new CancellationTokenSource();
        int requests = 0;
        var listener = SettingsActivation.ListenAsync(pipe, _ =>
        {
            Interlocked.Increment(ref requests);
            return Task.CompletedTask;
        }, stop.Token);
        try
        {
            await Task.WhenAll(SettingsActivation.RequestAsync(pipe), SettingsActivation.RequestAsync(pipe));
            Assert.Equal(2, Volatile.Read(ref requests));
        }
        finally
        {
            stop.Cancel();
            await listener;
        }
    }
}
