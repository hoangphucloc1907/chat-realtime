using System.ComponentModel.DataAnnotations;

namespace ChatCore.Identity.Infrastructure;

/// <summary>For the api role; the keys are the secret <see cref="SigningKeys.Secret"/>.</summary>
internal sealed class AccessTokenOptions
{
    public const string Section = "Auth";

    [Required(ErrorMessage = "Auth__Issuer is required.")]
    public string Issuer { get; set; } = "";

    [Required(ErrorMessage = "Auth__Audience is required.")]
    public string Audience { get; set; } = "";

    public const int MaxMinutes = 15;

    [Range(1, MaxMinutes, ErrorMessage = "Auth__AccessTokenMinutes must be between 1 and 15.")]
    public int AccessTokenMinutes { get; set; } = 5;

    public TimeSpan Lifetime => TimeSpan.FromMinutes(AccessTokenMinutes);
}
