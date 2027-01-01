using System.Globalization;
using ChatCore.Analytics;
using ChatCore.Identity;
using ChatCore.Media;
using ChatCore.Messaging;
using ChatCore.Notification;
using ChatCore.Platform;
using ChatCore.Platform.Configuration;
using ChatCore.Platform.Outbox;
using ChatCore.Presence;
using ChatCore.Realtime;
using ChatCore.TrustSafety;

StartupErrors.ExitCleanlyOnInvalidConfiguration();

var builder = WebApplication.CreateBuilder(args);
var role = builder.Configuration.GetAppRole();

builder.AddPlatform(role);
builder.Services
    .AddIdentityModule(builder.Configuration)
    .AddMessagingModule(builder.Configuration)
    .AddRealtimeModule(builder.Configuration)
    .AddPresenceModule(builder.Configuration)
    .AddMediaModule(builder.Configuration)
    .AddNotificationModule(builder.Configuration)
    .AddTrustSafetyModule(builder.Configuration)
    .AddAnalyticsModule(builder.Configuration);

var app = builder.Build();
app.UsePlatform();

if (args is ["replay-outbox", var from, var until])
{
    // RB-06: `replay-outbox 2026-12-25T10:00:00Z 2026-12-25T10:20:00Z` with the settings of the worker role.
    try
    {
        var replayed = await app.Services.GetRequiredService<OutboxReplay>().RunAsync(
            DateTimeOffset.Parse(from, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal),
            DateTimeOffset.Parse(until, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal),
            CancellationToken.None);
        Console.WriteLine($"{replayed} events will be published again.");
    }
    catch (OutboxReplayRefusedException refused)
    {
        await Console.Error.WriteLineAsync(refused.Message);
        Environment.ExitCode = 1;
    }

    return;
}

switch (role)
{
    case AppRole.Api:
        app.UseAuthentication();
        app.UseAuthorization();
        // Every endpoint of a module needs a signed-in caller, unless it says AllowAnonymous itself.
        var api = app.MapGroup("").RequireAuthorization();
        api.MapIdentityEndpoints();
        api.MapMessagingEndpoints();
        api.MapPresenceEndpoints();
        api.MapMediaEndpoints();
        api.MapNotificationEndpoints();
        api.MapTrustSafetyEndpoints();
        break;
    case AppRole.Gateway:
        app.UseWebSockets();
        app.MapRealtimeEndpoints();
        break;
    case AppRole.Worker:
        break; // Only health endpoints; background services come with the outbox relay (STORY-0302).
}

await app.RunAsync();
