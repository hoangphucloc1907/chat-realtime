using Microsoft.Extensions.Logging;

namespace RuleSamples;

/// <summary>Nullable, CG-20, CG-30, CG-31, CG-32, CG-38.</summary>
public static class AsyncAndLogging
{
    public static int Nullable(string? text) => text.Length; // expect: CS8602

    public static async void Fire() => await Task.Yield(); // expect: VSTHRD100

    public static void Lambda(List<int> items) => items.ForEach(async _ => await Task.Yield()); // expect: VSTHRD101

    public static void Forget() => Task.Delay(1); // expect: VSTHRD110

    public static async Task Unsuffixed(Stream stream, CancellationToken cancellationToken) // expect: VSTHRD200
    {
        await stream.FlushAsync(); // expect: CA2016
        cancellationToken.ThrowIfCancellationRequested();
    }

    public static void Log(ILogger logger, string name)
    {
        logger.LogInformation("Hello {Name}", name); // expect: CA1848
        logger.LogInformation($"Hello {name}"); // expect: CA1848, CA2254
    }
}
