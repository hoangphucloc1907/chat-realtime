using ChatCore.Identity;
using ChatCore.Media;
using ChatCore.Messaging;
using ChatCore.Notification;
using ChatCore.Platform;
using ChatCore.Platform.Configuration;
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
    .AddTrustSafetyModule(builder.Configuration);

var app = builder.Build();
app.UsePlatform();

switch (role)
{
    case AppRole.Api:
        app.MapIdentityEndpoints();
        app.MapMessagingEndpoints();
        app.MapPresenceEndpoints();
        app.MapMediaEndpoints();
        app.MapNotificationEndpoints();
        app.MapTrustSafetyEndpoints();
        break;
    case AppRole.Gateway:
        app.MapRealtimeEndpoints();
        break;
    case AppRole.Worker:
        break; // Only health endpoints; background services come with the outbox relay (STORY-0302).
}

await app.RunAsync();
