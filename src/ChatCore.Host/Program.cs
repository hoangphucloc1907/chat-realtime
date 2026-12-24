using ChatCore.Identity;
using ChatCore.Media;
using ChatCore.Messaging;
using ChatCore.Notification;
using ChatCore.Presence;
using ChatCore.Realtime;
using ChatCore.TrustSafety;

var builder = WebApplication.CreateBuilder(args);

builder.Services
    .AddIdentityModule(builder.Configuration)
    .AddMessagingModule(builder.Configuration)
    .AddRealtimeModule(builder.Configuration)
    .AddPresenceModule(builder.Configuration)
    .AddMediaModule(builder.Configuration)
    .AddNotificationModule(builder.Configuration)
    .AddTrustSafetyModule(builder.Configuration);

var app = builder.Build();

app.MapIdentityEndpoints();
app.MapMessagingEndpoints();
app.MapRealtimeEndpoints();
app.MapPresenceEndpoints();
app.MapMediaEndpoints();
app.MapNotificationEndpoints();
app.MapTrustSafetyEndpoints();

await app.RunAsync();
