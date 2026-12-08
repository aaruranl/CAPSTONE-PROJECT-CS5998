using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Npgsql;

namespace OrderApi.Tests;

/// <summary>
/// A PostgreSQL server for the tests only: started in a temporary folder on this computer, stopped and
/// deleted afterwards. The tests never connect to the real database in appsettings.json.
/// Needs PostgreSQL on the computer (macOS: brew install postgresql@17); it does not have to be running.
/// </summary>
public sealed class TempPostgres : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("orderapi-pg-").FullName;
    private readonly int _port = FreePort();

    public TempPostgres()
    {
        Run("initdb", "-D", _folder, "-U", "test", "-A", "trust", "-E", "UTF8", "--locale=C");
        Run("pg_ctl", "-D", _folder, "-w", "-l", Path.Combine(_folder, "server.log"), "start", "-o",
            $"-p {_port} -c listen_addresses=127.0.0.1 -c unix_socket_directories= -c fsync=off -c max_connections=300");
    }

    /// <summary>Creates a new, empty database and returns its connection string.</summary>
    public string NewDatabase()
    {
        var name = $"test_{Guid.NewGuid():N}";
        using var connection = new NpgsqlConnection($"Host=127.0.0.1;Port={_port};Username=test;Database=postgres;Pooling=false");
        connection.Open();
        new NpgsqlCommand($"CREATE DATABASE {name}", connection).ExecuteNonQuery();
        return $"Host=127.0.0.1;Port={_port};Username=test;Database={name};Maximum Pool Size=20";
    }

    public void Dispose()
    {
        Run("pg_ctl", "-D", _folder, "-w", "-m", "immediate", "stop");
        Directory.Delete(_folder, recursive: true);
    }

    private static void Run(string program, params string[] arguments)
    {
        var info = new ProcessStartInfo(Find(program), arguments) { Environment = { ["LC_ALL"] = "C" } };
        using var process = Process.Start(info)!;
        process.WaitForExit();
        if (process.ExitCode != 0)
            throw new InvalidOperationException($"{program} failed with code {process.ExitCode}");
    }

    private static string Find(string program) =>
        (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)
        .Append("/opt/homebrew/opt/postgresql@17/bin").Append("/usr/local/opt/postgresql@17/bin")
        .Select(folder => Path.Combine(folder, program)).FirstOrDefault(File.Exists)
        ?? throw new InvalidOperationException($"{program} not found. Install PostgreSQL (macOS: brew install postgresql@17).");

    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }
}

[CollectionDefinition(Name)]
public class PostgresTests : ICollectionFixture<TempPostgres>
{
    public const string Name = "postgres";
}
