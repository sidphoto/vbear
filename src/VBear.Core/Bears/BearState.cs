namespace VBear.Core.Bears;

/// <summary>What a bear is doing. Moves between states go through <see cref="BearStateMachine"/> only.</summary>
public enum BearState
{
    Idle,
    Working,
    WaitingReview,
    WalkingHandoff,
    WalkingToAnchor,
    AtAnchor,
}
