using System.Text.Json;
using Alpheon.Domain;

namespace Alpheon.Infrastructure.Payments;

internal sealed record IyzicoSubscriptionWebhook(
    string EventType,
    string SubscriptionReferenceCode,
    string OrderReferenceCode,
    string CustomerReferenceCode,
    string IyzicoReferenceCode,
    DateTimeOffset EventTime)
{
    internal const string SuccessEvent = "subscription.order.success";
    internal const string FailureEvent = "subscription.order.failure";

    internal bool Succeeded => EventType == SuccessEvent;

    internal static bool TryParse(string payload, out IyzicoSubscriptionWebhook? webhook)
    {
        webhook = null;
        if (string.IsNullOrWhiteSpace(payload)) return false;

        try
        {
            using var document = JsonDocument.Parse(payload);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !TryRequiredString(root, "iyziEventType", out var eventType) ||
                eventType is not (SuccessEvent or FailureEvent) ||
                !TryRequiredString(root, "subscriptionReferenceCode", out var subscriptionReference) ||
                !TryRequiredString(root, "orderReferenceCode", out var orderReference) ||
                !TryRequiredString(root, "customerReferenceCode", out var customerReference) ||
                !TryRequiredString(root, "iyziReferenceCode", out var iyzicoReference) ||
                !root.TryGetProperty("iyziEventTime", out var eventTimeElement) ||
                eventTimeElement.ValueKind != JsonValueKind.Number ||
                !eventTimeElement.TryGetInt64(out var eventTimeMilliseconds))
                return false;

            DateTimeOffset eventTime;
            try
            {
                eventTime = DateTimeOffset.FromUnixTimeMilliseconds(eventTimeMilliseconds);
            }
            catch (ArgumentOutOfRangeException)
            {
                return false;
            }

            webhook = new(eventType, subscriptionReference, orderReference, customerReference,
                iyzicoReference, eventTime);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static bool TryRequiredString(JsonElement root, string name, out string value)
    {
        value = string.Empty;
        if (!root.TryGetProperty(name, out var element) || element.ValueKind != JsonValueKind.String)
            return false;
        value = element.GetString() ?? string.Empty;
        return value.Length is > 0 and <= 256 && !string.IsNullOrWhiteSpace(value);
    }
}

internal static class IyzicoSubscriptionWebhookOrder
{
    internal static bool CanApplyTo(SubscriptionState state) =>
        state is not (SubscriptionState.Cancelled or SubscriptionState.Expired);

    internal static SubscriptionState NextState(SubscriptionState current, bool succeeded) =>
        current == SubscriptionState.CancelAtPeriodEnd
            ? current
            : succeeded ? SubscriptionState.Active : SubscriptionState.PastDue;

    internal static bool ShouldApply(
        DateTimeOffset subscriptionCreatedAt,
        DateTimeOffset eventTime,
        string eventKey,
        DateTimeOffset? lastEventTime,
        string? lastEventKey)
    {
        if (eventTime < subscriptionCreatedAt.AddHours(-1)) return false;
        if (lastEventTime is null) return true;
        if (eventTime != lastEventTime) return eventTime > lastEventTime;
        return string.CompareOrdinal(eventKey, lastEventKey) > 0;
    }
}
