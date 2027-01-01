using ChatCore.Media.Contracts;
using ChatCore.Media.Domain;
using Npgsql;

namespace ChatCore.Media.Infrastructure;

internal sealed class PostgreSqlAttachmentQuery(NpgsqlDataSource dataSource) : IAttachmentQuery
{
    public async Task<AvatarState> FindAvatarAsync(Guid attachmentId, Guid ownerId, CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand(
            "SELECT status FROM media.attachments WHERE id = @id AND uploader_id = @owner AND purpose = 'avatar'");
        command.Parameters.AddWithValue("id", attachmentId);
        command.Parameters.AddWithValue("owner", ownerId);
        return (await command.ExecuteScalarAsync(cancellationToken) as string) switch
        {
            AttachmentStatus.Ready => AvatarState.Ready,
            AttachmentStatus.Rejected => AvatarState.Rejected,
            null or AttachmentStatus.Deleted => AvatarState.Unknown,
            _ => AvatarState.NotReady,
        };
    }
}
