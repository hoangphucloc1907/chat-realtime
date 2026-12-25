using ChatCore.Identity.Contracts;

namespace ChatCore.Identity.Application.Ports;

internal interface IUsernameLookup
{
    /// <summary>
    /// The active account that has this username now. Null for every other reason, all of them after the same statement;
    /// a username that is only held (BR-001) belongs to nobody.
    /// </summary>
    Task<UserPublic?> FindActiveAsync(Guid workspaceId, string username, CancellationToken cancellationToken);
}
