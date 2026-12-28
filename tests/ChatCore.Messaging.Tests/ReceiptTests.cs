using ChatCore.Messaging.Domain;

namespace ChatCore.Messaging.Tests;

/// <summary>ADR-0010 §2: many reports become one row per person and conversation.</summary>
public sealed class ReceiptTests
{
    private static readonly Guid _conversation = Guid.Parse("0193b0d1-1111-7aaa-8bbb-ccccdddd0001");
    private static readonly Guid _bob = Guid.Parse("0193b0d1-1111-7aaa-8bbb-ccccdddd0002");
    private static readonly Guid _phone = Guid.Parse("0193b0d1-1111-7aaa-8bbb-ccccdddd0003");
    private static readonly Guid _laptop = Guid.Parse("0193b0d1-1111-7aaa-8bbb-ccccdddd0004");

    [Fact]
    public void Largest_pointers_win_in_any_order()
    {
        ReceiptReport[] reports = [Report(_phone, 4, 0), Report(_laptop, 0, 7), Report(_phone, 9, 0), Report(_phone, 0, 3)];

        foreach (var order in (IEnumerable<ReceiptReport>[])[reports, reports.Reverse()])
        {
            Assert.Equal(
                new MergedReceipt(_conversation, _bob, 9, _phone, 7, _laptop), Assert.Single(MergedReceipt.Merge(order)));
        }
    }

    [Fact]
    public void Whoever_has_read_a_message_has_received_it() =>
        Assert.Equal(
            new MergedReceipt(_conversation, _bob, 7, _laptop, 7, _laptop),
            Assert.Single(MergedReceipt.Merge([Report(_phone, 4, 0), Report(_laptop, 0, 7)])));

    [Fact]
    public void People_and_conversations_stay_apart() =>
        Assert.Equal(3, MergedReceipt.Merge(
        [
            Report(_phone, 1, 1),
            Report(_phone, 1, 1) with { UserId = _laptop },
            Report(_phone, 1, 1) with { ConversationId = _laptop },
        ]).Count);

    [Theory]
    // Delivered and read before and now; whether the phone, which has reported 9 and 7, need not be told.
    [InlineData(4, 3, 9, 7, true)]
    [InlineData(9, 3, 9, 7, true)]
    [InlineData(4, 8, 9, 8, true)] // Had read more already.
    [InlineData(4, 3, 6, 6, false)] // The conversation ends at 6.
    [InlineData(9, 7, 9, 7, false)] // Told again after a failure.
    public void Device_that_reported_what_is_stored_now_knows_it(
        long deliveredBefore, long readBefore, long delivered, long read, bool isInformed)
    {
        var merged = Assert.Single(MergedReceipt.Merge([Report(_phone, 9, 7)]));

        var stored = new StoredReceipt(_conversation, _bob, delivered, read, deliveredBefore, readBefore);

        Assert.Equal(isInformed ? _phone : null, stored.FindInformedDevice(merged));
    }

    [Fact]
    public void When_two_devices_have_contributed_both_are_told()
    {
        var merged = Assert.Single(MergedReceipt.Merge([Report(_phone, 9, 0), Report(_laptop, 0, 7)]));

        Assert.Null(new StoredReceipt(_conversation, _bob, 9, 7, 0, 0).FindInformedDevice(merged));
        // Only the pointer of one of them has moved.
        Assert.Equal(_laptop, new StoredReceipt(_conversation, _bob, 12, 7, 12, 0).FindInformedDevice(merged));
    }

    private static ReceiptReport Report(Guid device, long delivered, long read) =>
        new(_conversation, _bob, device, delivered, read);
}
