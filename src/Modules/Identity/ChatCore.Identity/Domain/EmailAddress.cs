using System.Text.RegularExpressions;

namespace ChatCore.Identity.Domain;

/// <summary>
/// What may be registered as an e-mail address: ASCII only, as "format: email" in the contract, and with the pattern
/// browsers use for input type=email (HTML standard), but with a dot in the domain, and in the local part only between
/// other characters: mail software refuses the rest. Whether the address exists shows only the verification.
/// </summary>
internal static partial class EmailAddress
{
    private const int MaxLength = 254;
    private const int MaxLocalPartLength = 64;

    public static bool IsValid(string value) =>
        value.Length <= MaxLength && value.IndexOf('@', StringComparison.Ordinal) <= MaxLocalPartLength
        && Pattern().IsMatch(value);

    // \z and not $, which would also match before a line break at the end.
    [GeneratedRegex(
        @"^[A-Za-z0-9!#$%&'*+/=?^_`{|}~-]+(?:\.[A-Za-z0-9!#$%&'*+/=?^_`{|}~-]+)*@(?:[A-Za-z0-9](?:[A-Za-z0-9-]{0,61}[A-Za-z0-9])?\.)+[A-Za-z0-9](?:[A-Za-z0-9-]{0,61}[A-Za-z0-9])?\z",
        RegexOptions.NonBacktracking)]
    private static partial Regex Pattern();
}
