using System.Globalization;
using Serilog.Events;
using Serilog.Formatting;
using Serilog.Formatting.Display;

namespace OrderApi.Logging;

/// <summary>
/// Writes one log event as exactly one line:
///
///   2026-11-30T14:03:22.101Z INFO 9f86d081884c7d65 OrderService Created order 12: total 39.98
///   time (UTC)               level request ID      component    message
///
/// The request ID is what the anomaly detector groups by, so it is always the third field.
/// </summary>
public sealed class LogLineFormatter : ITextFormatter
{
    public const string RequestIdProperty = "ReqId";
    private const string NoRequest = "-";

    // :lj = plain text. The default would put quotes around every string value.
    private static readonly MessageTemplateTextFormatter Message = new("{Message:lj}", CultureInfo.InvariantCulture);

    public void Format(LogEvent e, TextWriter output)
    {
        var text = new StringWriter(CultureInfo.InvariantCulture);
        Message.Format(e, text);

        var line = $"{e.Timestamp.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture)} " +
                   $"{Level(e.Level)} {Value(e, RequestIdProperty) ?? NoRequest} {Component(e)} {text}";
        if (e.Exception is not null)
            line += $" [{ExceptionTypes(e.Exception)}]";

        output.WriteLine(OneLine(line));
    }

    private static string Level(LogEventLevel level) => level switch
    {
        LogEventLevel.Fatal => "FATAL",
        LogEventLevel.Error => "ERROR",
        LogEventLevel.Warning => "WARN",
        LogEventLevel.Information => "INFO",
        _ => "DEBUG",
    };

    private static string Component(LogEvent e) => Value(e, "SourceContext")?.Split('.')[^1] ?? NoRequest;

    private static string? Value(LogEvent e, string name) =>
        e.Properties.TryGetValue(name, out var p) && p is ScalarValue { Value: string s } ? s : null;

    /// <summary>Only the exception TYPES: the messages can contain the database address or user.</summary>
    private static string ExceptionTypes(Exception e) =>
        e.InnerException is null ? e.GetType().Name : $"{e.GetType().Name} > {ExceptionTypes(e.InnerException)}";

    /// <summary>A line break inside a value would let a caller write fake log lines ("log injection").</summary>
    private static string OneLine(string line) =>
        string.Concat(line.Select(c => BreaksLine(char.GetUnicodeCategory(c)) ? ' ' : c));

    private static bool BreaksLine(UnicodeCategory category) => category
        is UnicodeCategory.Control or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator;
}
