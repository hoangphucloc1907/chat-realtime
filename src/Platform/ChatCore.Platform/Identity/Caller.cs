using System.Security.Claims;

namespace ChatCore.Platform.Identity;

/// <summary>Who makes the request, taken from the claims of the access token (ADR-0013).</summary>
public sealed record Caller(Guid UserId, Guid SessionId, Guid DeviceId, Guid WorkspaceId)
{
    private const string User = "sub";
    private const string Session = "sid";
    private const string Device = "did";
    private const string Workspace = "wid";

    public ClaimsPrincipal ToPrincipal(string scheme) => new(new ClaimsIdentity(
        [
            new Claim(User, UserId.ToString()),
            new Claim(Session, SessionId.ToString()),
            new Claim(Device, DeviceId.ToString()),
            new Claim(Workspace, WorkspaceId.ToString()),
        ],
        scheme));

    /// <summary>Only for endpoints that require authentication; a missing claim is a bug in the sign-in code.</summary>
    public static Caller From(ClaimsPrincipal principal)
    {
        ArgumentNullException.ThrowIfNull(principal);
        return new Caller(Read(User), Read(Session), Read(Device), Read(Workspace));

        Guid Read(string claim) => Guid.Parse(principal.FindFirst(claim)?.Value
            ?? throw new InvalidOperationException($"The authenticated principal has no claim {claim}."));
    }
}
