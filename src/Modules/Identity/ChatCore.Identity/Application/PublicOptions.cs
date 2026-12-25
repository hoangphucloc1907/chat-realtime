namespace ChatCore.Identity.Application;

/// <summary>Addresses under which the outside world reaches the application.</summary>
internal sealed class PublicOptions
{
    public const string Section = "Public";

    /// <summary>The web client: for links in e-mails, and as the only origin that may use the refresh cookie.</summary>
    public string AppUrl { get; set; } = "";

    /// <summary>As a browser writes it in the header Origin.</summary>
    public string AppOrigin => new Uri(AppUrl).GetLeftPart(UriPartial.Authority);
}
