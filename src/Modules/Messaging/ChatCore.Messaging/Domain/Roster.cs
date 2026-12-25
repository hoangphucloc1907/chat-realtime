using ChatCore.Platform.Results;

namespace ChatCore.Messaging.Domain;

internal readonly record struct MemberState(string Role, bool IsCurrent);

/// <summary>Who will be added; everyone else in the request is a member already.</summary>
internal sealed record Addition(IReadOnlyList<Guid> Added, IReadOnlyList<Guid> AlreadyMembers)
{
    public bool IsSameAs(Addition other) => Added.SequenceEqual(other.Added);
}

internal enum RoleChange
{
    /// <summary>The person gets the role; everybody else keeps theirs.</summary>
    Change,

    /// <summary>The person becomes the owner, and the owner gets <see cref="Roster.RoleOfPreviousOwner"/>.</summary>
    Transfer,

    /// <summary>The person has the role already, so there is nothing left to do.</summary>
    Unchanged,
}

internal enum Removal
{
    Remove,

    /// <summary>The person is not a member any more, so there is nothing left to do.</summary>
    AlreadyGone,
}

/// <summary>
/// The part of a conversation that decides who may change its members (BR-005 to BR-007). The rules are applied twice:
/// before the transaction, to prepare the system message, and again under the lock of the conversation, which counts.
/// </summary>
/// <param name="Kind"><c>direct</c> or <c>group</c>.</param>
/// <param name="MemberCount">The current members.</param>
/// <param name="People">Current and former members among the people the request is about, and the caller.</param>
internal sealed record Roster(string Kind, int MemberCount, IReadOnlyDictionary<Guid, MemberState> People)
{
    /// <summary>They keep managing the group, and the new owner can take that away.</summary>
    public const string RoleOfPreviousOwner = "admin";

    private const int MaxMembers = 500; // BR-005

    private static readonly Failure _notAGroup = new(
        FailureKind.RuleViolation, "conversation.not_a_group", "Only groups have members that can be changed.");

    private static readonly Failure _roleRequired = new(
        FailureKind.Forbidden, "group.role_required", "Your role in the group does not allow this.");

    private static readonly Failure _ownerMustTransfer = new(
        FailureKind.RuleViolation,
        "group.owner_must_transfer",
        "The owner has to transfer the ownership first.");

    public Result<Addition> PlanAddition(Guid caller, IReadOnlyList<Guid> userIds)
    {
        if (CheckManager(caller) is { } failure)
        {
            return failure;
        }

        var addition = new Addition(
            [.. userIds.Where(user => !IsCurrent(user))], [.. userIds.Where(IsCurrent)]);
        return addition.Added.Count > 0 && MemberCount + addition.Added.Count > MaxMembers
            ? new Failure(
                FailureKind.RuleViolation, "group.too_many_members", $"A group has at most {MaxMembers} members.")
            : addition;
    }

    public Result<Removal> PlanRemoval(Guid caller, Guid person) =>
        caller == person ? PlanLeaving(person) : PlanRemovalOfOther(caller, person);

    private Result<Removal> PlanLeaving(Guid person)
    {
        if (!People.TryGetValue(person, out var me))
        {
            return Failure.NotFound;
        }

        if (Kind != "group")
        {
            return _notAGroup;
        }

        return me switch
        {
            { IsCurrent: false } => Removal.AlreadyGone,
            // Alone, the owner may go, and the group is archived (BR-007).
            { Role: "owner" } when MemberCount > 1 => _ownerMustTransfer,
            _ => Removal.Remove,
        };
    }

    private Result<Removal> PlanRemovalOfOther(Guid caller, Guid person)
    {
        if (CheckManager(caller) is { } failure)
        {
            return failure;
        }

        if (!People.TryGetValue(person, out var target))
        {
            return Failure.NotFound;
        }

        return target switch
        {
            { IsCurrent: false } => Removal.AlreadyGone,
            { Role: "member" } => Removal.Remove,
            { Role: "admin" } when People[caller].Role == "owner" => Removal.Remove,
            _ => _roleRequired,
        };
    }

    /// <param name="caller">Who asks for it.</param>
    /// <param name="person">Whose role it is about.</param>
    /// <param name="role">The new role; <c>owner</c> transfers the ownership.</param>
    public Result<RoleChange> PlanRoleChange(Guid caller, Guid person, string role)
    {
        if (!IsCurrent(caller))
        {
            return Failure.NotFound;
        }

        if (Kind != "group")
        {
            return _notAGroup;
        }

        var isAlready = IsCurrent(person) && People[person].Role == role;
        return People[caller].Role switch
        {
            // The previous owner sends the transfer again, because its answer was lost.
            RoleOfPreviousOwner when role == "owner" && isAlready => RoleChange.Unchanged,
            not "owner" => _roleRequired,
            _ when !IsCurrent(person) => Failure.NotFound,
            _ when isAlready => RoleChange.Unchanged,
            _ when caller == person => _ownerMustTransfer,
            _ => role == "owner" ? RoleChange.Transfer : RoleChange.Change,
        };
    }

    /// <summary>A former member gets the same answer as somebody who never was one (CG-28).</summary>
    private Failure? CheckManager(Guid caller) =>
        !IsCurrent(caller) ? Failure.NotFound
        : Kind != "group" ? _notAGroup
        : People[caller].Role is "owner" or "admin" ? null
        : _roleRequired;

    public bool IsCurrent(Guid user) => People.TryGetValue(user, out var member) && member.IsCurrent;
}
