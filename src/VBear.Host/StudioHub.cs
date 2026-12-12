using Microsoft.AspNetCore.SignalR;
using VBear.Core.Bears;

namespace VBear.Host;

/// <summary>
/// SignalR hub at /hubs/studio. Server-to-client only: <c>Heartbeat</c>, <c>LayoutChanged</c> and
/// <c>BearStateChanged</c> (payloads are documented in docs/ARCHITECTURE.md). A client that connects is sent the
/// current <c>BearStateChanged</c> of every bear (FromState null) so it never has to guess the starting state.
/// </summary>
public sealed class StudioHub(BearRoster roster) : Hub
{
    public const string Route = "/hubs/studio";
    public const string HeartbeatEvent = "Heartbeat";
    public const string LayoutChangedEvent = "LayoutChanged";
    public const string BearStateChangedEvent = "BearStateChanged";

    public override async Task OnConnectedAsync()
    {
        foreach (var snapshot in roster.Snapshots())
            await Clients.Caller.SendAsync(BearStateChangedEvent, snapshot);
        await base.OnConnectedAsync();
    }
}
