using System.Security.Cryptography;
using System.Text;
using OrderApi.Logging;

namespace OrderApi;

/// <summary>Every endpoint except /health needs the header X-Api-Key, when a key is configured.</summary>
public sealed class ApiKeyCheck(RequestDelegate next, IConfiguration config, ILogger<ApiKeyCheck> log)
{
    public const string Header = "X-Api-Key";
    public const string Setting = "ApiKey";

    private readonly byte[]? _expected = string.IsNullOrWhiteSpace(config[Setting]) ? null : Hash(config[Setting]!);

    public async Task InvokeAsync(HttpContext http)
    {
        if (_expected is null || http.Route() == HttpContextRoutes.Health || IsCorrect(http.Request.Headers[Header]))
        {
            await next(http);
            return;
        }

        log.LogWarning("Blocked request: wrong or missing API key");
        http.Response.StatusCode = StatusCodes.Status401Unauthorized;
        await http.Response.WriteAsJsonAsync(new { error = $"Send the API key in the {Header} header" });
    }

    // Compares in constant time, so the response time does not reveal how much of a guess was right
    private bool IsCorrect(string? key) => CryptographicOperations.FixedTimeEquals(Hash(key ?? ""), _expected);

    private static byte[] Hash(string text) => SHA256.HashData(Encoding.UTF8.GetBytes(text));
}
