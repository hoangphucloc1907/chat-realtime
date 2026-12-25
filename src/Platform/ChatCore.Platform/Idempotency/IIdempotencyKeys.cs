using System.Data.Common;
using System.Security.Cryptography;
using System.Text.Json;
using ChatCore.Platform.Json;
using ChatCore.Platform.Results;

namespace ChatCore.Platform.Idempotency;

/// <summary>A request with an <c>Idempotency-Key</c> header (api-guidelines §6). A key belongs to one user.</summary>
public sealed record IdempotentRequest
{
    private const int MinKeyLength = 8;
    private const int MaxKeyLength = 128;

    private IdempotentRequest(Guid userId, string key, string methodPath, ReadOnlyMemory<byte> hash) =>
        (UserId, Key, MethodPath, Hash) = (userId, key, methodPath, hash);

    public Guid UserId { get; }

    public string Key { get; }

    public string MethodPath { get; }

    public ReadOnlyMemory<byte> Hash { get; }

    /// <param name="userId">Who sends the request.</param>
    /// <param name="key">The value of the header.</param>
    /// <param name="methodPath">For example <c>POST /v1/conversations/groups</c>.</param>
    /// <param name="content">What the request asks for, after validation: how it was written does not matter.</param>
    public static Result<IdempotentRequest> Create(Guid userId, string key, string methodPath, object content)
    {
        ArgumentNullException.ThrowIfNull(key);
        // Visible ASCII, so that the length is the same for .NET and for PostgreSQL.
        return key.Length is < MinKeyLength or > MaxKeyLength || key.Any(character => character is < '!' or > '~')
            ? new Failure(
                FailureKind.Invalid,
                "idempotency_key_invalid",
                $"The Idempotency-Key has {MinKeyLength} to {MaxKeyLength} visible ASCII characters.")
            : new IdempotentRequest(
                userId, key, methodPath, SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(content, WireJson.Options)));
    }
}

public sealed record StoredResponse(int StatusCode, JsonElement Body);

/// <summary>
/// Remembers the answers to POST requests with side effects for 24 hours. Works inside the transaction of the change:
/// change and answer are stored together or not at all, so a crash leaves no key without a result behind.
/// </summary>
public interface IIdempotencyKeys
{
    /// <summary>
    /// Call before anything that could refuse the request, such as a rate limit: a repeated request gets the first
    /// answer whatever has changed since then. Null when the request is new or still being processed; a failure when the
    /// key was used for another request.
    /// </summary>
    Task<Result<StoredResponse?>> FindAsync(IdempotentRequest request, CancellationToken cancellationToken);

    /// <summary>
    /// Call first in the transaction. Null: the request is new, and until the transaction ends nobody else can begin
    /// with this key. A stored response: the request was completed before. A failure: the key was used for another
    /// request, or the same request is being processed at this moment.
    /// </summary>
    Task<Result<StoredResponse?>> BeginAsync(
        IdempotentRequest request, DbTransaction transaction, CancellationToken cancellationToken);

    /// <summary>Call last in the transaction.</summary>
    Task CompleteAsync(
        IdempotentRequest request, StoredResponse response, DbTransaction transaction, CancellationToken cancellationToken);
}
