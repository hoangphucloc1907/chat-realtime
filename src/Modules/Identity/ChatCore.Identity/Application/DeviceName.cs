using ChatCore.Platform.Results;

namespace ChatCore.Identity.Application;

/// <summary>The name that a client gives its device, for the list of sessions.</summary>
internal static class DeviceName
{
    private const int MaxLength = 100;

    /// <summary>Null when the name is allowed.</summary>
    public static Failure? Check(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return Failure.Required("/device/name");
        }

        if (value.EnumerateRunes().Count() > MaxLength)
        {
            return Failure.Invalid("/device/name", "too_long", $"At most {MaxLength} characters are allowed.");
        }

        return value.Any(char.IsControl)
            ? Failure.Invalid("/device/name", "invalid_format", "Control characters are not allowed.")
            : null;
    }
}
