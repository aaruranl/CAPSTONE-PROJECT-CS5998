using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using OrderApi.Data;

namespace OrderApi.Tests;

/// <summary>The fault switch: what each fault does to an order and to its log lines.</summary>
[Collection(PostgresTests.Name)]
public class FaultTests(TempPostgres postgres) : IAsyncLifetime
{
    private readonly TestApp _app = new(postgres);
    private HttpClient _client = null!;

    public Task InitializeAsync() { _client = _app.Client(); return Task.CompletedTask; }
    public async Task DisposeAsync() => await _app.DisposeAsync();

    private async Task SwitchOn(string fault, string query = "") =>
        (await _client.PostAsync($"/faults/{fault}{query}", null)).EnsureSuccessStatusCode();

    private Task<Order> LatestOrder() => _app.Db(db => db.Orders.OrderByDescending(o => o.Id).FirstAsync());

    private async Task<Dictionary<string, bool>> WhichAreOn() =>
        (await _client.GetFromJsonAsync<JsonElement[]>("/faults"))!
        .ToDictionary(f => f.GetProperty("name").GetString()!, f => f.GetProperty("on").GetBoolean());

    [Fact]
    public async Task Bank_down_rejects_the_order_after_three_timeouts_and_writes_errors()
    {
        await SwitchOn("bank-down");
        var response = await _client.Order(17, (4, 2));

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal(["INFO Started", "INFO Creating", "INFO Found", "INFO Reserved", "INFO Created",
            "INFO Charging", "WARN Timed", "INFO Charging", "WARN Timed", "INFO Charging", "WARN Timed",
            "ERROR Abandoned", "INFO Released", "WARN Rejected", "ERROR Failed"], _app.Steps(response));
        Assert.Equal(OrderStatus.Rejected, (await LatestOrder()).Status);
        Assert.Equal(200, await _app.Stock(4));  // given back
    }

    [Fact]
    public async Task Bank_error_crashes_the_request_and_leaves_the_order_pending()
    {
        await SwitchOn("bank-error");
        var response = await _client.Order(17, (4, 2));

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Equal(["INFO Started", "INFO Creating", "INFO Found", "INFO Reserved", "INFO Created",
            "INFO Charging", "ERROR Crashed", "ERROR Failed"], _app.Steps(response));
        Assert.Contains(_app.LogLines(), l => l.Contains("Crashed while handling the request [HttpRequestException]"));
        Assert.DoesNotContain(_app.LogLines(), l => l.Contains("closed the connection"));  // types only, never messages
        Assert.Equal(OrderStatus.Pending, (await LatestOrder()).Status);  // the damage a crash leaves behind
        Assert.Equal(198, await _app.Stock(4));
    }

    [Fact]
    public async Task Skip_payment_completes_the_order_without_charging_and_every_line_looks_normal()
    {
        await SwitchOn("skip-payment");
        var response = await _client.Order(17, (4, 2));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal(["INFO Started", "INFO Creating", "INFO Found", "INFO Reserved", "INFO Created",
            "INFO Scheduled", "INFO Queued", "INFO Completed", "INFO Finished"], _app.Steps(response));
        var order = await LatestOrder();
        Assert.Equal(OrderStatus.Completed, order.Status);
        Assert.False(await _app.Db(db => db.Payments.AnyAsync(p => p.OrderId == order.Id)));  // never paid
    }

    [Fact]
    public async Task A_fault_switches_itself_off_when_its_time_is_up()
    {
        await SwitchOn("bank-down", "?minutes=2");
        Assert.True((await WhichAreOn())["bank-down"]);

        _app.Clock.Now += TimeSpan.FromMinutes(2);
        Assert.False((await WhichAreOn())["bank-down"]);
        Assert.Equal(HttpStatusCode.Created, (await _client.Order(17, (4, 2))).StatusCode);
    }

    [Fact]
    public async Task All_faults_can_be_switched_off_at_once_and_switching_is_logged()
    {
        await SwitchOn("bank-down");
        await SwitchOn("skip-payment", "?rate=0.5&minutes=10");
        Assert.Equal(new Dictionary<string, bool> { ["bank-down"] = true, ["bank-error"] = false, ["skip-payment"] = true },
            await WhichAreOn());

        var off = await _client.PostAsync("/faults/off", null);
        Assert.Equal(["INFO Started", "INFO Switched", "INFO Finished"], _app.Steps(off));
        Assert.All((await WhichAreOn()).Values, Assert.False);
        Assert.Contains(_app.LogLines(), l => l.Contains("WARN") && l.Contains("Switched on fault skip-payment for 10 min: 50% of the requests"));
        Assert.Equal(HttpStatusCode.Created, (await _client.Order(17, (4, 2))).StatusCode);
    }

    [Theory]
    [InlineData("/faults/no-such-fault", HttpStatusCode.NotFound)]
    [InlineData("/faults/bank-down?rate=0", HttpStatusCode.BadRequest)]
    [InlineData("/faults/bank-down?rate=1.5", HttpStatusCode.BadRequest)]
    [InlineData("/faults/bank-down?minutes=0", HttpStatusCode.BadRequest)]
    [InlineData("/faults/bank-down?minutes=61", HttpStatusCode.BadRequest)]
    public async Task Wrong_switch_requests_are_refused(string path, HttpStatusCode expected)
    {
        Assert.Equal(expected, (await _client.PostAsync(path, null)).StatusCode);
        Assert.All((await WhichAreOn()).Values, Assert.False);
    }

    [Fact]
    public async Task The_switch_needs_the_api_key()
    {
        var stranger = _app.CreateClient();  // no X-Api-Key
        Assert.Equal(HttpStatusCode.Unauthorized, (await stranger.PostAsync("/faults/bank-down", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await stranger.GetAsync("/faults")).StatusCode);
        Assert.All((await WhichAreOn()).Values, Assert.False);
    }
}
