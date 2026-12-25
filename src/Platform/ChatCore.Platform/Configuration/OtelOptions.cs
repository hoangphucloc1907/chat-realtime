using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;

namespace ChatCore.Platform.Configuration;

/// <summary>OpenTelemetry export (ADR-0017).</summary>
public sealed class OtelOptions
{
    public const string Section = "Otel";

    /// <summary>OTLP over gRPC. Empty: nothing is exported, and logs still go to stdout.</summary>
    public string Endpoint { get; set; } = "";

    public double TraceSampleRatio { get; set; } = 1.0;

    /// <summary>Read while the services are being registered, so a value that is not a number is reported here.</summary>
    internal static OtelOptions Read(IConfiguration configuration)
    {
        try
        {
            return configuration.GetSection(Section).Get<OtelOptions>() ?? new OtelOptions();
        }
        catch (InvalidOperationException)
        {
            throw new OptionsValidationException(
                Section, typeof(OtelOptions), ["Otel__TraceSampleRatio must be a number between 0 and 1."]);
        }
    }
}

internal sealed class OtelOptionsValidator : IValidateOptions<OtelOptions>
{
    public ValidateOptionsResult Validate(string? name, OtelOptions options)
    {
        var errors = new List<string>();
        if (options.Endpoint.Length > 0
            && !(Uri.TryCreate(options.Endpoint, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https"))
        {
            errors.Add("Otel__Endpoint must be an http or https URL.");
        }

        if (options.TraceSampleRatio is not (>= 0 and <= 1))
        {
            errors.Add("Otel__TraceSampleRatio must be between 0 and 1.");
        }

        return errors.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(errors);
    }
}
