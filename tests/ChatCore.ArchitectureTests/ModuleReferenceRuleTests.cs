using System.Xml.Linq;
using static ChatCore.ArchitectureTests.SampleModules;

namespace ChatCore.ArchitectureTests;

/// <summary>ADR-0002 rule 1: a module uses another module only through its Contracts.</summary>
public sealed class ModuleReferenceRuleTests
{
    private const string Identity = "ChatCore.Identity";
    private const string Messaging = "ChatCore.Messaging";

    [Fact]
    public void Module_using_the_internals_of_another_module_is_reported()
    {
        var violations = FindViolations(
            (Identity, """
                [assembly: System.Runtime.CompilerServices.InternalsVisibleTo("ChatCore.Messaging")]
                namespace ChatCore.Identity.Domain { internal sealed class User; }
                """),
            (Messaging, """
                namespace ChatCore.Messaging.Infrastructure
                {
                    internal sealed class Reader { public object Read() => new ChatCore.Identity.Domain.User(); }
                }
                """));

        AssertReported(violations, Rule.ModuleReference, "ChatCore.Identity.Domain.User");
    }

    [Fact]
    public void Contracts_using_the_main_assembly_of_another_module_is_reported()
    {
        var violations = FindViolations(
            (Identity, "namespace ChatCore.Identity { public static class IdentityModule; }"),
            ("ChatCore.Messaging.Contracts", """
                namespace ChatCore.Messaging.Contracts
                {
                    public static class Leak { public static System.Type Type => typeof(ChatCore.Identity.IdentityModule); }
                }
                """));

        AssertReported(violations, Rule.ModuleReference, "ChatCore.Identity.IdentityModule");
    }

    [Fact]
    public void Application_using_the_contracts_of_another_module_is_allowed()
    {
        var violations = FindViolations(
            ("ChatCore.Identity.Contracts", "namespace ChatCore.Identity.Contracts { public interface IUserDirectory; }"),
            (Messaging, """
                namespace ChatCore.Messaging.Application
                {
                    internal sealed class Send(ChatCore.Identity.Contracts.IUserDirectory users) { public object Users => users; }
                }
                """));

        Assert.Empty(violations);
    }

    [Theory]
    [InlineData("ChatCore.Identity", "../../Identity/ChatCore.Identity/ChatCore.Identity.csproj", false)]
    [InlineData("ChatCore.Identity", @"..\..\Identity\ChatCore.Identity\ChatCore.Identity.csproj", false)]
    [InlineData("ChatCore.Host", "../../../ChatCore.Host/ChatCore.Host.csproj", false)]
    [InlineData("ChatCore.Identity.Contracts", "../../Identity/x/ChatCore.Identity.Contracts.csproj", true)]
    [InlineData("ChatCore.Messaging.Contracts", "../ChatCore.Messaging.Contracts/ChatCore.Messaging.Contracts.csproj", true)]
    public void Project_reference_is_allowed_only_to_contracts(string target, string include, bool allowed)
    {
        var project = new XDocument(new XElement("Project", new XElement(
            "ItemGroup", new XElement("ProjectReference", new XAttribute("Include", include)))));

        var violations = ModuleBoundaries.FindProjectReferenceViolations(Messaging, project);

        if (allowed)
        {
            Assert.Empty(violations);
        }
        else
        {
            AssertReported(violations, Rule.ModuleReference, target);
        }
    }
}
