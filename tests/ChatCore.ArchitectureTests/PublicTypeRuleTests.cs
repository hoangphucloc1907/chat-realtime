using static ChatCore.ArchitectureTests.SampleModules;

namespace ChatCore.ArchitectureTests;

/// <summary>CG-12: the only public type outside Contracts is the composition class.</summary>
public sealed class PublicTypeRuleTests
{
    private const string Messaging = "ChatCore.Messaging";

    [Theory]
    [InlineData("namespace ChatCore.Messaging.Domain { public sealed class Leaked; }")]
    [InlineData("namespace ChatCore.Messaging.Application.Ports { public interface Leaked; }")]
    [InlineData("namespace ChatCore.Messaging { public static class MessagingModule { public sealed class Leaked; } }")]
    [InlineData("namespace ChatCore.Messaging.Infrastructure { public static class LeakedModule; }")]
    public void Public_type_outside_contracts_is_reported(string source)
    {
        AssertReported(FindViolations((Messaging, source)), Rule.PublicType, "Leaked");
    }

    [Fact]
    public void Public_contracts_and_composition_class_are_allowed()
    {
        Assert.Empty(FindViolations(
            ("ChatCore.Messaging.Contracts", "namespace ChatCore.Messaging.Contracts { public interface IMembershipQuery; }"),
            (Messaging, "namespace ChatCore.Messaging { public static class MessagingModule; }")));
    }
}
