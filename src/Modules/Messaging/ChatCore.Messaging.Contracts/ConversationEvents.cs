namespace ChatCore.Messaging.Contracts;

/// <summary>EVT-010.</summary>
public sealed record ConversationCreatedV1(
    Guid ConversationId, string Kind, Guid CreatedBy, IReadOnlyList<Guid> MemberIds)
{
    public const string EventType = "chatcore.messaging.conversation.created.v1";
}

/// <summary>EVT-011.</summary>
/// <param name="ConversationId">The conversation.</param>
/// <param name="Changed">What is different: <c>status</c> when the last member has left and the group is archived.</param>
/// <param name="Seq">Of the system message about it.</param>
public sealed record ConversationUpdatedV1(Guid ConversationId, IReadOnlyList<string> Changed, long Seq)
{
    public const string EventType = "chatcore.messaging.conversation.updated.v1";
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

/// <summary>EVT-013. One event per person.</summary>
/// <param name="ConversationId">The conversation.</param>
/// <param name="UserId">Who is not a member any more.</param>
/// <param name="RemovedBy">Null when they left by themselves.</param>
/// <param name="Reason"><c>removed</c> or <c>left</c>.</param>
/// <param name="Seq">Of the system message about it: the last message the person can read.</param>
/// <param name="MembershipVersion">After the change.</param>
public sealed record MemberRemovedV1(
    Guid ConversationId, Guid UserId, Guid? RemovedBy, string Reason, long Seq, long MembershipVersion)
{
    public const string EventType = "chatcore.messaging.member.removed.v1";
}

/// <summary>EVT-014. One event per person; a transfer of the ownership changes two roles.</summary>
/// <param name="ConversationId">The conversation.</param>
/// <param name="UserId">Whose role changed.</param>
/// <param name="Role">The new role: <c>owner</c>, <c>admin</c> or <c>member</c>.</param>
/// <param name="ChangedBy">The owner at that moment.</param>
/// <param name="Seq">Of the system message about it.</param>
/// <param name="MembershipVersion">After the change.</param>
public sealed record MemberRoleChangedV1(
    Guid ConversationId, Guid UserId, string Role, Guid ChangedBy, long Seq, long MembershipVersion)
{
    public const string EventType = "chatcore.messaging.member.role_changed.v1";
}
