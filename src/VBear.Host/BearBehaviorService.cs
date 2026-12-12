using Microsoft.Extensions.Options;
using VBear.Core.Bears;
using VBear.Data.Studio;

namespace VBear.Host;

/// <summary>Runs the idle behaviour: ticks the engine and pushes every state change to the clients.</summary>
public sealed class BearBehaviorService(
    BearBehaviorEngine engine,
    StudioLayoutService layouts,
    StudioNotifier notifier,
    ClientVisibility visibility,
    IOptions<StudioOptions> options,
    ILogger<BearBehaviorService> log) : BackgroundService
{
    /// <summary>How long to sleep before the next tick: short when a window is visible, long when nobody is looking.</summary>
    public static TimeSpan NextDelay(bool anyVisible, StudioOptions options) =>
        TimeSpan.FromMilliseconds(anyVisible ? options.VisibleTickMs : options.HiddenTickMs);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.WanderEnabled) return;
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    foreach (var change in engine.Tick(layouts.Current))
                        await notifier.BearStateChangedAsync(change, stoppingToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    log.LogWarning(ex, "Bear behaviour tick failed; will try again");
                }
                await visibility.WaitForChangeAsync(NextDelay(visibility.AnyVisible, options.Value), stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }
}
