using System.Net;
using System.Text.Json;
using ChatCore.Platform.Errors;

namespace ChatCore.Host.Tests;

/// <summary>STORY-0008: errors follow RFC 9457 and carry the trace_id (api-guidelines §4).</summary>
public sealed class ProblemDetailsTests
{
    private const string TraceId = "4bf92f3577b34da6a3ce929d0e0e4736";

    [Theory]
    [InlineData("/v1/unknown", 404, "/problems/not-found", "not_found")]
    [InlineData("/test/throw", 500, "/problems/internal-error", "internal_error")]
    [InlineData("/test/bad-request", 413, "/problems/payload-too-large", "payload_too_large")]
    public async Task Error_is_a_problem_with_the_trace_id(string path, int status, string type, string code)
    {
        using var host = new TestHost("api");

        var (response, problem, _) = await SendAsync(host, path);

        Assert.Equal(status, (int)response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal(type, problem.GetProperty("type").GetString());
        Assert.Equal(code, problem.GetProperty("code").GetString());
        Assert.Equal(status, problem.GetProperty("status").GetInt32());
        Assert.Equal(path, problem.GetProperty("instance").GetString());
        Assert.Equal(TraceId, problem.GetProperty("trace_id").GetString());
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.False(string.IsNullOrEmpty(problem.GetProperty("title").GetString()));
    }

    [Fact]
    public async Task Failure_of_a_module_keeps_its_code_and_has_type_and_title_of_the_catalogue()
    {
        using var host = new TestHost("api");
        Assert.NotEmpty(ProblemCatalog.Statuses);
        foreach (var status in ProblemCatalog.Statuses)
        {
            var (response, problem, _) = await SendAsync(host, $"/test/problem?status={status}", ("Accept-Language", "vi"));

            var kind = ProblemCatalog.For(status);
            Assert.StartsWith("/problems/", kind.Type, StringComparison.Ordinal);
            Assert.Equal(
                (status, kind.Type, kind.VietnameseTitle, "test.specific"),
                ((int)response.StatusCode,
                    problem.GetProperty("type").GetString(),
                    problem.GetProperty("title").GetString(),
                    problem.GetProperty("code").GetString()));
        }
    }

    [Theory]
    [InlineData("Demo")]
    [InlineData("Development")]
    public async Task Unexpected_error_exposes_no_internal_detail(string environment)
    {
        using var host = new TestHost("api", environment);

        var (_, _, body) = await SendAsync(host, "/test/throw");

        Assert.DoesNotContain("internal detail", body, StringComparison.Ordinal);
        Assert.DoesNotContain("InvalidOperationException", body, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("vi", "Không tìm thấy")]
    [InlineData("vi-VN,en;q=0.5", "Không tìm thấy")]
    [InlineData("en;q=0.9,vi;q=0.1", "Not found")]
    [InlineData("fr", "Not found")]
    public async Task Title_follows_the_language_of_the_caller(string language, string title)
    {
        using var host = new TestHost("api");

        var (_, problem, _) = await SendAsync(host, "/v1/unknown", ("Accept-Language", language));

        Assert.Equal(title, problem.GetProperty("title").GetString());
    }

    [Fact]
    public async Task Problem_is_sent_whatever_the_Accept_header_says()
    {
        using var host = new TestHost("api");

        var (response, _, _) = await SendAsync(host, "/v1/unknown", ("Accept", "text/html"));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task Validation_problem_lists_the_fields()
    {
        using var host = new TestHost("api");

        var (response, problem, _) = await SendAsync(host, "/test/validation");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var error = Assert.Single(problem.GetProperty("errors").EnumerateArray());
        Assert.Equal("/content/0/text", error.GetProperty("pointer").GetString());
        Assert.Equal("too long", error.GetProperty("detail").GetString());
    }

    private static async Task<(HttpResponseMessage Response, JsonElement Problem, string Body)> SendAsync(
        TestHost host, string path, params (string Name, string Value)[] headers)
    {
        var client = host.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Add("traceparent", $"00-{TraceId}-00f067aa0ba902b7-01");
        foreach (var (name, value) in headers)
        {
            request.Headers.Add(name, value);
        }

        var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        return (response, JsonDocument.Parse(body).RootElement, body);
    }
}
