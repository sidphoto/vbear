using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Options;
using VBear.Core;

namespace VBear.Host;

public sealed class StudioOptions
{
    public int HeartbeatIntervalMs { get; set; } = 1000;

    /// <summary>False turns the idle wandering off (used by tests that must see bears stay put).</summary>
    public bool WanderEnabled { get; set; } = true;

    /// <summary>A bear idle this long walks to an anchor. Seconds; fractions allowed so demos and tests can be quick.</summary>
    public double IdleWanderSeconds { get; set; } = 30;

    /// <summary>How long a bear rests at an anchor before walking back.</summary>
    public double AnchorDwellSeconds { get; set; } = 20;

    /// <summary>Behaviour tick while some window is visible / while none is.</summary>
    public int VisibleTickMs { get; set; } = 1000;
    public int HiddenTickMs { get; set; } = 10000;
}

/// <summary>Pushes a Heartbeat to every connected Studio client once per interval.</summary>
public sealed class HeartbeatService(
    IHubContext<StudioHub> hub,
    HeartbeatSource source,
    IOptions<StudioOptions> options) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(options.Value.HeartbeatIntervalMs));
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                await hub.Clients.All.SendAsync(StudioHub.HeartbeatEvent, source.Next(), stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Normal stop, or the host was disposed after a failed start: not a crash worth a Critical log.
        }
    }
}
