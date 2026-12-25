using Microsoft.Extensions.Options;

namespace ChatCore.Platform.Configuration;

public static class StartupErrors
{
    /// <summary>
    /// When invalid configuration ends the process, prints the settings to fix instead of a stack trace and exits with
    /// code 1 (CG-07). Other unhandled exceptions keep the behaviour of the runtime.
    /// </summary>
    public static void ExitCleanlyOnInvalidConfiguration() =>
        AppDomain.CurrentDomain.UnhandledException += (_, unhandled) =>
        {
            if (unhandled.ExceptionObject is Exception exception && Find(exception) is { Count: > 0 } errors)
            {
                Console.Error.WriteLine("Invalid configuration, the process stops: " + string.Join(" ", errors));
                Environment.Exit(1);
            }
        };

    private static IReadOnlyList<string> Find(Exception exception) => exception switch
    {
        OptionsValidationException invalid => [.. invalid.Failures],
        // The host collects the errors of all options before it stops.
        AggregateException aggregate when aggregate.InnerExceptions.All(inner => inner is OptionsValidationException) =>
            [.. aggregate.InnerExceptions.SelectMany(Find)],
        _ => [],
    };
}
