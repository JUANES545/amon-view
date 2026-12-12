using WindowScatter;
using Xunit;

public class SettingsActivationTests
{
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
