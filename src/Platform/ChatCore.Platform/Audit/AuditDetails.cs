using System.Text.Json;

namespace ChatCore.Platform.Audit;

/// <summary>
/// The free part of an audit entry. It takes only values that cannot be a password, a token, an e-mail address or the
/// text of a message: IDs, numbers, flags and members of an enum. There is no way to add text, so an entry cannot contain
/// any (NFR-030).
/// </summary>
public sealed class AuditDetails
{
    private readonly Dictionary<string, object> _values = [];

    internal IReadOnlyDictionary<string, object> Values => _values;

    // The names are constants in the code, like the names of log parameters.
    public AuditDetails AddId(string name, Guid value) => Add(name, value);

    public AuditDetails AddNumber(string name, long value) => Add(name, value);

    public AuditDetails AddFlag(string name, bool value) => Add(name, value);

    /// <summary>One of the reasons the code knows, stored as <c>wrong_password</c>.</summary>
    public AuditDetails AddCode<TCode>(string name, TCode code)
        where TCode : struct, Enum => Enum.IsDefined(code)
            ? Add(name, JsonNamingPolicy.SnakeCaseLower.ConvertName(code.ToString()))
            : throw new ArgumentOutOfRangeException(nameof(code));

    private AuditDetails Add(string name, object value)
    {
        _values.Add(name, value);
        return this;
    }
}
