using System.Net;
using System.Text.RegularExpressions;
using OrderApi.Logging;
using Serilog.Events;
using Serilog.Parsing;

namespace OrderApi.Tests;

/// <summary>The log is the product of this app: the anomaly detector depends on its exact form.</summary>
[Collection(PostgresTests.Name)]
public partial class LogTests(TempPostgres postgres) : IAsyncLifetime
{
    private readonly TestApp _app = new(postgres);
    private HttpClient _client = null!;

    public Task InitializeAsync() { _client = _app.Client(); return Task.CompletedTask; }
    public async Task DisposeAsync() => await _app.DisposeAsync();

    [GeneratedRegex(@"^\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d\.\d{3}Z (INFO|WARN|ERROR) [0-9a-f]{16} [A-Za-z]+ [A-Z]\S* ?.*$")]
    private static partial Regex LineFormat();

    [Fact]
    public async Task With_many_requests_at_once_every_line_stays_with_its_own_request()
    {
        var responses = await Task.WhenAll(Enumerable.Range(1, 40).Select(n => _client.Order(n, (n % 20 + 1, 1))));

        Assert.All(_app.LogLines(), line => Assert.Matches(LineFormat(), line));
        for (var n = 1; n <= 40; n++)
        {
            var id = responses[n - 1].Headers.GetValues(RequestLog.Header).Single();
            var own = _app.LogLines().Where(l => l.Split(' ')[2] == id).ToArray();
            Assert.Equal(11, own.Length);
            Assert.Contains("Started", own[0]);
            Assert.Contains($"for customer {n} with", own[1]);
            Assert.Contains("Finished", own[^1]);
        }
    }

    [Fact]
    public async Task The_caller_cannot_choose_the_request_id()
    {
        _client.DefaultRequestHeaders.Add(RequestLog.Header, "chosen-by-caller");
        var response = await _client.GetAsync("/products/1");

        Assert.NotEqual("chosen-by-caller", response.Headers.GetValues(RequestLog.Header).Single());
        Assert.DoesNotContain(_app.LogLines(), line => line.Contains("chosen-by-caller"));
    }

    [Theory]
    [InlineData("/x%0aforged%20line")]
    [InlineData("/products/1%0d%0aforged%20line")]
    [InlineData("/x?q=%0aforged")]
    public async Task The_address_cannot_write_into_the_log(string address)
    {
        var response = await _client.GetAsync(address);

        Assert.Equal(["INFO Started", "WARN Refused"], _app.Steps(response));
        Assert.DoesNotContain(_app.LogLines(), line => line.Contains("forged"));
    }

    [Fact]
    public void A_value_with_line_breaks_still_gives_one_line()
    {
        var breaks = new[] { 0x0A, 0x0D, 0x0B, 0x0C, 0x1C, 0x85, 0x2028, 0x2029 }.Select(c => ((char)c).ToString());
        var value = new ScalarValue($"a{string.Join("b", breaks)}c");
        var output = new StringWriter();
        new LogLineFormatter().Format(new LogEvent(DateTimeOffset.UtcNow, LogEventLevel.Information, null,
            new MessageTemplateParser().Parse("Value {V}"), [new LogEventProperty("V", value)]), output);

        var line = output.ToString()[..^Environment.NewLine.Length];
        Assert.DoesNotContain(line, c => char.IsControl(c) || c is (char)0x2028 or (char)0x2029);
    }

    [Fact]
    public async Task A_crash_is_logged_without_its_message_and_still_ends_the_request()
    {
        _app.Bank.Crash = true;
        var response = await _client.Order(1, (1, 1));

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Equal(["ERROR Crashed", "ERROR Failed"], _app.Steps(response)[^2..]);
        Assert.Contains(_app.LogLines(), line => line.EndsWith("[InvalidOperationException]"));
        Assert.DoesNotContain(_app.LogLines(), line => line.Contains("secret detail"));
        Assert.DoesNotContain("secret detail", await response.Content.ReadAsStringAsync());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("wrong")]
    [InlineData("test-key2")]
    public async Task Without_the_right_key_nothing_works(string? key)
    {
        var stranger = _app.CreateClient();
        if (key is not null)
            stranger.DefaultRequestHeaders.Add(ApiKeyCheck.Header, key);

        var response = await stranger.Order(1, (1, 1));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(["INFO Started", "WARN Blocked", "WARN Refused"], _app.Steps(response));
        Assert.Equal(200, await _app.Stock(1));
    }

    [Fact]
    public async Task Health_is_open_and_not_logged()
    {
        var response = await _app.CreateClient().GetAsync("/health");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Empty(_app.LogLines());
    }
}
