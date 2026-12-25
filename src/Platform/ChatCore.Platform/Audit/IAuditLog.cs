using System.Data.Common;
using System.Net;
using Microsoft.AspNetCore.Http;

namespace ChatCore.Platform.Audit;

public enum ActorType
{
    User,
    Admin,
    System,
}

/// <summary>Where a request came from.</summary>
public sealed record RequestOrigin(IPAddress? Address, string? UserAgent)
{
    /// <summary>For actions of the system itself.</summary>
    public static RequestOrigin None { get; } = new(null, null);

    /// <summary>The address is the one our own proxy reports (Proxy__TrustedNetworks).</summary>
    public static RequestOrigin Of(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return new RequestOrigin(context.Connection.RemoteIpAddress, context.Request.Headers.UserAgent.ToString());
    }
}

/// <summary>
/// One sensitive action (FR-095).
/// </summary>
/// <param name="WorkspaceId">The workspace in which it happened.</param>
/// <param name="ActorType">Who acted.</param>
/// <param name="ActorId">Null for the system, and when the actor is not known, as after a failed sign-in.</param>
/// <param name="Action">For example <c>auth.login.succeeded</c>. A constant in the code, never input.</param>
/// <param name="TargetType">What was acted on, for example <c>session</c>.</param>
/// <param name="TargetId">Null when it is not known.</param>
/// <param name="Origin">Where the request came from.</param>
/// <param name="Details">Further facts; by its construction without free text.</param>
public sealed record AuditEntry(
    Guid WorkspaceId,
    ActorType ActorType,
    Guid? ActorId,
    string Action,
    string TargetType,
    Guid? TargetId,
    RequestOrigin Origin,
    AuditDetails? Details = null);

/// <summary>
/// The audit log (SEC-130). It can only be added to: the database role of the application has no right to change or
/// delete an entry.
/// </summary>
public interface IAuditLog
{
    /// <summary>
    /// Adds the entry to the transaction of the action: there is no action without its entry, and no entry for an action
    /// that failed. Returns the ID of the entry.
    /// </summary>
    Task<Guid> WriteAsync(AuditEntry entry, DbTransaction transaction, CancellationToken cancellationToken);
}
