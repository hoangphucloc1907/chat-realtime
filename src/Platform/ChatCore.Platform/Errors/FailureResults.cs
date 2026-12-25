using ChatCore.Platform.Results;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace ChatCore.Platform.Errors;

public static class FailureResults
{
    /// <summary>Problem Details for a predictable failure; <see cref="ProblemWriter"/> adds title and trace_id.</summary>
    public static IResult ToProblem(this Failure failure)
    {
        ArgumentNullException.ThrowIfNull(failure);
        var problem = new ProblemDetails
        {
            Status = failure.Kind switch
            {
                FailureKind.Invalid => StatusCodes.Status400BadRequest,
                FailureKind.Unauthenticated => StatusCodes.Status401Unauthorized,
                FailureKind.NotFound => StatusCodes.Status404NotFound,
                FailureKind.Forbidden => StatusCodes.Status403Forbidden,
                FailureKind.Conflict => StatusCodes.Status409Conflict,
                FailureKind.Gone => StatusCodes.Status410Gone,
                FailureKind.TooLarge => StatusCodes.Status413PayloadTooLarge,
                FailureKind.UnsupportedType => StatusCodes.Status415UnsupportedMediaType,
                FailureKind.RuleViolation => StatusCodes.Status422UnprocessableEntity,
                FailureKind.RateLimited => StatusCodes.Status429TooManyRequests,
                FailureKind.Unavailable => StatusCodes.Status503ServiceUnavailable,
                _ => throw new ArgumentOutOfRangeException(nameof(failure)),
            },
            Detail = failure.Detail,
        };
        if (failure.Field is not null)
        {
            problem.Extensions["errors"] =
                new[] { new { pointer = failure.Field, code = failure.Code, detail = failure.Detail } };
        }
        else
        {
            problem.Extensions["code"] = failure.Code;
        }

        if (failure.RetryAfter is { } wait)
        {
            // Rounded up, or a client that waits exactly this long would be too early.
            problem.Extensions[ProblemWriter.RetryAfterField] = Math.Max(1, (int)Math.Ceiling(wait.TotalSeconds));
        }

        return TypedResults.Problem(problem);
    }
}
