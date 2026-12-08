using System.Diagnostics;
using System.Security.Cryptography;
using Serilog.Context;

namespace OrderApi.Logging;

/// <summary>
/// Gives every request its own ID and writes its first and last log line.
/// Every line logged in between gets the same ID, so one request = one group of lines.
/// </summary>
public sealed class RequestLog(RequestDelegate next, ILogger<RequestLog> log)
{
    public const string Header = "X-Request-ID";

    public async Task InvokeAsync(HttpContext http)
    {
        var route = http.Route();
        if (route == HttpContextRoutes.Health)  // called every few seconds; it would flood the log
        {
            await next(http);
            return;
        }

        // Always made here, never taken from the caller: a caller who chooses the ID
        // could mix lines into another request's group.
        var id = RandomNumberGenerator.GetHexString(16, lowercase: true);
        http.Response.Headers[Header] = id;

        using (LogContext.PushProperty(LogLineFormatter.RequestIdProperty, id))
        {
            var method = http.KnownMethod();
            var watch = Stopwatch.StartNew();
            log.LogInformation("Started {Method} {Route}", method, route);

            try
            {
                await next(http);
            }
            catch (Exception e)
            {
                log.LogError(e, "Crashed while handling the request");
                if (!http.Response.HasStarted)
                {
                    http.Response.StatusCode = StatusCodes.Status500InternalServerError;
                    await http.Response.WriteAsJsonAsync(new { error = "Internal error", requestId = id });
                }
            }

            var status = http.Response.StatusCode;
            var ms = watch.ElapsedMilliseconds;
            if (status >= 500)
                log.LogError("Failed {Method} {Route}: status {Status} in {Ms} ms", method, route, status, ms);
            else if (status >= 400)
                log.LogWarning("Refused {Method} {Route}: status {Status} in {Ms} ms", method, route, status, ms);
            else
                log.LogInformation("Finished {Method} {Route}: status {Status} in {Ms} ms", method, route, status, ms);
        }
    }
}

public static class HttpContextRoutes
{
    public const string Health = "/health";

    /// <summary>The route PATTERN (/orders/{id}), not the typed address: that could contain anything.</summary>
    public static string Route(this HttpContext http) =>
        (http.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText ?? "unmatched";

    public static string KnownMethod(this HttpContext http) =>
        HttpMethods.IsGet(http.Request.Method) ? "GET" : HttpMethods.IsPost(http.Request.Method) ? "POST" : "OTHER";
}
