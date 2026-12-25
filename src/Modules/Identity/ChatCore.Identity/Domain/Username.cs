using System.Text.RegularExpressions;

namespace ChatCore.Identity.Domain;

/// <summary>The form of BR-001, the same as in the contract and in the table identity.users.</summary>
internal static partial class Username
{
    public static bool IsValid(string value) => Pattern().IsMatch(value);

    // \z and not $, which would also match before a line break at the end.
    [GeneratedRegex(@"^[a-z0-9_][a-z0-9_.]{1,30}[a-z0-9_]\z", RegexOptions.NonBacktracking)]
    private static partial Regex Pattern();
}
