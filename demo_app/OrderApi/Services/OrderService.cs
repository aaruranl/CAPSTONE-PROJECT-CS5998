using Microsoft.EntityFrameworkCore;
using OrderApi.Data;

namespace OrderApi.Services;

public record NewOrderItem(int ProductId, int Quantity);
public record NewOrder(int CustomerId, List<NewOrderItem?>? Items);

/// <summary>The main workflow: check -> reserve stock -> create -> pay -> ship -> confirm.</summary>
public class OrderService(
    AppDb db, StockService stock, PaymentService payments, ShippingService shipping,
    NotificationService notifications, FaultSwitch faults, ILogger<OrderService> log)
{
    // Message style: every message starts with its own verb. The log parser (Drain) separates
    // messages by their first word, so "Created order" and "Cancelled order" stay two events.

    public async Task<Outcome> CreateAsync(NewOrder request)
    {
        if (FindMistake(request) is { } mistake)
        {
            log.LogWarning("Invalid order: {Reason}", mistake);
            return Outcome.Error(StatusCodes.Status400BadRequest, mistake);
        }
        var items = request.Items!.Select(i => i!).ToList();
        log.LogInformation("Creating order for customer {CustomerId} with {Count} items", request.CustomerId, items.Count);

        var customer = await FindCustomerAsync(request.CustomerId);
        if (customer is null)
            return Outcome.Error(StatusCodes.Status404NotFound, "No such customer");

        var order = new Order { CustomerId = customer.Id };
        await using (var transaction = await db.Database.BeginTransactionAsync())
        {
            // Always in product order, so two orders never wait for each other's rows (a deadlock)
            foreach (var item in items.OrderBy(i => i.ProductId))
            {
                var product = await stock.ReserveAsync(item.ProductId, item.Quantity);
                if (product is null)  // leaving without Commit undoes the reservations made so far
                    return Outcome.Error(StatusCodes.Status409Conflict, $"Product {item.ProductId} is not available");

                order.Items.Add(new OrderItem { ProductId = product.Id, Quantity = item.Quantity, UnitPrice = product.Price });
                order.Total += product.Price * item.Quantity;
            }
            db.Orders.Add(order);
            await db.SaveChangesAsync();
            await transaction.CommitAsync();
        }
        log.LogInformation("Created order {OrderId}: total {Total:F2}", order.Id, order.Total);

        // Outside the transaction: the bank is slow, and open transactions block other orders.
        // Fault "skip-payment" (FaultSwitch): a silent bug that skips this step.
        var answer = faults.Hits(FaultSwitch.SkipPayment) ? PaymentAnswer.Approved : await payments.ChargeAsync(order, customer);
        if (answer != PaymentAnswer.Approved)
            return await RejectAsync(order, answer);

        await shipping.ScheduleAsync(order.Id);
        notifications.QueueConfirmation(customer.Id, order.Id);
        order.Status = OrderStatus.Completed;
        await db.SaveChangesAsync();
        log.LogInformation("Completed order {OrderId}", order.Id);
        return Outcome.Created(View(order));
    }

    public async Task<Outcome> CancelAsync(int id)
    {
        log.LogInformation("Cancelling order {OrderId}", id);
        await using var transaction = await db.Database.BeginTransactionAsync();

        // Check and change the status in ONE statement, so an order can never be refunded twice
        var changed = await db.Orders.Where(o => o.Id == id && o.Status == OrderStatus.Completed)
            .ExecuteUpdateAsync(set => set.SetProperty(o => o.Status, OrderStatus.Cancelled));

        var order = await db.Orders.AsNoTracking().Include(o => o.Items).FirstOrDefaultAsync(o => o.Id == id);
        if (order is null)
            return MissingOrder(id);
        if (changed == 0)
        {
            log.LogWarning("Cannot cancel order {OrderId}: status {Status}", id, order.Status.ToString());
            return Outcome.Error(StatusCodes.Status409Conflict, $"The order is {order.Status}");
        }

        await payments.RefundAsync(id);
        await stock.ReleaseAsync(order.Items);
        await shipping.StopAsync(id);
        await transaction.CommitAsync();
        notifications.QueueCancellation(order.CustomerId, id);
        log.LogInformation("Cancelled order {OrderId}", id);
        return Outcome.Ok(View(order));
    }

    public async Task<Outcome> GetAsync(int id)
    {
        log.LogInformation("Loading order {OrderId}", id);
        var order = await db.Orders.AsNoTracking().Include(o => o.Items).FirstOrDefaultAsync(o => o.Id == id);
        if (order is null)
            return MissingOrder(id);

        log.LogInformation("Loaded order {OrderId}: status {Status}", id, order.Status.ToString());
        return Outcome.Ok(View(order));
    }

    public async Task<Outcome> ListAsync(int customerId)
    {
        log.LogInformation("Listing orders of customer {CustomerId}", customerId);
        if (await FindCustomerAsync(customerId) is null)
            return Outcome.Error(StatusCodes.Status404NotFound, "No such customer");

        var orders = await db.Orders.AsNoTracking().Include(o => o.Items)
            .Where(o => o.CustomerId == customerId).OrderByDescending(o => o.Id).Take(20).ToListAsync();
        log.LogInformation("Listed {Count} orders of customer {CustomerId}", orders.Count, customerId);
        return Outcome.Ok(orders.Select(View));
    }

    private async Task<Outcome> RejectAsync(Order order, PaymentAnswer answer)
    {
        await using var transaction = await db.Database.BeginTransactionAsync();
        await stock.ReleaseAsync(order.Items);
        order.Status = OrderStatus.Rejected;
        await db.SaveChangesAsync();
        await transaction.CommitAsync();
        log.LogWarning("Rejected order {OrderId}", order.Id);

        return answer == PaymentAnswer.Declined
            ? Outcome.Error(StatusCodes.Status402PaymentRequired, "The payment was declined")
            : Outcome.Error(StatusCodes.Status503ServiceUnavailable, "The bank is not answering, try again later");
    }

    private async Task<Customer?> FindCustomerAsync(int id)
    {
        var customer = await db.Customers.AsNoTracking().FirstOrDefaultAsync(c => c.Id == id);
        if (customer is null)
            log.LogWarning("Unknown customer {CustomerId}", id);
        else
            log.LogInformation("Found customer {CustomerId}", id);
        return customer;
    }

    private Outcome MissingOrder(int id)
    {
        log.LogWarning("Missing order {OrderId}", id);
        return Outcome.Error(StatusCodes.Status404NotFound, "No such order");
    }

    private static string? FindMistake(NewOrder request)
    {
        if (request.Items is null || request.Items.Count is 0 or > 10)
            return "an order needs 1 to 10 items";
        if (request.Items.Any(i => i is null || i.Quantity is < 1 or > 20))
            return "every quantity must be 1 to 20";
        if (request.Items.Select(i => i!.ProductId).Distinct().Count() != request.Items.Count)
            return "a product is listed twice";
        return null;
    }

    private static object View(Order o) => new
    {
        o.Id, o.CustomerId, Status = o.Status.ToString(), o.Total, o.CreatedAt,
        Items = o.Items.Select(i => new { i.ProductId, i.Quantity, i.UnitPrice }),
    };
}
