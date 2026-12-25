using Microsoft.AspNetCore.Http;

namespace ChatCore.Platform.Errors;

/// <summary>One entry per error status in api-guidelines §3. Modules add a more specific <c>code</c> of their own.</summary>
internal sealed record ProblemKind(string Type, string Code, string EnglishTitle, string VietnameseTitle);

internal static class ProblemCatalog
{
    private static readonly ProblemKind _internalError =
        new("/problems/internal-error", "internal_error", "Internal error", "Lỗi hệ thống");

    private static readonly Dictionary<int, ProblemKind> _byStatus = new()
    {
        [StatusCodes.Status400BadRequest] =
            new("/problems/validation-error", "validation_error", "Invalid request", "Yêu cầu không hợp lệ"),
        [StatusCodes.Status401Unauthorized] =
            new("/problems/unauthorized", "unauthorized", "Sign-in required", "Cần đăng nhập"),
        [StatusCodes.Status403Forbidden] =
            new("/problems/forbidden", "forbidden", "Not allowed", "Không có quyền"),
        [StatusCodes.Status404NotFound] =
            new("/problems/not-found", "not_found", "Not found", "Không tìm thấy"),
        [StatusCodes.Status405MethodNotAllowed] =
            new("/problems/method-not-allowed", "method_not_allowed", "Method not allowed", "Phương thức không được hỗ trợ"),
        [StatusCodes.Status409Conflict] =
            new("/problems/conflict", "conflict", "Conflict", "Xung đột trạng thái"),
        [StatusCodes.Status410Gone] =
            new("/problems/gone", "gone", "No longer available", "Không còn hiệu lực"),
        [StatusCodes.Status413PayloadTooLarge] =
            new("/problems/payload-too-large", "payload_too_large", "Too large", "Vượt quá dung lượng cho phép"),
        [StatusCodes.Status415UnsupportedMediaType] =
            new("/problems/unsupported-media-type", "unsupported_media_type", "Unsupported type", "Định dạng không được hỗ trợ"),
        [StatusCodes.Status422UnprocessableEntity] =
            new("/problems/business-rule", "business_rule", "Not possible", "Không thể thực hiện"),
        [StatusCodes.Status429TooManyRequests] =
            new("/problems/rate-limited", "rate_limited", "Too many requests", "Quá nhiều yêu cầu"),
        [StatusCodes.Status500InternalServerError] = _internalError,
        [StatusCodes.Status503ServiceUnavailable] =
            new("/problems/unavailable", "unavailable", "Temporarily unavailable", "Tạm thời không khả dụng"),
    };

    /// <summary>Every status that has an entry of its own.</summary>
    public static IReadOnlyCollection<int> Statuses => _byStatus.Keys;

    public static ProblemKind For(int status) =>
        _byStatus.TryGetValue(status, out var kind) ? kind
        : status >= 500 ? _internalError
        : _byStatus[StatusCodes.Status400BadRequest];
}
