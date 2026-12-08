namespace OrderApi.Services;

public enum PaymentAnswer { Approved, Declined, TimedOut }

/// <summary>The bank. An interface, so the tests can use a bank that answers what they need.</summary>
public interface IPaymentGateway
{
    Task<PaymentAnswer> ChargeAsync(decimal amount, decimal cardLimit);
}

/// <summary>
/// A simulated bank (no real money). It is slow, declines amounts above the card limit, and
/// sometimes does not answer. These happen in normal use, so a warning alone is not an anomaly.
/// </summary>
public class SimulatedPaymentGateway(IConfiguration config) : IPaymentGateway
{
    private readonly double _timeoutRate = config.GetValue("Payment:TimeoutRate", 0.02);

    public async Task<PaymentAnswer> ChargeAsync(decimal amount, decimal cardLimit)
    {
        if (Random.Shared.NextDouble() < _timeoutRate)
        {
            await Task.Delay(300);
            return PaymentAnswer.TimedOut;
        }
        await Task.Delay(Random.Shared.Next(15, 60));
        return amount <= cardLimit ? PaymentAnswer.Approved : PaymentAnswer.Declined;
    }
}
