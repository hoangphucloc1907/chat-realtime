namespace ChatCore.Messaging.Contracts;

/// <summary>EVT-010.</summary>
public sealed record ConversationCreatedV1(
    Guid ConversationId, string Kind, Guid CreatedBy, IReadOnlyList<Guid> MemberIds)
{
    public const string EventType = "chatcore.messaging.conversation.created.v1";
}

/// <summary>EVT-012. One event for everyone who was added at the same moment.</summary>
/// <param name="ConversationId">The conversation.</param>
/// <param name="UserIds">The new members.</param>
/// <param name="AddedBy">The member who added them.</param>
/// <param name="Seq">Of the system message about it.</param>
/// <param name="MembershipVersion">After the change.</param>
public sealed record MemberAddedV1(
    Guid ConversationId, IReadOnlyList<Guid> UserIds, Guid AddedBy, long Seq, long MembershipVersion)
{
    public const string EventType = "chatcore.messaging.member.added.v1";
}
