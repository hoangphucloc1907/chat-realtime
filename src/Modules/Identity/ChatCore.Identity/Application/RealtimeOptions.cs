namespace ChatCore.Identity.Application;

/// <summary>The public address of the gateways, which only the api role hands out.</summary>
internal sealed class RealtimeOptions
{
    public const string Section = PublicOptions.Section;

    /// <summary>Without the ticket, for example wss://host/rt/v1.</summary>
    public string RealtimeUrl { get; set; } = "";

    public bool IsValid =>
        Uri.TryCreate(RealtimeUrl, UriKind.Absolute, out var url)
        && (url.Scheme == Uri.UriSchemeWss || url.Scheme == Uri.UriSchemeWs)
        && url.Query.Length == 0 && url.Fragment.Length == 0;
}
