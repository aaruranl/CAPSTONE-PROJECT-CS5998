using System.Net;
using System.Net.Http.Json;
using System.Threading.Channels;
using Serilog.Core;
using Serilog.Events;

namespace OrderApi.Logging;

/// <summary>
/// Sends the app's own log lines to the anomaly detection API while the app runs (log shipping).
///
/// Why the app sends them itself: on a hosting service such as Azure App Service the app runs
/// alone, so there is no place for a separate program that reads the log file.
///
///  * Logging never waits for the network: a line only goes into a queue in memory. A background
///    task sends what is waiting about once a second, as one batch (POST /ingest).
///  * The lines are exactly the lines of the log file (same formatter), in the same order.
///  * Detection API down: the batch is kept and sent again later (waiting 1, 2, 4 ... 60 s).
///    The queue holds at most <see cref="Capacity"/> lines; when it is full the oldest waiting
///    lines are dropped and counted, so the app's memory stays bounded.
///  * Nothing is sent while the app is idle, so the hosted database behind the API can sleep.
///  * Its own problems go to the console only. In the shipped log they would feed themselves.
/// </summary>
public sealed class LogShipper : BackgroundService, ILogEventSink
{
    public const string Section = "LogShipping";
    public const string System = "demo";      // the name of this app in the detection API
    public const int MaxBatch = 5_000;         // lines per request (the API accepts up to 50,000)
    private static readonly TimeSpan MaxWait = TimeSpan.FromSeconds(60);

    private readonly LogLineFormatter _format = new();
    private readonly Channel<string> _queue;
    private readonly HttpClient _http;
    private readonly Uri _ingest;
    private readonly string? _apiKey;
    private readonly TimeSpan _interval;
    private long _dropped, _sent;
    private DateTime _lastWarning = DateTime.MinValue;

    public int Capacity { get; }
    public long Dropped => Interlocked.Read(ref _dropped);
    public long Sent => Interlocked.Read(ref _sent);

    public LogShipper(Uri api, string? apiKey, HttpMessageHandler? handler = null,
                      TimeSpan? interval = null, int capacity = 50_000)
    {
        _ingest = new Uri(api, "ingest");
        _apiKey = string.IsNullOrWhiteSpace(apiKey) ? null : apiKey;
        _interval = interval ?? TimeSpan.FromSeconds(1);
        _http = new HttpClient(handler ?? new HttpClientHandler()) { Timeout = TimeSpan.FromSeconds(30) };
        Capacity = capacity;
        _queue = Channel.CreateBounded<string>(
            new BoundedChannelOptions(capacity) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true },
            _ => Interlocked.Increment(ref _dropped));
    }

    /// <summary>The shipper the settings ask for, or null when LogShipping:Url is empty (shipping off).</summary>
    public static LogShipper? FromSettings(IConfiguration config)
    {
        var url = config[$"{Section}:Url"];
        if (string.IsNullOrWhiteSpace(url))
            return null;
        if (!Uri.TryCreate(url.TrimEnd('/') + "/", UriKind.Absolute, out var api) || api.Scheme is not ("http" or "https"))
            throw new InvalidOperationException($"{Section}:Url must be an http(s) address, e.g. http://127.0.0.1:8000");
        return new LogShipper(api, config[$"{Section}:ApiKey"]);
    }

    /// <summary>Called by Serilog for every line of the app. Only queues: never blocks, never throws.</summary>
    public void Emit(LogEvent logEvent)
    {
        var text = new StringWriter();
        _format.Format(logEvent, text);
        _queue.Writer.TryWrite(text.ToString().TrimEnd('\r', '\n'));
    }

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        var batch = new List<string>();
        try
        {
            while (await _queue.Reader.WaitToReadAsync(stop))
            {
                await Task.Delay(_interval, stop);  // let about a second of lines gather into one request
                Take(batch);
                for (var failures = 0; !await TrySendAsync(batch, stop);)
                    await Task.Delay(Backoff(++failures), stop);
                batch.Clear();
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            // the app is stopping: one last, short attempt for what is still waiting
            using var last = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            Take(batch);
            try { await TrySendAsync(batch, last.Token); }
            catch (OperationCanceledException) { }
        }
    }

    private void Take(List<string> batch)
    {
        while (batch.Count < MaxBatch && _queue.Reader.TryRead(out var line))
            batch.Add(line);
    }

    private TimeSpan Backoff(int failures) =>
        TimeSpan.FromTicks(Math.Min(MaxWait.Ticks, _interval.Ticks << Math.Min(failures - 1, 16)));

    /// <summary>True when the batch is done with: delivered, or refused for good (sending it again cannot help).</summary>
    private async Task<bool> TrySendAsync(List<string> batch, CancellationToken stop)
    {
        if (batch.Count == 0)
            return true;
        using var request = new HttpRequestMessage(HttpMethod.Post, _ingest)
        {
            Content = JsonContent.Create(new { dataset = System, lines = batch }),
        };
        if (_apiKey is not null)
            request.Headers.Add("X-Api-Key", _apiKey);

        HttpStatusCode status;
        try
        {
            using var response = await _http.SendAsync(request, stop);
            status = response.StatusCode;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException && !stop.IsCancellationRequested)
        {
            Warn($"detection API not reachable ({e.GetType().Name}); {batch.Count} lines kept, will try again");
            return false;
        }

        if ((int)status < 300)
        {
            Interlocked.Add(ref _sent, batch.Count);
            return true;
        }
        if (status is HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests || (int)status >= 500)
        {
            Warn($"detection API answered {(int)status}; {batch.Count} lines kept, will try again");
            return false;
        }
        Warn($"detection API refused the lines ({(int)status}); {batch.Count} lines dropped. Check {Section}:Url and :ApiKey");
        Interlocked.Add(ref _dropped, batch.Count);
        return true;
    }

    /// <summary>At most one warning every 30 s: a problem that lasts must not flood the console.</summary>
    private void Warn(string message)
    {
        if (DateTime.UtcNow - _lastWarning < TimeSpan.FromSeconds(30))
            return;
        _lastWarning = DateTime.UtcNow;
        Console.Error.WriteLine($"{_lastWarning:yyyy-MM-ddTHH:mm:ssZ} log shipping: {message} (dropped so far: {Dropped})");
    }

    public override void Dispose()
    {
        base.Dispose();
        _http.Dispose();
    }
}
