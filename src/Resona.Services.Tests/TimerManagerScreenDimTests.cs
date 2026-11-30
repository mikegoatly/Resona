using System.Reactive.Linq;

using Resona.Services.Background;
using Resona.Services.OS;

namespace Resona.Services.Tests;

/// <summary>
/// TimerManager reads the static <see cref="Settings.Default"/> and uses real timers, so these share the
/// <see cref="SettingsDefaultTests"/> collection (no parallel runs) and use a very short dim timeout.
/// </summary>
[Collection(nameof(SettingsDefaultTests))]
public sealed class TimerManagerScreenDimTests : IDisposable
{
    private static readonly TimeSpan DimTimeout = TimeSpan.FromMilliseconds(50);
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(2);

    private readonly string settingsDirectory = Directory.CreateTempSubdirectory("resona-dim-").FullName;

    public TimerManagerScreenDimTests() => Settings.ResetDefaultForTesting();

    public void Dispose()
    {
        Settings.ResetDefaultForTesting();
        Directory.Delete(this.settingsDirectory, recursive: true);
    }

    private TimerManager CreateTimerManager(bool dimScreenWhenIdle)
    {
        Settings.Configure(new ResonaOptions { SettingsDirectory = this.settingsDirectory, DimScreenWhenIdle = dimScreenWhenIdle });
        Settings.Default.ScreenDimTimeout = DimTimeout;
        return new TimerManager(new FakeOsCommandExecutor());
    }

    [Fact]
    public async Task Idle_ByDefault_DimsTheScreen()
    {
        var timers = this.CreateTimerManager(dimScreenWhenIdle: true);

        var dimmed = await timers.ScreenDimStateChanged.FirstAsync(x => x).Timeout(Wait);

        Assert.True(dimmed);
    }

    [Fact]
    public async Task Idle_WhenDimmingDisabled_NeverDims()
    {
        var timers = this.CreateTimerManager(dimScreenWhenIdle: false);
        var states = new List<bool>();
        using var _ = timers.ScreenDimStateChanged.Subscribe(states.Add);

        await Task.Delay(DimTimeout * 10);

        Assert.DoesNotContain(true, states);
    }
}
