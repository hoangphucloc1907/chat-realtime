namespace ChatCore.Identity.Domain;

/// <summary>The states of domain-model §3.2.</summary>
internal enum UserStatus
{
    Unverified,
    Active,
    Locked,
    PendingDeletion,
    Deleted,
}
