using Microsoft.EntityFrameworkCore;
using OrderApi.Data;

namespace OrderApi.Services;

public class PaymentService(
    AppDb db, IPaymentGateway gateway, FaultSwitch faults, IConfiguration config, ILogger<PaymentService> log)
{
    private readonly int _maxAttempts = config.GetValue("Payment:MaxAttempts", 3);

    /// <summary>Charges the order. A bank that does not answer is tried again, a few times.</summary>
    public async Task<PaymentAnswer> ChargeAsync(Order order, Customer customer)
    {
        for (var attempt = 1; attempt <= _maxAttempts; attempt++)
        {
            log.LogInformation("Charging order {OrderId}: amount {Amount:F2}, attempt {Attempt}",
                order.Id, order.Total, attempt);

            switch (await AskBankAsync(order.Total, customer.CardLimit))
            {
                case PaymentAnswer.Approved:
                    var payment = new Payment { OrderId = order.Id, Amount = order.Total };
                    db.Payments.Add(payment);
                    await db.SaveChangesAsync();
                    log.LogInformation("Approved payment {PaymentId} for order {OrderId}", payment.Id, order.Id);
                    return PaymentAnswer.Approved;

                case PaymentAnswer.Declined:
                    log.LogWarning("Declined payment for order {OrderId}", order.Id);
                    return PaymentAnswer.Declined;

                default:
                    log.LogWarning("Timed out on payment for order {OrderId}: attempt {Attempt}", order.Id, attempt);
                    break;
            }
        }

        log.LogError("Abandoned payment for order {OrderId} after {Attempts} attempts", order.Id, _maxAttempts);
        return PaymentAnswer.TimedOut;
    }

    /// <summary>One attempt at the bank, unless a fault is switched on (FaultSwitch).</summary>
    private async Task<PaymentAnswer> AskBankAsync(decimal amount, decimal cardLimit)
    {
        if (faults.Hits(FaultSwitch.BankDown))
        {
            await Task.Delay(300);  // waits like the simulated bank when it does not answer
            return PaymentAnswer.TimedOut;
        }
        if (faults.Hits(FaultSwitch.BankError))
            throw new HttpRequestException("The bank closed the connection");
        return await gateway.ChargeAsync(amount, cardLimit);
    }

    public async Task RefundAsync(int orderId)
    {
        var payment = await db.Payments.SingleAsync(p => p.OrderId == orderId);
        payment.Refunded = true;
        await db.SaveChangesAsync();
        log.LogInformation("Refunded payment {PaymentId} of order {OrderId}", payment.Id, orderId);
    }
}
