using System.Text.Json;

namespace ChatCore.Realtime.Application;

/// <summary>A capability that this gateway offers (realtime-protocol §4). Each story that adds one registers it.</summary>
internal sealed record GatewayCapability(string Name)
{
    /// <summary>Receipts of other people. Offered while the feature is on, which also decides about the reports.</summary>
    public const string Receipts = "receipts.v1";

    /// <summary>Who is online. Offered while the feature is on.</summary>
    public const string Presence = "presence.v1";
}

/// <summary>What the client says about itself in its first frame (HelloData in ws-frames.schema.json).</summary>
internal sealed record Hello(string ClientName, string ClientVersion, IReadOnlyList<string> Capabilities)
{
    private const int MaxCapabilities = 32;

    /// <summary>Null when the data are not as in the contract.</summary>
    public static Hello? Read(JsonElement frame)
    {
        if (!frame.TryGetProperty("data", out var data)
            || data.ValueKind != JsonValueKind.Object
            || !data.TryGetProperty("client", out var client)
            || client.ValueKind != JsonValueKind.Object
            || !client.TryGetProperty("name", out var name)
            || name.ValueKind != JsonValueKind.String
            || !client.TryGetProperty("version", out var version)
            || version.ValueKind != JsonValueKind.String
            || !data.TryGetProperty("capabilities", out var capabilities)
            || capabilities.ValueKind != JsonValueKind.Array
            || capabilities.GetArrayLength() > MaxCapabilities
            || capabilities.EnumerateArray().Any(item => item.ValueKind != JsonValueKind.String))
        {
            return null;
        }

        return new Hello(
            name.GetString()!,
            version.GetString()!,
            [.. capabilities.EnumerateArray().Select(item => item.GetString()!)]);
    }
}

/// <summary>A version of a client, such as 1.4.0; what follows a - or + does not count.</summary>
internal static class ClientVersion
{
    /// <summary>Null when it does not begin with one to three numbers.</summary>
    public static Version? Parse(string text)
    {
        var parts = text.Split('-', '+')[0].Split('.');
        if (parts.Length > 3)
        {
            return null;
        }

        var numbers = new int[3];
        for (var index = 0; index < parts.Length; index++)
        {
            if (!int.TryParse(
                parts[index],
                System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture,
                out numbers[index]))
            {
                return null;
            }
        }

        return new Version(numbers[0], numbers[1], numbers[2]);
    }
}
