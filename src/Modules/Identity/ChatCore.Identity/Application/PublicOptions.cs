namespace ChatCore.Identity.Application;

/// <summary>Addresses under which the outside world reaches the application.</summary>
internal sealed class PublicOptions
{
    public const string Section = "Public";

    /// <summary>The web client, for links in e-mails.</summary>
    public string AppUrl { get; set; } = "";
}
