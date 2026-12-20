using System.Collections.Concurrent;

namespace OrderApi.Services;

/// <summary>
/// Faults that can be switched on while the app runs (POST /faults/{name}), to show the detection
/// system reacting to a real incident. A fault hits a share of the requests (rate) and switches itself
/// off after some minutes, so a forgotten fault cannot keep breaking the shop.
/// </summary>
public sealed class FaultSwitch(TimeProvider clock, ILogger<FaultSwitch> log)
{
    public const string BankDown = "bank-down";
    public const string BankError = "bank-error";
    public const string SkipPayment = "skip-payment";
    public const int MaxMinutes = 60;

    public static readonly IReadOnlyDictionary<string, string> Known = new Dictionary<string, string>
    {
        [BankDown] = "The bank does not answer: every payment attempt times out and the order is rejected (503).",
        [BankError] = "The bank's answer cannot be read: the request crashes (500) and the order stays Pending "
                      + "with its stock reserved.",
        [SkipPayment] = "A silent bug: the order is completed WITHOUT being charged. Its log lines all look normal.",
    };

    private readonly ConcurrentDictionary<string, (double Rate, DateTimeOffset Until)> _on = new();

    public void SwitchOn(string name, double rate, int minutes)
    {
        _on[name] = (rate, clock.GetUtcNow().AddMinutes(minutes));
        log.LogWarning("Switched on fault {Fault} for {Minutes} min: {Percent}% of the requests", name, minutes, Math.Round(rate * 100));
    }

    public void SwitchOffAll()
    {
        _on.Clear();
        log.LogInformation("Switched off all faults");
    }

    /// <summary>Does the fault hit this request? False once its time is up.</summary>
    public bool Hits(string name)
    {
        if (!_on.TryGetValue(name, out var fault))
            return false;
        if (clock.GetUtcNow() >= fault.Until)
        {
            _on.TryRemove(KeyValuePair.Create(name, fault));  // only this switch-on, not a newer one
            return false;
        }
        return fault.Rate >= 1 || Random.Shared.NextDouble() < fault.Rate;
    }

    public IEnumerable<object> State()
    {
        var now = clock.GetUtcNow();
        return Known.Select(k =>
        {
            var on = _on.TryGetValue(k.Key, out var f) && now < f.Until;
            return new
            {
                name = k.Key, description = k.Value, on,
                rate = on ? f.Rate : (double?)null,
                minutesLeft = on ? Math.Round((f.Until - now).TotalMinutes, 1) : (double?)null,
            };
        });
    }
}
