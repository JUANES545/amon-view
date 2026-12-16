using WindowScatter;
using Xunit;

public class SettingsActivationTests
{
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
        Assert.True(ProtectedInstallation.Matches(root, exe, directory, exe));
        Assert.False(ProtectedInstallation.Matches(root, exe, @"C:\Users\me\", exe));
        Assert.False(ProtectedInstallation.Matches(root, @"C:\Users\me\MissionView.exe", directory, exe));
        Assert.False(ProtectedInstallation.Matches(root, exe, directory, exe + ".old"));
        Assert.False(ProtectedInstallation.Matches(@"\\server\apps", exe, directory, exe));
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
