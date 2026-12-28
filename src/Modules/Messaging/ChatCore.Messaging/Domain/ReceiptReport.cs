namespace ChatCore.Messaging.Domain;

/// <summary>What one device said it has received or read. Reading a message includes having received it (BR-014).</summary>
internal sealed record ReceiptReport(
    Guid ConversationId, Guid UserId, Guid? DeviceId, long DeliveredSeq, long ReadSeq);

/// <summary>
/// The largest pointers that the devices of one person have reported for one conversation. One row per person and
/// conversation is written, however many messages and devices there were (ADR-0010).
/// </summary>
internal sealed record MergedReceipt(
    Guid ConversationId, Guid UserId, long DeliveredSeq, Guid? DeliveredBy, long ReadSeq, Guid? ReadBy)
{
    public static IReadOnlyList<MergedReceipt> Merge(IEnumerable<ReceiptReport> reports) =>
    [
        .. reports.GroupBy(report => (report.ConversationId, report.UserId)).Select(person =>
        {
            var delivered = person.MaxBy(report => Math.Max(report.DeliveredSeq, report.ReadSeq))!;
            var read = person.MaxBy(report => report.ReadSeq)!;
            return new MergedReceipt(
                person.Key.ConversationId,
                person.Key.UserId,
                Math.Max(delivered.DeliveredSeq, delivered.ReadSeq),
                delivered.DeviceId,
                read.ReadSeq,
                read.DeviceId);
        }),
    ];
}

/// <summary>The pointers of a person as they are stored now, and as they were before.</summary>
internal sealed record StoredReceipt(
    Guid ConversationId, Guid UserId, long DeliveredSeq, long ReadSeq, long DeliveredBefore, long ReadBefore)
{
    public bool HasMoved => DeliveredSeq != DeliveredBefore || ReadSeq != ReadBefore;

    /// <summary>
    /// The device that has reported exactly what changed, so that it need not be told. Null when several devices did, or
    /// when something else was stored than was reported: then every device is told.
    /// </summary>
    public Guid? FindInformedDevice(MergedReceipt merged)
    {
        var devices = new List<Guid?>();
        if (DeliveredSeq != DeliveredBefore)
        {
            devices.Add(DeliveredSeq == merged.DeliveredSeq ? merged.DeliveredBy : null);
        }

        if (ReadSeq != ReadBefore)
        {
            devices.Add(ReadSeq == merged.ReadSeq ? merged.ReadBy : null);
        }

        return devices.Distinct().ToArray() is [var only] ? only : null;
    }
}
