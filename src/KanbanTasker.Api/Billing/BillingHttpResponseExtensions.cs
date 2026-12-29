namespace KanbanTasker.Api.Billing;

public static class BillingHttpResponseExtensions
{
    public static void ForwardBillingRetryAfter(this HttpResponse response, BillingGatewayException exception)
    {
        if (exception.RetryAfter is { } delay)
            response.Headers.RetryAfter = Math.Clamp(Math.Ceiling(delay.TotalSeconds), 1, 60)
                .ToString(System.Globalization.CultureInfo.InvariantCulture);
    }
}
