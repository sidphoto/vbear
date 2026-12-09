using Microsoft.AspNetCore.SignalR;

namespace VBear.Host;

/// <summary>SignalR hub at /hubs/studio. Server-to-client only for now: the "Heartbeat" event.</summary>
public sealed class StudioHub : Hub
{
    public const string Route = "/hubs/studio";
    public const string HeartbeatEvent = "Heartbeat";
}
