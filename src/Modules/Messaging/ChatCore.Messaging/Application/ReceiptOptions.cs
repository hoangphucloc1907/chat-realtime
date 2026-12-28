using System.ComponentModel.DataAnnotations;

namespace ChatCore.Messaging.Application;

/// <summary>How the worker collects receipts (ADR-0010 §2, RB-08). The defaults are an ASSUMPTION of the ADR.</summary>
internal sealed class ReceiptOptions
{
    public const string Section = "Receipts";

    [Range(1, 5_000)]
    public int BatchSize { get; set; } = 500;

    /// <summary>The time from one batch to the next, unless the batches are full.</summary>
    [Range(0, 10_000)]
    public int BatchWindowMs { get; set; } = 200;
}
