using System.Security.Cryptography;

namespace ChatCore.Identity.Domain;

internal enum RefreshDecision
{
    /// <summary>The current token, issued so recently that a late answer may still carry its predecessor: it stays.</summary>
    Keep,

    /// <summary>The current token: replace it.</summary>
    Rotate,

    /// <summary>The token that was replaced a moment ago: answer with the current one.</summary>
    Repeat,

    /// <summary>An earlier token of the session after that moment: somebody else may have it. End the session.</summary>
    Reuse,
}

/// <summary>
/// What happens with a refresh token of an active session (INV-03, ADR-0030). The caller has already found the session
/// through the family of the token.
/// </summary>
internal static class RefreshRotation
{
    /// <summary>
    /// How long a replaced token is still accepted, for an answer that got lost. Assumption of the EM/PO; to be checked
    /// with chat_auth_refresh_reuse_total.
    /// </summary>
    public static readonly TimeSpan Grace = TimeSpan.FromSeconds(10);

    /// <summary>
    /// How old a token must be to be replaced. Twice the grace: the last answer that carries a token leaves at most one
    /// grace after it was issued, and then has another one to arrive before a newer token can exist.
    /// </summary>
    public static readonly TimeSpan MinAge = 2 * Grace;

    /// <param name="presented">The hash of the token in the request.</param>
    /// <param name="current">The hash of the current token.</param>
    /// <param name="previous">The hash of the token before it; null as long as there is none.</param>
    /// <param name="age">Since when the current token exists.</param>
    public static RefreshDecision Decide(byte[] presented, byte[] current, byte[]? previous, TimeSpan age)
    {
        if (CryptographicOperations.FixedTimeEquals(presented, current))
        {
            return age < MinAge ? RefreshDecision.Keep : RefreshDecision.Rotate;
        }

        return previous is not null && age <= Grace && CryptographicOperations.FixedTimeEquals(presented, previous)
            ? RefreshDecision.Repeat
            : RefreshDecision.Reuse;
    }
}
