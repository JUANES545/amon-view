using System.IO.Pipes;
using System.Security.Principal;
using WindowScatter;
using Xunit;

public sealed class PersonalActivationTests
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(10);
    private static string PipeName() => $"MissionView.Fixture.{Guid.NewGuid():N}";
    private static NamedPipeClientStream Client(string name) => new(".", name, PipeDirection.InOut,
        PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly, TokenImpersonationLevel.Identification);

    [Fact]
    public async Task ManagedLauncherReceivesAckOnlyAfterDispatchAndShutdownCancelsAStalledClient()
    {
        string name = PipeName();
        using var stop = new CancellationTokenSource(Limit);
        var dispatch = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int requests = 0;
        var listener = SettingsActivation.ListenAsync(name, token =>
        {
            Interlocked.Increment(ref requests);
            dispatch.TrySetResult();
            return release.Task.WaitAsync(token);
        }, stop.Token);
        try
        {
            using (var invalid = Client(name))
            {
                await invalid.ConnectAsync(stop.Token);
                await invalid.WriteAsync(new byte[] { 9 }, stop.Token);
                Assert.Equal(0, await invalid.ReadAsync(new byte[1], stop.Token));
            }
            using (var launcher = Client(name))
            {
                await launcher.ConnectAsync(stop.Token);
                await launcher.WriteAsync(new byte[] { 1 }, stop.Token);
                await dispatch.Task.WaitAsync(stop.Token);
                var ack = new byte[1];
                var read = launcher.ReadExactlyAsync(ack, stop.Token).AsTask();
                Assert.False(read.IsCompleted);
                release.SetResult();
                await read;
                Assert.Equal(1, ack[0]);
            }
            using var stalled = Client(name);
            await stalled.ConnectAsync(stop.Token);
            await stop.CancelAsync();
            await listener.WaitAsync(Limit);
            Assert.Equal(1, requests);
        }
        finally
        {
            await stop.CancelAsync();
            await listener.WaitAsync(Limit);
        }
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(4, false)]
    public async Task NativeLauncherRequiresTheStableServersExactAcknowledgment(byte response, bool success)
    {
        string name = PipeName();
        using var stop = new CancellationTokenSource(Limit);
        using var server = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        var request = SettingsActivation.RequestAsync(name);
        await server.WaitForConnectionAsync(stop.Token);
        byte[] signal = new byte[1];
        await server.ReadExactlyAsync(signal, stop.Token);
        Assert.Equal(1, signal[0]);
        await server.WriteAsync(new[] { response }, stop.Token);
        if (success) await request.WaitAsync(stop.Token);
        else await Assert.ThrowsAsync<IOException>(() => request.WaitAsync(stop.Token));
    }

    [Fact]
    public async Task MismatchedSessionIsRejectedBeforeReadingAnySignal()
    {
        string name = PipeName();
        using var stop = new CancellationTokenSource(Limit);
        using var server = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        using var client = Client(name);
        await Task.WhenAll(server.WaitForConnectionAsync(stop.Token), client.ConnectAsync(stop.Token));
        using var process = System.Diagnostics.Process.GetCurrentProcess();
        Assert.False(RustSettingsActivation.Receive(server.SafePipeHandle, (uint)process.SessionId + 1, stop.Token));
    }

    [Fact]
    public void NativeClaimSharesTheBclMutexAndRecoversAbandonedOwnership()
    {
        string name = PipeName();
        using var mutex = new Mutex(false, name, new NamedWaitHandleOptions());
        using var acquired = new ManualResetEventSlim();
        using var exitOwner = new ManualResetEventSlim();
        var owner = new Thread(() =>
        {
            using var other = new Mutex(false, name, new NamedWaitHandleOptions());
            other.WaitOne();
            acquired.Set();
            exitOwner.Wait(Limit);
            // Deliberately exit without ReleaseMutex; the other handle keeps the object alive.
        });
        owner.Start();
        try
        {
            Assert.True(acquired.Wait(Limit));
            Assert.False(RustSettingsActivation.TryAcquire(mutex));
        }
        finally { exitOwner.Set(); owner.Join(); }
        Assert.True(RustSettingsActivation.TryAcquire(mutex));
        mutex.ReleaseMutex();
    }
}
