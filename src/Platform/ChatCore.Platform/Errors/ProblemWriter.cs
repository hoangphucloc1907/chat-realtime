using System.Diagnostics;
using System.Globalization;
using Microsoft.AspNetCore.Http;

namespace ChatCore.Platform.Errors;

/// <summary>
/// Writes every error as RFC 9457 Problem Details with <c>code</c> and <c>trace_id</c> (api-guidelines §4). Replaces the
/// default writer, which sends an empty body when the Accept header does not mention JSON.
/// </summary>
internal sealed class ProblemWriter : IProblemDetailsWriter
{
    public const string RetryAfterField = "retry_after_seconds";

    public bool CanWrite(ProblemDetailsContext context) => true;

    public async ValueTask WriteAsync(ProblemDetailsContext context)
    {
        var http = context.HttpContext;
        var problem = context.ProblemDetails;
        var status = problem.Status ?? http.Response.StatusCode;
        var kind = ProblemCatalog.For(status);

        // The framework fills Type and Title with its own texts, so they count only when a module also set a code.
        var isSpecific = problem.Extensions.ContainsKey("code");
        problem.Status = status;
        problem.Type = isSpecific ? problem.Type ?? kind.Type : kind.Type;
        problem.Title = isSpecific && problem.Title is not null ? problem.Title
            : PrefersVietnamese(http.Request) ? kind.VietnameseTitle : kind.EnglishTitle;
        problem.Instance ??= http.Request.Path;
        problem.Extensions.TryAdd("code", kind.Code);
        if (problem is HttpValidationProblemDetails validation)
        {
            // The contract has a list of JSON Pointers instead of the framework's dictionary.
            problem.Extensions["errors"] = validation.Errors
                .SelectMany(field => field.Value.Select(detail => new { pointer = field.Key, detail }))
                .ToArray();
        }

        // Overwrites the "traceId" of the framework with the name in the contract.
        problem.Extensions.Remove("traceId");
        problem.Extensions["trace_id"] = Activity.Current?.TraceId.ToHexString() ?? http.TraceIdentifier;

        http.Response.StatusCode = status;
        if (problem.Extensions.TryGetValue(RetryAfterField, out var seconds))
        {
            http.Response.Headers.RetryAfter = Convert.ToString(seconds, CultureInfo.InvariantCulture);
        }
        else if (status == StatusCodes.Status503ServiceUnavailable && http.Response.Headers.RetryAfter.Count == 0)
        {
            // Temporary by definition, so the client is told to try again (api-guidelines §3).
            http.Response.Headers.RetryAfter = "1";
        }

        await http.Response.WriteAsJsonAsync(
            problem, options: null, contentType: "application/problem+json", http.RequestAborted);
    }

    private static bool PrefersVietnamese(HttpRequest request) =>
        request.GetTypedHeaders().AcceptLanguage
            .OrderByDescending(language => language.Quality ?? 1)
            .Select(language => language.Value.Value ?? "")
            .FirstOrDefault(language => IsLanguage(language, "vi") || IsLanguage(language, "en")) is { } first
        && IsLanguage(first, "vi");

    private static bool IsLanguage(string value, string language) =>
        value.Equals(language, StringComparison.OrdinalIgnoreCase)
        || value.StartsWith(language + "-", StringComparison.OrdinalIgnoreCase);
}
