using Microsoft.AspNetCore.SignalR;
using VBear.Core.Bears;
using VBear.Core.Handoff;
using VBear.Core.Studio;

namespace VBear.Host;

/// <summary>Pushes studio events to every connected client.</summary>
public sealed class StudioNotifier(IHubContext<StudioHub> hub)
{
    public Task LayoutChangedAsync(StudioLayout layout, CancellationToken ct = default) =>
        hub.Clients.All.SendAsync(StudioHub.LayoutChangedEvent, new LayoutChanged(layout.Revision, layout), ct);

    public Task BearStateChangedAsync(BearStateChanged change, CancellationToken ct = default) =>
        hub.Clients.All.SendAsync(StudioHub.BearStateChangedEvent, change, ct);

    public Task JobChangedAsync(JobView job, CancellationToken ct = default) =>
        hub.Clients.All.SendAsync(StudioHub.JobChangedEvent, job, ct);

    public Task HandoffRequestedAsync(HandoffRequested handoff, CancellationToken ct = default) =>
        hub.Clients.All.SendAsync(StudioHub.HandoffRequestedEvent, handoff, ct);

    public Task GuardBlockedAsync(GuardBlocked blocked, CancellationToken ct = default) =>
        hub.Clients.All.SendAsync(StudioHub.GuardBlockedEvent, blocked, ct);

    public Task HandoffAcknowledgedAsync(HandoffAcknowledged ack, CancellationToken ct = default) =>
        hub.Clients.All.SendAsync(StudioHub.HandoffAcknowledgedEvent, ack, ct);
}

/// <summary>Lets the choreographer (which knows nothing of SignalR) reach the windows.</summary>
public sealed class HubHandoffEvents(StudioNotifier notifier) : IHandoffEvents
{
    public Task BearChangedAsync(BearStateChanged change, CancellationToken ct) => notifier.BearStateChangedAsync(change, ct);
    public Task AcknowledgedAsync(HandoffAcknowledged ack, CancellationToken ct) => notifier.HandoffAcknowledgedAsync(ack, ct);
}
