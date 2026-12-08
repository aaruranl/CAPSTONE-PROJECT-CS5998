namespace OrderApi.Services;

/// <summary>Stands in for an e-mail service: it only logs, nothing is sent.</summary>
public class NotificationService(ILogger<NotificationService> log)
{
    public void QueueConfirmation(int customerId, int orderId) =>
        log.LogInformation("Queued confirmation for customer {CustomerId}: order {OrderId}", customerId, orderId);

    public void QueueCancellation(int customerId, int orderId) =>
        log.LogInformation("Queued cancellation notice for customer {CustomerId}: order {OrderId}", customerId, orderId);
}
