using System.Diagnostics.Metrics;

namespace ChatCore.Identity.Application;

/// <summary>Metrics of observability §4 for accounts.</summary>
internal sealed class IdentityMetrics
{
    private readonly Counter<long> _registrations;
    private readonly Counter<long> _verifications;
    private readonly Counter<long> _emails;
    private readonly Counter<long> _unknownFields;

    public IdentityMetrics(IMeterFactory meters)
    {
        var meter = meters.Create("ChatCore.Identity");
        _registrations = meter.CreateCounter<long>("chat_auth_register_total");
        _verifications = meter.CreateCounter<long>("chat_auth_verify_email_total");
        _emails = meter.CreateCounter<long>("chat_emails_sent_total");
        _unknownFields = meter.CreateCounter<long>("chat_api_unknown_fields_total");
    }

    public void CountRegistration(string result) =>
        _registrations.Add(1, new KeyValuePair<string, object?>("result", result));

    public void CountVerification(string result) =>
        _verifications.Add(1, new KeyValuePair<string, object?>("result", result));

    public void CountEmail(string kind) => _emails.Add(1, new KeyValuePair<string, object?>("kind", kind));

    public void CountUnknownFields(string route, int count)
    {
        if (count > 0)
        {
            _unknownFields.Add(count, new KeyValuePair<string, object?>("route", route));
        }
    }
}
