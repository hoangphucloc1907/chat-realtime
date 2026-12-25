namespace ChatCore.Identity.Application.Ports;

internal enum BreachCheck
{
    NotFound,
    Breached,

    /// <summary>Nobody knows. The caller must not accept the password (coding-guidelines §6, question 15).</summary>
    Unavailable,
}

/// <summary>Port BreachedPasswordCheck (BR-002). The password itself must not leave the system.</summary>
internal interface IBreachedPasswordCheck
{
    Task<BreachCheck> CheckAsync(string password, CancellationToken cancellationToken);
}
