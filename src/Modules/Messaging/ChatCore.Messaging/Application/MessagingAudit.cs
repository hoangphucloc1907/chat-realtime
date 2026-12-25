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
}
