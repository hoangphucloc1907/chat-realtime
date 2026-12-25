using System.ComponentModel.DataAnnotations;

namespace ChatCore.Identity.Application;

internal sealed class PasswordWorkOptions
{
    public const string Section = "Auth";

    /// <summary>0: as many as the process has processors.</summary>
    [Range(0, 256, ErrorMessage = "Auth__MaxConcurrentPasswordHashes must be between 0 and 256.")]
    public int MaxConcurrentPasswordHashes { get; set; }
}
