using static ChatCore.ArchitectureTests.SampleModules;

namespace ChatCore.ArchitectureTests;

/// <summary>ADR-0002 rule 2: a module does not use the PostgreSQL schema of another module.</summary>
public sealed class SchemaRuleTests
{
    private const string Messaging = "ChatCore.Messaging";

    [Theory]
    [InlineData("SELECT id FROM identity.users")]
    [InlineData("select u.id from messaging.members m join \\\"identity\\\".\\\"users\\\" u on u.id = m.user_id")]
    [InlineData("SELECT 1 FROM messaging.members m,\\n identity.users u")]
    [InlineData("INSERT INTO platform.outbox_events (id) VALUES (@id)")]
    [InlineData("UPDATE trust.blocks SET x = 1")]
    [InlineData(" FROM identity.users")]
    [InlineData("CREATE INDEX ix ON identity.users (id)")]
    [InlineData("SELECT @x::identity.user_status")]
    [InlineData("SELECT 1 FROM chatcore.identity.users")]
    public void Sql_on_the_schema_of_another_module_is_reported(string sql)
    {
        var violations = CheckMember("Infrastructure", $"public const string Sql = \"{sql}\"; public string Get() => Sql;");

        AssertReported(violations, Rule.SchemaAccess, "schema");
    }

    [Fact]
    public void Sql_in_the_realtime_module_is_reported_because_the_gateway_has_no_database()
    {
        var violations = FindViolations(("ChatCore.Realtime", """
            namespace ChatCore.Realtime.Infrastructure
            {
                internal sealed class Reader { public string Sql() => "SELECT 1 FROM messaging.messages"; }
            }
            """));

        AssertReported(violations, Rule.SchemaAccess, "messaging");
    }

    [Theory]
    [InlineData("public string Sql() => \"SELECT id FROM messaging.messages\";")]
    [InlineData("public string FeatureFlag() => \"presence.typing\";")]
    [InlineData("public string EventType() => \"chatcore.identity.user.deleted.v1\";")]
    [InlineData("public string Log() => \"Skipped an event from chatcore.identity.user.deleted.v1\";")]
    [InlineData("public string Section() => \"identity\";")]
    [InlineData("public string LogUpdate() => \"Failed to update presence.typing\";")]
    [InlineData("public string LogSentence() => \"Removed the user from presence. Retrying\";")]
    [InlineData("public string Alias() => \"SELECT m.id, media.id FROM messaging.attachments media\";")]
    public void Own_schema_and_names_that_only_look_like_a_schema_are_allowed(string member)
    {
        Assert.Empty(CheckMember("Infrastructure", member));
    }

    [Theory]
    [InlineData("b.Entity<Row>().ToTable(\"users\", \"identity\");")]
    [InlineData("b.Entity<Row>(e => e.ToTable(\"users\", \"identity\"));")]
    [InlineData("b.Entity<Row>().ToTable(\"users\", \"identity\", t => t.HasComment(\"x\"));")]
    [InlineData("b.Entity<Row>().ToView(\"users\", \"identity\");")]
    [InlineData("b.HasDefaultSchema(\"identity\");")]
    public void Entity_Framework_mapping_to_the_schema_of_another_module_is_reported(string mapping)
    {
        AssertReported(CheckMapping(mapping), Rule.SchemaAccess, "identity");
    }

    [Theory]
    [InlineData("b.Entity<Row>().ToTable(\"messages\", \"messaging\");")]
    [InlineData("b.Entity<Row>().ToTable(\"media\", \"messaging\");")]
    [InlineData("b.Entity<Row>().ToTable(\"media\");")]
    [InlineData("b.Entity<Row>().Property<string>(\"Kind\").HasColumnName(\"media\");")]
    public void Entity_Framework_mapping_to_the_own_schema_is_allowed(string mapping)
    {
        Assert.Empty(CheckMapping(mapping));
    }

    [Fact]
    public void Table_attribute_with_the_schema_of_another_module_is_reported()
    {
        var violations = CheckMember("Infrastructure", """
            [System.ComponentModel.DataAnnotations.Schema.Table("users", Schema = "identity")] internal sealed class Row;
            """);

        AssertReported(violations, Rule.SchemaAccess, "identity");
    }

    [Fact]
    public void Module_without_a_known_schema_is_reported()
    {
        AssertReported(
            FindViolations(("ChatCore.Billing", "namespace ChatCore.Billing { public static class BillingModule; }")),
            Rule.SchemaAccess,
            "Billing");
    }

    private static IReadOnlyList<Violation> CheckMapping(string mapping) =>
        FindViolations((Messaging, $$"""
            using Microsoft.EntityFrameworkCore;
            namespace ChatCore.Messaging.Infrastructure
            {
                internal sealed class Row;
                internal sealed class Db : DbContext
                {
                    protected override void OnModelCreating(ModelBuilder b) { {{mapping}} }
                }
            }
            """));
}
