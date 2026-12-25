using System.Buffers.Text;
using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using System.Text;

namespace ChatCore.Identity.Domain;

/// <summary>
/// The secret with which a client opens one WebSocket (ADR-0013 §6). Not a record, so that no log can print it by accident.
/// </summary>
internal sealed class RealtimeTicket
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(30);
    private const int Bytes = 32;
    private const int Length = 43;

    private RealtimeTicket(string value) => Value = value;

    /// <summary>Only for the answer to the client.</summary>
    public string Value { get; }

    /// <summary>
    /// Under this name it is stored. Errors of the Valkey client, its slow log and its files contain the names of keys, and
    /// none of them may contain a ticket that still works.
    /// </summary>
    public string Hash => Convert.ToHexStringLower(SHA256.HashData(Encoding.ASCII.GetBytes(Value)));

    public static RealtimeTicket Create() => new(Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(Bytes)));

    /// <summary>False for a text that cannot be a ticket, so that nobody has to look it up.</summary>
    public static bool TryParse(string text, [NotNullWhen(true)] out RealtimeTicket? ticket)
    {
        ticket = text.Length == Length && Base64Url.IsValid(text) ? new RealtimeTicket(text) : null;
        return ticket is not null;
    }
}
