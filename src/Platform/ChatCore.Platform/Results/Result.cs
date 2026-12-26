using System.Diagnostics.CodeAnalysis;

namespace ChatCore.Platform.Results;

/// <summary>The kinds of predictable failure; endpoints translate them to a status (CG-25).</summary>
public enum FailureKind
{
    /// <summary>400: a field is missing or has a wrong value.</summary>
    Invalid,

    /// <summary>401: the credentials prove nothing.</summary>
    Unauthenticated,

    /// <summary>404: it does not exist, or the caller may not know that it exists (CG-28).</summary>
    NotFound,

    /// <summary>403: the caller sees the resource but lacks the role.</summary>
    Forbidden,

    /// <summary>409</summary>
    Conflict,

    /// <summary>410: it was valid once, such as an expired or used link.</summary>
    Gone,

    /// <summary>413: a file that is larger than allowed.</summary>
    TooLarge,

    /// <summary>415: a file of a type that is not allowed.</summary>
    UnsupportedType,

    /// <summary>422: a business rule forbids it.</summary>
    RuleViolation,

    /// <summary>429: too many requests; the client may retry after <see cref="Failure.RetryAfter"/>.</summary>
    RateLimited,

    /// <summary>503: a dependency failed; the client may retry.</summary>
    Unavailable,
}

/// <summary><paramref name="Field"/> is a JSON Pointer, for <see cref="FailureKind.Invalid"/>.</summary>
public sealed record Failure(FailureKind Kind, string Code, string? Detail = null, string? Field = null)
{
    public TimeSpan? RetryAfter { get; init; }

    public static Failure NotFound { get; } = new(FailureKind.NotFound, "not_found");

    public static Failure RateLimited(TimeSpan retryAfter) =>
        new(FailureKind.RateLimited, "rate_limited", "Too many requests in a short time.") { RetryAfter = retryAfter };

    public static Failure Invalid(string field, string code, string detail) =>
        new(FailureKind.Invalid, code, detail, field);

    public static Failure Required(string field) => Invalid(field, "required", "The field is required.");
}

/// <summary>The outcome of a use case: a value, or a failure the caller is expected to handle.</summary>
public sealed class Result<T>
{
    private Result(T? value, Failure? failure) => (Value, Failure) = (value, failure);

    public T? Value { get; }

    public Failure? Failure { get; }

    [MemberNotNullWhen(true, nameof(Value))]
    [MemberNotNullWhen(false, nameof(Failure))]
    public bool IsSuccess => Failure is null;

#pragma warning disable CA2225 // Conversions keep `return value;` and `return failure;` readable; no other language uses them.
    public static implicit operator Result<T>(T value) => new(value, null);

    public static implicit operator Result<T>(Failure failure) => new(default, failure);
#pragma warning restore CA2225
}
