using static ChatCore.ArchitectureTests.SampleModules;

namespace ChatCore.ArchitectureTests;

/// <summary>CG-05: domain and application do not reference infrastructure SDKs or ASP.NET Core.</summary>
public sealed class InfrastructureSdkRuleTests
{
    // One case per place in which C# code can mention a type.
    [Theory]
    [InlineData("public Microsoft.AspNetCore.Http.HttpContext? Property { get; }")]
    [InlineData("public void Parameter(Microsoft.AspNetCore.Http.HttpContext context) { }")]
    [InlineData("public object Body() => new Microsoft.AspNetCore.Http.DefaultHttpContext();")]
    [InlineData("public System.Type TypeOf() => typeof(Microsoft.AspNetCore.Http.HttpContext);")]
    [InlineData("public System.Func<object> Lambda() => () => new Microsoft.AspNetCore.Http.DefaultHttpContext();")]
    [InlineData("public System.Func<object> Closure(int i) => () => i + new Microsoft.AspNetCore.Http.DefaultHttpContext().ToString();")]
    [InlineData("public async System.Threading.Tasks.Task Async() { await System.Threading.Tasks.Task.Yield(); new Microsoft.AspNetCore.Http.DefaultHttpContext(); }")]
    [InlineData("public System.Collections.Generic.IEnumerable<object> Iterator() { yield return new Microsoft.AspNetCore.Http.DefaultHttpContext(); }")]
    [InlineData("public System.Collections.Generic.List<Microsoft.AspNetCore.Http.HttpContext> Generic = new();")]
    [InlineData("public void Constraint<T>() where T : Microsoft.AspNetCore.Http.HttpContext { }")]
    [InlineData("public void Catch() { try { System.Console.WriteLine(); } catch (Microsoft.AspNetCore.Http.BadHttpRequestException) { } }")]
    [InlineData("public bool Is(object o) => o is Microsoft.AspNetCore.Http.HttpContext;")]
    [InlineData("[Microsoft.AspNetCore.Mvc.HttpGet] public void Attribute() { }")]
    [InlineData("public void ParameterAttribute([Microsoft.AspNetCore.Mvc.FromBody] int i) { }")]
    [InlineData("public void CatchWhen(int i) { try { System.Console.WriteLine(); } catch (Microsoft.AspNetCore.Http.BadHttpRequestException) when (i > 0) { } }")]
    [InlineData("public async System.Threading.Tasks.Task CatchAsync() { try { await System.Threading.Tasks.Task.Yield(); } catch (Microsoft.AspNetCore.Http.BadHttpRequestException) { } }")]
    [InlineData("public System.Action CatchInLambda() => () => { try { System.Console.WriteLine(); } catch (Microsoft.AspNetCore.Http.BadHttpRequestException) { } };")]
    [InlineData("public class Nested : Microsoft.AspNetCore.Http.BadHttpRequestException { public Nested() : base(\"\") { } }")]
    [InlineData("public interface INested : Microsoft.AspNetCore.Http.IMiddleware;")]
    [InlineData("public Microsoft.AspNetCore.Http.HttpContext[]? Array;")]
    [InlineData("public object GenericArgument() => System.Array.Empty<Microsoft.AspNetCore.Http.HttpContext>();")]
    [InlineData("public int StaticCall() => Microsoft.AspNetCore.Http.HttpMethods.IsGet(\"\") ? 1 : 0;")]
    [InlineData("public object LocalFunction() { return Create(); static object Create() => new Microsoft.AspNetCore.Http.DefaultHttpContext(); }")]
    [InlineData("public delegate void Handler(Microsoft.AspNetCore.Http.HttpContext context);")]
    [InlineData("public object Field = new Microsoft.AspNetCore.Http.DefaultHttpContext();")]
    [InlineData("public (int, Microsoft.AspNetCore.Http.HttpContext?) Tuple() => default;")]
    public void Domain_mentioning_a_framework_type_is_reported(string member)
    {
        AssertReported(CheckMember("Domain", member), Rule.InfrastructureSdk, "Microsoft.AspNetCore");
    }

    [Theory]
    [InlineData("Domain")]
    [InlineData("Application")]
    [InlineData("Application.Ports")]
    public void Domain_or_application_referencing_an_infrastructure_SDK_is_reported(string layer)
    {
        var violations = CheckMember(layer, "public Microsoft.EntityFrameworkCore.DbContext? Db { get; }");

        AssertReported(violations, Rule.InfrastructureSdk, "Microsoft.EntityFrameworkCore");
    }

    [Theory]
    [InlineData("public System.Data.Common.DbConnection? Connection { get; }")]
    [InlineData("public System.Net.Http.HttpClient? Client { get; }")]
    [InlineData("public System.Net.Sockets.Socket? Socket { get; }")]
    public void Application_using_a_database_or_network_client_of_the_base_library_is_reported(string member)
    {
        AssertReported(CheckMember("Application", member), Rule.InfrastructureSdk, "System.");
    }

    [Fact]
    public void Contracts_exposing_an_infrastructure_SDK_is_reported()
    {
        var violations = FindViolations(("ChatCore.Messaging.Contracts", """
            namespace ChatCore.Messaging.Contracts
            {
                public interface ILeak { Microsoft.EntityFrameworkCore.DbContext Db { get; } }
            }
            """));

        AssertReported(violations, Rule.InfrastructureSdk, "Microsoft.EntityFrameworkCore.DbContext");
    }

    [Fact]
    public void Domain_and_application_may_use_the_Platform_library()
    {
        Assert.Empty(FindViolations(
            ("ChatCore.Platform", "namespace ChatCore.Platform { public interface IOutboxWriter; public record Result; }"),
            ("ChatCore.Messaging", """
                namespace ChatCore.Messaging.Domain
                {
                    internal sealed class Rules { public ChatCore.Platform.Result Check() => new(); }
                }
                namespace ChatCore.Messaging.Application
                {
                    internal sealed class Send(ChatCore.Platform.IOutboxWriter outbox) { public object Outbox => outbox; }
                }
                """)));
    }

    [Theory]
    [InlineData("Infrastructure", "public Microsoft.EntityFrameworkCore.DbContext? Db { get; }")]
    [InlineData("Endpoints", "public Microsoft.AspNetCore.Http.HttpContext? Context { get; }")]
    [InlineData("Application", "public Microsoft.Extensions.Logging.ILogger? Logger { get; }")]
    [InlineData("Domain", "public System.Collections.Immutable.ImmutableArray<System.Uri> Links { get; }")]
    [InlineData("Domain", "public T Generic<T>(T value) where T : System.IComparable<T> => value;")]
    [InlineData("Domain", "public void Catch() { try { System.Console.WriteLine(); } catch (System.InvalidOperationException) { } }")]
    [InlineData("Application", "public void CatchGeneric<T>(System.Action a) where T : System.Exception { try { a(); } catch (T) { } }")]
    [InlineData("Domain", "public enum State { On } public string Name(State s) => s switch { State.On => \"on\", _ => \"\" };")]
    [InlineData("Domain", "public record Value(int Id); public object Anonymous(int i) => new { i };")]
    public void Permitted_external_dependency_is_allowed(string layer, string member)
    {
        Assert.Empty(CheckMember(layer, member));
    }
}
