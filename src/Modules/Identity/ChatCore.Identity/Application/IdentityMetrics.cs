using System.Diagnostics.Metrics;

namespace ChatCore.Identity.Application;

/// <summary>Metrics of observability §4 for accounts.</summary>
internal sealed class IdentityMetrics
{
    private readonly Counter<long> _registrations;
    private readonly Counter<long> _verifications;
    private readonly Counter<long> _emails;
    private readonly Counter<long> _signIns;
    private readonly Counter<long> _refreshReuses;
    private readonly Counter<long> _passwords;
    private readonly Counter<long> _profileUpdates;
    private readonly Counter<long> _usernameChanges;
    private readonly Counter<long> _realtimeTickets;
    private readonly Counter<long> _unknownFields;

    public IdentityMetrics(IMeterFactory meters)
    {
        var meter = meters.Create("ChatCore.Identity");
        _registrations = meter.CreateCounter<long>("chat_auth_register_total");
        _verifications = meter.CreateCounter<long>("chat_auth_verify_email_total");
        _emails = meter.CreateCounter<long>("chat_emails_sent_total");
        _signIns = meter.CreateCounter<long>("chat_auth_login_total");
        _refreshReuses = meter.CreateCounter<long>("chat_auth_refresh_reuse_total");
        _passwords = meter.CreateCounter<long>("chat_auth_password_total");
        _profileUpdates = meter.CreateCounter<long>("chat_account_profile_total");
        _usernameChanges = meter.CreateCounter<long>("chat_account_username_total");
        _realtimeTickets = meter.CreateCounter<long>("chat_realtime_tickets_total");
        _unknownFields = meter.CreateCounter<long>("chat_api_unknown_fields_total");
    }

    public void CountRegistration(string result) =>
        _registrations.Add(1, new KeyValuePair<string, object?>("result", result));

    public void CountVerification(string result) =>
        _verifications.Add(1, new KeyValuePair<string, object?>("result", result));

    public void CountEmail(string kind) => _emails.Add(1, new KeyValuePair<string, object?>("kind", kind));

    public void CountSignIn(string result) => _signIns.Add(1, new KeyValuePair<string, object?>("result", result));

    public void CountRefreshReuse() => _refreshReuses.Add(1);

    /// <param name="action">forgot, reset or change.</param>
    /// <param name="result">How it ended.</param>
    public void CountPassword(string action, string result) => _passwords.Add(
        1, new KeyValuePair<string, object?>("action", action), new KeyValuePair<string, object?>("result", result));

    public void CountProfileUpdate(string result) =>
        _profileUpdates.Add(1, new KeyValuePair<string, object?>("result", result));

    public void CountUsernameChange(string result) =>
        _usernameChanges.Add(1, new KeyValuePair<string, object?>("result", result));

    public void CountRealtimeTicket(string result) =>
        _realtimeTickets.Add(1, new KeyValuePair<string, object?>("result", result));

    public void CountUnknownFields(string route, int count)
    {
        if (count > 0)
        {
            _unknownFields.Add(count, new KeyValuePair<string, object?>("route", route));
        }
    }
}
