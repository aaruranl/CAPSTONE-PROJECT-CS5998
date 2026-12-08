using System.Net;
using Microsoft.EntityFrameworkCore;
using OrderApi.Data;
using OrderApi.Services;

namespace OrderApi.Tests;

/// <summary>The business rules: stock, payment, cancelling.</summary>
[Collection(PostgresTests.Name)]
public class OrderTests(TempPostgres postgres) : IAsyncLifetime
{
    private readonly TestApp _app = new(postgres);
    private HttpClient _client = null!;

    public Task InitializeAsync() { _client = _app.Client(); return Task.CompletedTask; }
    public async Task DisposeAsync() => await _app.DisposeAsync();

    private Task<OrderStatus> Status(int order) => _app.Db(async db => (await db.Orders.FindAsync(order))!.Status);

    [Fact]
    public async Task A_normal_order_logs_every_step_in_order()
    {
        var response = await _client.Order(17, (4, 2), (2, 1));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal(["INFO Started", "INFO Creating", "INFO Found", "INFO Reserved", "INFO Reserved", "INFO Created",
            "INFO Charging", "INFO Approved", "INFO Scheduled", "INFO Queued", "INFO Completed", "INFO Finished"],
            _app.Steps(response));
        Assert.Equal(198, await _app.Stock(4));
        Assert.Equal(199, await _app.Stock(2));
    }

    [Fact]
    public async Task If_one_product_is_missing_the_other_reservations_are_undone()
    {
        var response = await _client.Order(1, (1, 5), (99, 1));

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(200, await _app.Stock(1));
        Assert.Equal(0, await _app.Db(db => db.Orders.CountAsync()));
    }

    [Fact]
    public async Task A_declined_payment_gives_the_stock_back()
    {
        _app.Bank.Answers.Enqueue(PaymentAnswer.Declined);
        var response = await _client.Order(1, (1, 5));

        Assert.Equal(HttpStatusCode.PaymentRequired, response.StatusCode);
        Assert.Equal(200, await _app.Stock(1));
        Assert.Equal(0, await _app.Db(db => db.Payments.CountAsync()));
        Assert.Equal(OrderStatus.Rejected, await _app.Db(async db => (await db.Orders.SingleAsync()).Status));
        Assert.Equal(["INFO Started", "INFO Creating", "INFO Found", "INFO Reserved", "INFO Created", "INFO Charging",
            "WARN Declined", "INFO Released", "WARN Rejected", "WARN Refused"], _app.Steps(response));
    }

    [Fact]
    public async Task A_bank_timeout_is_tried_again()
    {
        _app.Bank.Answers.Enqueue(PaymentAnswer.TimedOut);
        var response = await _client.Order(1, (1, 1));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal(1, await _app.Db(db => db.Payments.CountAsync()));
        Assert.Equal(["INFO Charging", "WARN Timed", "INFO Charging", "INFO Approved"], _app.Steps(response)[5..9]);
    }

    [Fact]
    public async Task A_bank_that_never_answers_gives_503_and_the_stock_back()
    {
        for (var i = 0; i < 3; i++)
            _app.Bank.Answers.Enqueue(PaymentAnswer.TimedOut);
        var response = await _client.Order(1, (1, 5));

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal(200, await _app.Stock(1));
        Assert.Contains("ERROR Abandoned", _app.Steps(response));
    }

    [Fact]
    public async Task Many_orders_at_once_never_sell_more_than_there_is()
    {
        // 200 in stock, 30 orders of 20 = 600 wanted. The two products come in opposite orders.
        var responses = await Task.WhenAll(Enumerable.Range(0, 30).Select(n =>
            n % 2 == 0 ? _client.Order(1, (1, 20), (2, 1)) : _client.Order(1, (2, 1), (1, 20))));

        Assert.Equal(10, responses.Count(r => r.StatusCode == HttpStatusCode.Created));
        Assert.Equal(20, responses.Count(r => r.StatusCode == HttpStatusCode.Conflict));
        Assert.Equal(0, await _app.Stock(1));
        Assert.Equal(190, await _app.Stock(2));
    }

    [Fact]
    public async Task Cancelling_undoes_everything()
    {
        var order = await (await _client.Order(1, (3, 4))).Id();
        var response = await _client.Cancel(order);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(OrderStatus.Cancelled, await Status(order));
        Assert.Equal(200, await _app.Stock(3));
        Assert.True(await _app.Db(async db => (await db.Payments.SingleAsync()).Refunded));
        Assert.True(await _app.Db(async db => (await db.Shipments.SingleAsync()).Stopped));
        Assert.Equal(["INFO Started", "INFO Cancelling", "INFO Refunded", "INFO Released", "INFO Stopped", "INFO Queued",
            "INFO Cancelled", "INFO Finished"], _app.Steps(response));
    }

    [Fact]
    public async Task Cancelling_the_same_order_ten_times_at_once_refunds_it_once()
    {
        var order = await (await _client.Order(1, (3, 4))).Id();
        var responses = await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => _client.Cancel(order)));

        Assert.Single(responses, r => r.StatusCode == HttpStatusCode.OK);
        Assert.Equal(9, responses.Count(r => r.StatusCode == HttpStatusCode.Conflict));
        Assert.Equal(200, await _app.Stock(3));
        Assert.Single(_app.LogLines(), line => line.Contains("Refunded payment"));
    }

    [Fact]
    public async Task A_rejected_order_cannot_be_cancelled()
    {
        _app.Bank.Answers.Enqueue(PaymentAnswer.Declined);
        await _client.Order(1, (1, 1));
        var order = await _app.Db(async db => (await db.Orders.SingleAsync()).Id);

        Assert.Equal(HttpStatusCode.Conflict, (await _client.Cancel(order)).StatusCode);
        Assert.Equal(200, await _app.Stock(1));
    }

    [Fact]
    public async Task Restocking_adds_to_the_stock()
    {
        await _client.PostAsync("/products/7/restock", Json("""{"quantity":25}"""));
        Assert.Equal(225, await _app.Stock(7));
    }

    [Theory]
    [InlineData("""{"customerId":1}""")]                                                                       // no items
    [InlineData("""{"customerId":1,"items":[]}""")]
    [InlineData("""{"customerId":1,"items":[null]}""")]
    [InlineData("""{"customerId":1,"items":[{"productId":1,"quantity":0}]}""")]
    [InlineData("""{"customerId":1,"items":[{"productId":1,"quantity":-5}]}""")]                                // would ADD stock
    [InlineData("""{"customerId":1,"items":[{"productId":1,"quantity":1},{"productId":1,"quantity":1}]}""")]
    [InlineData("""{"customerId":"x","items":[]}""")]
    [InlineData("""{"customerId":99999999999,"items":[]}""")]
    [InlineData("{broken")]
    [InlineData("null")]
    public async Task A_wrong_order_is_refused_and_changes_nothing(string body)
    {
        var response = await _client.PostAsync("/orders", Json(body));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("WARN Refused", _app.Steps(response)[^1]);
        Assert.Equal(200, await _app.Stock(1));
    }

    private static StringContent Json(string body) => new(body, System.Text.Encoding.UTF8, "application/json");
}
