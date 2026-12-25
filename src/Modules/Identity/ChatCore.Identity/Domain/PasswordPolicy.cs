using System.Text;

namespace ChatCore.Identity.Domain;

internal enum PasswordProblem
{
    TooShort,
    TooLong,
}

/// <summary>BR-002, except for the breached password check. Characters are Unicode code points, as in JSON Schema.</summary>
internal static class PasswordPolicy
{
    public const int MinLength = 12;
    public const int MaxLength = 128;

    /// <summary>
    /// The form that is checked and hashed. Keyboards produce the same Vietnamese letter in different ways (NFC, NFD);
    /// without this a password set on one device would be wrong on another (NIST SP 800-63B §3.1.1.2). Sign-in must do
    /// the same. Null when the text contains something that is not a character, such as U+FFFE.
    /// </summary>
    public static string? Normalize(string password)
    {
        try
        {
            return password.Normalize(NormalizationForm.FormKC);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    public static PasswordProblem? Check(string normalizedPassword) =>
        normalizedPassword.EnumerateRunes().Count() switch
        {
            < MinLength => PasswordProblem.TooShort,
            > MaxLength => PasswordProblem.TooLong,
            _ => null,
        };
}
