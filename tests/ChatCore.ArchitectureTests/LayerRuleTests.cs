using static ChatCore.ArchitectureTests.SampleModules;

namespace ChatCore.ArchitectureTests;

/// <summary>CG-11 and CG-13: types live in a layer namespace and depend only on the layers in the diagram.</summary>
public sealed class LayerRuleTests
{
    private const string Messaging = "ChatCore.Messaging";

    [Theory]
    [InlineData("Domain", "Application")]
    [InlineData("Domain", "Application.Ports")]
    [InlineData("Domain", "Infrastructure")]
    [InlineData("Domain", "Endpoints")]
    [InlineData("Application", "Infrastructure")]
    [InlineData("Application", "Endpoints")]
    [InlineData("Application.Ports", "Application")]
    [InlineData("Application.Ports", "Infrastructure")]
    [InlineData("Infrastructure", "Application")]
    [InlineData("Infrastructure", "Endpoints")]
    [InlineData("Endpoints", "Infrastructure")]
    [InlineData("Endpoints", "Domain")]
    public void Layer_dependency_missing_from_the_CG13_diagram_is_reported(string source, string target)
    {
        AssertReported(CheckLayers(source, target), Rule.LayerDirection, $"ChatCore.Messaging.{target}.Target");
    }

    [Theory]
    [InlineData("Endpoints", "Application")]
    [InlineData("Application", "Domain")]
    [InlineData("Application", "Application.Ports")]
    [InlineData("Application.Ports", "Domain")]
    [InlineData("Infrastructure", "Application.Ports")]
    [InlineData("Infrastructure", "Domain")]
    public void Layer_dependency_in_the_CG13_diagram_is_allowed(string source, string target)
    {
        Assert.Empty(CheckLayers(source, target));
    }

    [Theory]
    [InlineData("Domain")]
    [InlineData("Infrastructure")]
    [InlineData("Endpoints")]
    public void Contracts_of_another_module_used_outside_application_is_reported(string layer)
    {
        var violations = FindViolations(
            ("ChatCore.Identity.Contracts", "namespace ChatCore.Identity.Contracts { public interface IUserDirectory; }"),
            (Messaging, $$"""
                namespace ChatCore.Messaging.{{layer}}
                {
                    internal sealed class Source { public ChatCore.Identity.Contracts.IUserDirectory? Users { get; } }
                }
                """));

        AssertReported(violations, Rule.LayerDirection, "ChatCore.Identity.Contracts.IUserDirectory");
    }

    [Theory]
    [InlineData("namespace ChatCore.Messaging { internal sealed class Stray; }")]
    [InlineData("namespace ChatCore.Messaging.Helpers { internal sealed class Stray; }")]
    [InlineData("internal sealed class Stray;")]
    public void Type_outside_the_layer_namespaces_is_reported(string source)
    {
        AssertReported(FindViolations((Messaging, source)), Rule.LayerPlacement, "Stray");
    }

    private static IReadOnlyList<Violation> CheckLayers(string source, string target) =>
        FindViolations((Messaging, $$"""
            namespace ChatCore.Messaging.{{target}} { internal sealed class Target; }
            namespace ChatCore.Messaging.{{source}}
            {
                internal sealed class Source { public object Use() => new ChatCore.Messaging.{{target}}.Target(); }
            }
            """));
}
