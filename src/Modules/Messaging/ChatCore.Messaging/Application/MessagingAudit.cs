using ChatCore.Platform.Audit;

namespace ChatCore.Messaging.Application;

/// <summary>The audit entries of this module (FR-095), written in the transaction of the action.</summary>
internal static class MessagingAudit
{
    /// <summary>By the owner or an admin. Leaving by oneself is not a sensitive action.</summary>
    public static AuditEntry MemberRemoved(
        Guid workspace, Guid actor, Guid conversation, Guid person, RequestOrigin origin) => new(
            workspace, ActorType.User, actor, "conversation.member.removed", "user", person, origin,
            new AuditDetails().AddId("conversation_id", conversation));

    /// <param name="workspace">The workspace of the group.</param>
    /// <param name="actor">The owner.</param>
    /// <param name="conversation">The group.</param>
    /// <param name="person">Whose role changed.</param>
    /// <param name="role">The new role. The previous owner of a transfer is the actor.</param>
    /// <param name="origin">Where the request came from.</param>
    public static AuditEntry RoleChanged(
        Guid workspace, Guid actor, Guid conversation, Guid person, string role, RequestOrigin origin) => new(
            workspace,
            ActorType.User,
            actor,
            role switch
            {
                "owner" => "conversation.ownership.transferred",
                "admin" => "conversation.member.promoted",
                _ => "conversation.member.demoted",
            },
            "user",
            person,
            origin,
            new AuditDetails().AddId("conversation_id", conversation));
}
