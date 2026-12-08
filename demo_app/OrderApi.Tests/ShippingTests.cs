using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using OrderApi.Logging;
using Serilog.Events;
using Serilog.Parsing;

namespace OrderApi.Tests;

/// <summary>A detection API in memory: keeps every batch it accepts, and can be down or give errors.</summary>
public sealed class FakeDetector : HttpMessageHandler
{
    private readonly List<string> _lines = [];
    public ConcurrentQueue<HttpStatusCode> Answers { get; } = new();  // answers to give first; then 200
    public volatile bool Down;                                         // as if the server were switched off
    public volatile bool Hang;                                         // never answers
    public string? Key { get; private set; }
    public string? Dataset { get; private set; }
    public int Batches { get; private set; }

    public string[] Lines { get { lock (_lines) return [.. _lines]; } }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        if (Hang)
            await Task.Delay(Timeout.Infinite, ct);
        if (Down)
            throw new HttpRequestException("connection refused");
        var status = Answers.TryDequeue(out var answer) ? answer : HttpStatusCode.OK;
        if (status == HttpStatusCode.OK)
        {
            using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
            lock (_lines)
            {
                Dataset = body.RootElement.GetProperty("dataset").GetString();
                Key = request.Headers.TryGetValues("X-Api-Key", out var keys) ? keys.Single() : null;
                _lines.AddRange(body.RootElement.GetProperty("lines").EnumerateArray().Select(l => l.GetString()!));
                Batches++;
            }
        }
        return new HttpResponseMessage(status);
    }
}

public static class Wait
{
    /// <summary>Waits until the condition is true (the lines are sent in the background), at most a few seconds.</summary>
    public static async Task Until(Func<bool> condition, int seconds = 10)
    {
        var watch = Stopwatch.StartNew();
        while (!condition())
        {
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(seconds), "timed out");
            await Task.Delay(20);
        }
    }
}

/// <summary>Log shipping: the app's lines must reach the detection API complete, in order, and without slowing the app.</summary>
public class ShippingTests
{
    private static readonly TimeSpan Fast = TimeSpan.FromMilliseconds(20);

    private static LogEvent Line(int n) => new(DateTimeOffset.UtcNow, LogEventLevel.Information, null,
        new MessageTemplateParser().Parse("Wrote line {N}"),
        [new LogEventProperty("N", new ScalarValue(n)),
         new LogEventProperty("SourceContext", new ScalarValue("OrderApi.Services.OrderService")),
         new LogEventProperty(LogLineFormatter.RequestIdProperty, new ScalarValue("0123456789abcdef"))]);

    private static string Text(LogEvent e)
    {
        var output = new StringWriter();
        new LogLineFormatter().Format(e, output);
        return output.ToString().TrimEnd('\r', '\n');
    }

    [Fact]
    public async Task Lines_arrive_in_order_with_the_same_text_as_the_log_file()
    {
        var detector = new FakeDetector();
        using var shipper = new LogShipper(new Uri("http://detector/"), "secret", detector, Fast);
        await shipper.StartAsync(default);
        var events = Enumerable.Range(1, 300).Select(Line).ToArray();

        foreach (var e in events)
            shipper.Emit(e);

        await Wait.Until(() => detector.Lines.Length == 300);
        Assert.Equal(events.Select(Text), detector.Lines);
        Assert.Equal("demo", detector.Dataset);
        Assert.Equal("secret", detector.Key);
        Assert.True(detector.Batches < 300, "lines are sent in batches, not one request per line");
        await shipper.StopAsync(default);
    }

    [Fact]
    public async Task When_the_detection_api_is_down_the_lines_wait_and_arrive_later()
    {
        var detector = new FakeDetector { Down = true };
        using var shipper = new LogShipper(new Uri("http://detector/"), null, detector, Fast);
        await shipper.StartAsync(default);

        for (var n = 1; n <= 10; n++)
            shipper.Emit(Line(n));
        await Task.Delay(300);  // several failed attempts
        Assert.Empty(detector.Lines);

        detector.Down = false;
        for (var n = 11; n <= 15; n++)
            shipper.Emit(Line(n));

        await Wait.Until(() => detector.Lines.Length == 15);
        Assert.Equal(Enumerable.Range(1, 15).Select(n => $"Wrote line {n}"), detector.Lines.Select(l => l.Split(' ', 5)[4]));
        Assert.Equal(0, shipper.Dropped);
        Assert.Null(detector.Key);
        await shipper.StopAsync(default);
    }

    [Fact]
    public async Task Server_errors_are_tried_again_but_a_refused_batch_is_dropped_and_counted()
    {
        var detector = new FakeDetector();
        detector.Answers.Enqueue(HttpStatusCode.ServiceUnavailable);  // e.g. still starting: try again
        using var shipper = new LogShipper(new Uri("http://detector/"), null, detector, Fast);
        await shipper.StartAsync(default);

        shipper.Emit(Line(1));
        await Wait.Until(() => detector.Lines.Length == 1);

        detector.Answers.Enqueue(HttpStatusCode.UnprocessableEntity);  // the API cannot read it: sending it again cannot help
        shipper.Emit(Line(2));
        await Wait.Until(() => shipper.Dropped == 1);
        shipper.Emit(Line(3));

        await Wait.Until(() => detector.Lines.Length == 2);
        Assert.EndsWith("Wrote line 3", detector.Lines[1]);
        await shipper.StopAsync(default);
    }

    [Fact]
    public async Task A_full_queue_drops_the_oldest_lines_and_counts_them()
    {
        var detector = new FakeDetector();
        using var shipper = new LogShipper(new Uri("http://detector/"), null, detector, Fast, capacity: 10);

        for (var n = 1; n <= 15; n++)   // nothing is sending yet: the queue fills up
            shipper.Emit(Line(n));
        await shipper.StartAsync(default);

        await Wait.Until(() => detector.Lines.Length == 10);
        Assert.Equal(Enumerable.Range(6, 10).Select(n => $"Wrote line {n}"), detector.Lines.Select(l => l.Split(' ', 5)[4]));
        Assert.Equal(5, shipper.Dropped);
        await shipper.StopAsync(default);
    }

    [Fact]
    public async Task Logging_never_waits_for_the_network()
    {
        var detector = new FakeDetector { Hang = true };
        using var shipper = new LogShipper(new Uri("http://detector/"), null, detector, Fast);
        await shipper.StartAsync(default);
        await Task.Delay(50);

        var watch = Stopwatch.StartNew();
        for (var n = 1; n <= 20_000; n++)
            shipper.Emit(Line(n));

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(2), $"20,000 lines took {watch.ElapsedMilliseconds} ms");
        await shipper.StopAsync(default);  // stopping does not hang either
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("http://127.0.0.1:8000", true)]
    [InlineData("https://detector.example.org/", true)]
    public void Shipping_is_off_without_an_address(string? url, bool on)
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?> { [$"{LogShipper.Section}:Url"] = url }).Build();
        using var shipper = LogShipper.FromSettings(config);
        Assert.Equal(on, shipper is not null);
    }

    [Fact]
    public void A_wrong_address_stops_the_app_at_start()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?> { [$"{LogShipper.Section}:Url"] = "ftp://detector" }).Build();
        Assert.Throws<InvalidOperationException>(() => LogShipper.FromSettings(config));
    }
}

/// <summary>The whole path: the running app sends every line of a request to a (fake) detection API over HTTP.</summary>
[Collection(PostgresTests.Name)]
public class ShippingAppTests(TempPostgres postgres)
{
    [Fact]
    public async Task Each_request_s_lines_reach_the_detection_api_exactly_as_in_the_file()
    {
        var received = new ConcurrentQueue<string>();
        var fake = WebApplication.CreateSlimBuilder();
        fake.WebHost.UseUrls("http://127.0.0.1:0");  // any free port
        await using var detector = fake.Build();
        detector.MapPost("/ingest", async (HttpRequest request) =>
        {
            using var body = await JsonDocument.ParseAsync(request.Body);
            foreach (var line in body.RootElement.GetProperty("lines").EnumerateArray())
                received.Enqueue(line.GetString()!);
            return Results.Ok();
        });
        await detector.StartAsync();

        await using var app = new TestApp(postgres) { ShipTo = detector.Urls.Single() };
        var client = app.Client();
        var order = await client.Order(1, (1, 2), (2, 1));
        var look = await client.GetAsync("/products/3");

        foreach (var response in new[] { order, look })
        {
            var id = response.Headers.GetValues(RequestLog.Header).Single();
            await Wait.Until(() => received.Any(l => l.Split(' ')[2] == id && l.Contains(" Finished ")));
            var inFile = app.LogLines().Where(l => l.Split(' ')[2] == id).ToArray();
            Assert.True(inFile.Length >= 4);
            Assert.Equal(inFile, received.Where(l => l.Split(' ')[2] == id));
        }
        Assert.Equal(app.LogLines(), received);  // nothing else: no framework lines, nothing lost
    }
}
