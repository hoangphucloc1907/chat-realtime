using System.Diagnostics;
using System.Text;
using ChatCore.Messaging.Application.Ports;
using ChatCore.Messaging.Domain;
using ChatCore.Platform.Identity;
using ChatCore.Platform.Results;

namespace ChatCore.Messaging.Application;

internal sealed record SendMessageCommand(
    Caller Sender,
    Guid ConversationId,
    Guid? ClientMsgId,
    string? Type,
    IReadOnlyList<ContentBlockInput?>? Content);

/// <summary>A block as the client sent it, not validated yet.</summary>
internal sealed record ContentBlockInput(string? Type, string? Text);

internal sealed record SentMessage(MessageView Message, bool Created);

/// <summary>Sends a text message: validate, store, then hand it to realtime delivery (flow F02).</summary>
internal sealed class SendMessageHandler(
    IMessageStore store, FanoutQueue fanout, MessagingMetrics metrics, TimeProvider time)
{
    public const string TextType = "text";
    private const int MaxTextLength = 4000;
    private const int MaxFallbackLength = 1000;

    public async Task<Result<SentMessage>> HandleAsync(
        SendMessageCommand command, CancellationToken cancellationToken)
    {
        var receivedAt = time.GetUtcNow();
        var validated = Validate(command);
        if (!validated.IsSuccess)
        {
            metrics.CountSend("invalid");
            return validated.Failure;
        }

        var (clientMsgId, block) = validated.Value;

        var stored = await store.AppendAsync(
            new NewMessage(
                UuidV7.Create(time),
                command.ConversationId,
                command.Sender.WorkspaceId,
                command.Sender.UserId,
                clientMsgId,
                TextType,
                [block],
                BuildFallback(block.Text)),
            cancellationToken);
        if (stored is null)
        {
            metrics.CountSend("not_found");
            return Failure.NotFound;
        }

        metrics.CountSend(stored.Created ? "created" : "duplicate");
        if (stored.Created)
        {
            // After the commit and without waiting: delivery decides only latency, never the ACK (ADR-0005, ADR-0008).
            fanout.Enqueue(new FanoutItem(
                stored.Message, command.Sender.DeviceId, receivedAt, Activity.Current?.Context ?? default));
        }

        return new SentMessage(MessageView.From(stored.Message, forSender: true), stored.Created);
    }

    private static Result<ValidDraft> Validate(SendMessageCommand command)
    {
        if (command.ClientMsgId is not { } clientMsgId)
        {
            return Failure.Invalid("/client_msg_id", "required", "The field is required.");
        }

        if (command.Type != TextType)
        {
            return Failure.Invalid("/type", "unsupported_type", "Only text messages can be sent.");
        }

        if (command.Content is not [var block])
        {
            return Failure.Invalid("/content", "invalid_length", "A text message has exactly one block.");
        }

        if (block?.Type != TextBlock.TypeName)
        {
            return Failure.Invalid("/content/0/type", "unsupported_type", "The block type is not known.");
        }

        const string Field = "/content/0/text";
        if (string.IsNullOrEmpty(block.Text))
        {
            return Failure.Invalid(Field, "required", "The text is empty.");
        }

        if (block.Text.Contains('\0', StringComparison.Ordinal))
        {
            return Failure.Invalid(Field, "invalid_character", "The text contains the character U+0000.");
        }

        // BR-009 counts Unicode code points, so an emoji is one character.
        if (block.Text.EnumerateRunes().Count() > MaxTextLength)
        {
            return Failure.Invalid(Field, "too_long", $"The text is longer than {MaxTextLength} characters.");
        }

        return ContentSize.OfTextBlock(block.Text) > ContentSize.Max
            ? Failure.Invalid(Field, "too_large", "The content is larger than 16 KiB as JSON.")
            : new ValidDraft(clientMsgId, new TextBlock(TextBlock.TypeName, block.Text));
    }

    /// <summary>What a client shows when it does not know the message type (ADR-0015).</summary>
    private static string BuildFallback(string text)
    {
        var fallback = new StringBuilder();
        foreach (var rune in text.EnumerateRunes().Take(MaxFallbackLength))
        {
            fallback.Append(rune);
        }

        return fallback.ToString();
    }

    private sealed record ValidDraft(Guid ClientMsgId, TextBlock Block);
}
