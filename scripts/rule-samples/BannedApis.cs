namespace RuleSamples;

/// <summary>CG-24, CG-30: one member of every group in BannedSymbols.txt.</summary>
public static class BannedApis
{
    public static object[] Time() =>
    [
        DateTime.Now, // expect: RS0030
        DateTime.UtcNow, // expect: RS0030
        DateTimeOffset.Now, // expect: RS0030
        DateTimeOffset.UtcNow, // expect: RS0030
        Guid.NewGuid(), // expect: RS0030
        Guid.CreateVersion7(), // expect: RS0030
    ];

    public static int Blocking(Task<int> task, ValueTask<int> valueTask)
    {
        task.Wait(); // expect: RS0030
        Task.WaitAll(task); // expect: RS0030
        Task.WaitAny(task); // expect: RS0030
        Thread.Sleep(1); // expect: RS0030
        return task.Result // expect: RS0030
            + valueTask.Result // expect: RS0030
            + task.GetAwaiter().GetResult() // expect: RS0030
            + valueTask.GetAwaiter().GetResult() // expect: RS0030
            + task.ConfigureAwait(false).GetAwaiter().GetResult() // expect: RS0030
            + valueTask.ConfigureAwait(false).GetAwaiter().GetResult(); // expect: RS0030
    }
}
