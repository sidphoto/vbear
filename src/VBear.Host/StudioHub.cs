using Microsoft.AspNetCore.SignalR;
using VBear.Core.Bears;

namespace VBear.Host;

/// <summary>
/// SignalR hub at /hubs/studio. Server-to-client events: <c>Heartbeat</c>, <c>LayoutChanged</c>,
/// <c>BearStateChanged</c>, <c>JobChanged</c>, <c>HandoffRequested</c>, <c>HandoffAcknowledged</c> and <c>GuardBlocked</c> (payloads are documented in docs/ARCHITECTURE.md). A client that connects is sent the
/// current <c>BearStateChanged</c> of every bear (FromState null) so it never has to guess the starting state.
/// The one client-to-server call is <c>ReportVisibility(bool)</c>: whether the page is on screen (assumed visible until told).
/// </summary>
public sealed class StudioHub(BearRoster roster, ClientVisibility visibility) : Hub
{
    public const string Route = "/hubs/studio";
    public const string HeartbeatEvent = "Heartbeat";
    public const string LayoutChangedEvent = "LayoutChanged";
    public const string BearStateChangedEvent = "BearStateChanged";
    public const string JobChangedEvent = "JobChanged";
    public const string HandoffRequestedEvent = "HandoffRequested";
    public const string HandoffAcknowledgedEvent = "HandoffAcknowledged";
    public const string GuardBlockedEvent = "GuardBlocked";

    /// <summary>The client says whether its window is on screen; the server idles its timers when none is.</summary>
    public void ReportVisibility(bool visible) => visibility.Set(Context.ConnectionId, visible);

    public override Task OnDisconnectedAsync(Exception? exception)
    {
        visibility.Remove(Context.ConnectionId);
        return base.OnDisconnectedAsync(exception);
    }

    public override async Task OnConnectedAsync()
    {
        visibility.Set(Context.ConnectionId, true);
        foreach (var snapshot in roster.Snapshots())
            await Clients.Caller.SendAsync(BearStateChangedEvent, snapshot);
        await base.OnConnectedAsync();
    }
}
