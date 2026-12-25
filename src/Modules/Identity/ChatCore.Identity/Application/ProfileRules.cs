using ChatCore.Identity.Domain;
using ChatCore.Platform.Results;

namespace ChatCore.Identity.Application;

/// <summary>What registration and profile say about the same fields. Null when a value is allowed.</summary>
internal static class ProfileRules
{
    public static Failure UsernameTaken { get; } = new(
        FailureKind.Conflict, "username.taken", "Somebody else has this username. Choose another one.");

    /// <summary>The name in the form in which it is stored, or the failure.</summary>
    public static Result<string> ReadDisplayName(string? value)
    {
        const string Field = "/display_name";
        if (value is null)
        {
            return Failure.Required(Field);
        }

        if (DisplayName.Normalize(value) is not { } name)
        {
            return Failure.Invalid(Field, "invalid_format", "The name contains something that is not a character.");
        }

        return DisplayName.Check(name) switch
        {
            null => name,
            DisplayNameProblem.Empty => Failure.Required(Field),
            DisplayNameProblem.TooLong =>
                Failure.Invalid(Field, "too_long", $"At most {DisplayName.MaxLength} characters are allowed."),
            DisplayNameProblem.Forbidden => Failure.Invalid(
                Field, "invalid_format", "Invisible characters and those that control the text direction are not allowed."),
            _ => Failure.Invalid(Field, "invalid_format", "The name needs a visible character."),
        };
    }

    public static Failure? CheckUsername(string? value) =>
        value is null ? Failure.Required("/username")
        : Username.IsValid(value) ? null
        : Failure.Invalid(
            "/username",
            "invalid_format",
            "Use 3 to 32 characters: a to z, digits, _ and ., but no . at the beginning or the end.");

    public static Failure? CheckLocale(string? value) => value switch
    {
        null => Failure.Required("/locale"),
        "vi" or "en" => null,
        _ => Failure.Invalid("/locale", "unsupported", "The languages are vi and en."),
    };
}
