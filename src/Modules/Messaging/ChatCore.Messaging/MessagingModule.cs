using ChatCore.Media.Contracts;
using ChatCore.Messaging.Application;
using ChatCore.Messaging.Application.Pipeline;
using ChatCore.Messaging.Application.Ports;
using ChatCore.Messaging.Contracts;
using ChatCore.Messaging.Endpoints;
using ChatCore.Messaging.Infrastructure;
using ChatCore.Platform.Configuration;
using ChatCore.Platform.Events;
using ChatCore.Platform.Realtime;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace ChatCore.Messaging;

/// <summary>Composition point of the Messaging module in the host (CG-34).</summary>
public static class MessagingModule
{
    /// <summary>
    /// Read once at startup: an event that the handler skipped would count as processed. Without the consumer the events
    /// wait on the stream.
    /// </summary>
    private const string RepairFlag = "Features:messaging.fanout_repair";

    public static IServiceCollection AddMessagingModule(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        if (configuration.GetAppRole() is AppRole.Api)
        {
            services.AddSingleton<MessagingMetrics>();
            services.AddSingleton<MessageStoreMetrics>();
            services.AddSingleton<IMessageStore, PostgreSqlMessageStore>();
            services.AddSingleton<IRealtimeFanout, ValkeyRealtimeFanout>();
            services.AddSingleton<IRecipients, CachedRecipients>();
            services.AddSingleton<RealtimeUpdates>();
            services.AddSendPipeline();
            if (configuration.GetValue<bool>(ReceiptCommands.FlagKey))
            {
                services.AddSingleton<IAfterPersistHook, SenderReceiptHook>();
            }

            services.AddSingleton<ReadHistoryHandler>();
            services.AddSingleton<ListChangesHandler>();
            services.AddSingleton<ReadInboxHandler>();
            services.AddSingleton<AdvanceReceiptsHandler>();
            services.AddSingleton<ReadReceiptsHandler>();
            services.AddSingleton<ReadMessageReceiptsHandler>();
            services.AddSingleton<IReceiptStore, PostgreSqlReceiptStore>();
            services.AddSingleton<IInboxStore, PostgreSqlInboxStore>();
            services.AddSingleton<IConversationSettingsStore, PostgreSqlConversationSettingsStore>();
            services.AddSingleton<UpdateSettingsHandler>();
            services.AddSingleton<OpenDirectHandler>();
            services.AddSingleton<CreateGroupHandler>();
            services.AddSingleton<IConversationStore, PostgreSqlConversationStore>();
            services.AddSingleton<ListMembersHandler>();
            services.AddSingleton<AddMembersHandler>();
            services.AddSingleton<RemoveMemberHandler>();
            services.AddSingleton<ChangeRoleHandler>();
            services.AddSingleton<IMembershipStore, PostgreSqlMembershipStore>();
        }

        if (configuration.GetAppRole() is AppRole.Api or AppRole.Worker)
        {
            services.AddSingleton<PostgreSqlMessageAttachmentStore>();
            services.AddSingleton<IMessageAttachmentStore>(
                provider => provider.GetRequiredService<PostgreSqlMessageAttachmentStore>());
            services.AddSingleton<IMessageAccess>(provider => provider.GetRequiredService<PostgreSqlMessageAttachmentStore>());
            services.AddSingleton<IAttachmentReferences>(
                provider => provider.GetRequiredService<PostgreSqlMessageAttachmentStore>());
        }

        if (configuration.GetAppRole() is AppRole.Worker)
        {
            services.AddSingleton<IMembershipQuery, PostgreSqlMembershipQuery>();
            services.AddSingleton<IUnreadMessages, PostgreSqlUnreadMessages>();
            services.AddAttachmentUpdates();
        }

        if (configuration.GetAppRole() is AppRole.Worker && configuration.GetValue<bool>(RepairFlag))
        {
            services.AddFanoutRepair();
        }

        if (configuration.GetAppRole() is AppRole.Worker && configuration.GetValue<bool>(ReceiptCommands.FlagKey))
        {
            services.AddReceipts();
        }

        return services;
    }

    private static void AddFanoutRepair(this IServiceCollection services)
    {
        services.TryAddSingleton<MessagingMetrics>();
        services.TryAddSingleton<MessageStoreMetrics>();
        services.AddSingleton<IMessageStore, PostgreSqlMessageStore>();
        services.TryAddSingleton<IRealtimeFanout, ValkeyRealtimeFanout>();
        services.TryAddSingleton<IRecipients, CachedRecipients>();
        services.TryAddSingleton<IInboxStore, PostgreSqlInboxStore>();
        services.AddSingleton<MembershipChangedHook>();
        services.AddSingleton<FanoutRepair>();
        services.AddEventConsumer(
            FanoutRepair.Name,
            provider => provider.GetRequiredService<FanoutRepair>(),
            events => events.On<MessageCreatedV1>(MessageCreatedV1.EventType));
    }

    private static void AddAttachmentUpdates(this IServiceCollection services)
    {
        services.TryAddSingleton<MessagingMetrics>();
        services.TryAddSingleton<MessageStoreMetrics>();
        services.TryAddSingleton<IRealtimeFanout, ValkeyRealtimeFanout>();
        services.TryAddSingleton<IRecipients, CachedRecipients>();
        services.TryAddSingleton<IInboxStore, PostgreSqlInboxStore>();
        services.AddSingleton<RealtimeUpdates>();
        services.AddSingleton<AttachmentUpdates>();
        services.AddEventConsumer(
            AttachmentUpdates.Name,
            provider => provider.GetRequiredService<AttachmentUpdates>(),
            events => events
                .On<AttachmentReadyV1>(AttachmentReadyV1.EventType)
                .On<AttachmentRejectedV1>(AttachmentRejectedV1.EventType)
                .On<AttachmentUnavailableV1>(AttachmentUnavailableV1.EventType));
    }

    private static void AddReceipts(this IServiceCollection services)
    {
        services.AddOptions<ReceiptOptions>()
            .BindConfiguration(ReceiptOptions.Section)
            .ValidateDataAnnotations()
            .ValidateOnStart();
        services.AddSingleton(provider => provider.GetRequiredService<IOptions<ReceiptOptions>>().Value);
        services.TryAddSingleton<MessageStoreMetrics>();
        services.TryAddSingleton<IRealtimeFanout, ValkeyRealtimeFanout>();
        services.AddSingleton<ReceiptMetrics>();
        services.AddSingleton<IReceiptInbox, ValkeyReceiptInbox>();
        services.AddSingleton<IReceiptStore, PostgreSqlReceiptStore>();
        services.AddSingleton<ReceiptSummaries>();
        services.AddHostedService(provider => provider.GetRequiredService<ReceiptSummaries>());
        services.AddHostedService<ReceiptApplier>();
    }

    private static void AddSendPipeline(this IServiceCollection services)
    {
        services.AddOptions<MessagingOptions>()
            .BindConfiguration(MessagingOptions.Section)
            .ValidateDataAnnotations()
            .ValidateOnStart();
        services.AddSingleton(provider => provider.GetRequiredService<IOptions<MessagingOptions>>().Value);
        services.AddSingleton<SendMessageHandler>();

        // The core uses its own extension points: a new type or hook is one more line of this kind.
        services.AddSingleton<MessageTypes>();
        services.AddSingleton<IMessageTypeHandler, TextMessageHandler>();
        services.AddSingleton<IMessageTypeHandler, GroupCreatedMessageHandler>();
        foreach (var handler in MemberMessageHandler.All)
        {
            services.AddSingleton<IMessageTypeHandler>(handler);
        }

        foreach (var handler in RoleMessageHandler.All)
        {
            services.AddSingleton<IMessageTypeHandler>(handler);
        }

        foreach (var handler in AttachmentMessageHandler.All)
        {
            services.AddSingleton<IMessageTypeHandler>(handler);
        }

        services.AddSingleton<IBeforePersistHook, AttachmentHook>();
        services.AddSingleton<BeforePersistPipeline>();
        services.AddSingleton<IBeforePersistHook, ContentHook>();
        services.AddSingleton<IBeforePersistHook, FallbackHook>();
        services.AddSingleton<IAfterPersistHook, RealtimeFanoutHook>();
        services.AddSingleton<IAfterPersistHook, MembershipChangedHook>();
        services.AddSingleton<AfterPersistDispatcher>();
        services.AddSingleton<SystemMessages>();
        services.AddHostedService(provider => provider.GetRequiredService<AfterPersistDispatcher>());
    }

    public static IEndpointRouteBuilder MapMessagingEndpoints(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        endpoints.MapConversations();
        endpoints.MapMembers();
        endpoints.MapMessages();
        endpoints.MapInbox();
        return endpoints;
    }
}
