using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace GearShift.Services;

/// <summary>Measured gameplay frame pacing and optional latency metrics from a PresentMon CSV.</summary>
public sealed record PresentMonCaptureMetrics(
    string Application,
    int FrameCount,
    double AverageFps,
    double OnePercentLowFps,
    double P99FrameTimeMs,
    double AverageFrameTimeMs,
    double? AverageLatencyMs,
    double? P95LatencyMs,
    string LatencyMetric,
    string FrameTimeMetric,
    bool HasOtherCaptures,
    bool IsShortCapture);

/// <summary>
/// Imports PresentMon CSVs without bundling or running a third-party collector. When a file
/// contains multiple apps or swap chains, only its busiest app/process/swap-chain is analyzed
/// so unrelated frames are never mixed into one FPS result.
/// </summary>
public static class PresentMonCsvAnalyzer
{
    public static PresentMonCaptureMetrics AnalyzeFile(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("A CSV path is required.", nameof(path));
        return Analyze(File.ReadAllText(path, Encoding.UTF8));
    }

    public static PresentMonCaptureMetrics Analyze(string csv)
    {
        if (string.IsNullOrWhiteSpace(csv))
            throw new InvalidDataException("The CSV file is empty.");

        using var reader = new StringReader(csv);
        var rows = ReadRows(reader).GetEnumerator();
        if (!rows.MoveNext()) throw new InvalidDataException("The CSV file has no header row.");
        var header = rows.Current.Select((value, index) => (Name: value.Trim().TrimStart('\uFEFF'), Index: index))
            .Where(item => item.Name.Length > 0)
            .GroupBy(item => item.Name, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.First().Index, StringComparer.OrdinalIgnoreCase);

        var displayIndex = FindColumn(header, "MsBetweenDisplayChange");
        var presentsIndex = FindColumn(header, "MsBetweenPresents");
        if (displayIndex < 0 && presentsIndex < 0)
            throw new InvalidDataException("No PresentMon frame-time column was found (expected MsBetweenDisplayChange or MsBetweenPresents).");

        var appIndex = FindColumn(header, "Application");
        var pidIndex = FindColumn(header, "ProcessID");
        var swapChainIndex = FindColumn(header, "SwapChainAddress");
        var clickLatencyIndex = FindColumn(header, "MsClickToPhotonLatency");
        var pcLatencyIndex = FindColumn(header, "MsPCLatency");
        var displayLatencyIndex = FindColumn(header, "DisplayLatency");

        var captures = new Dictionary<string, CaptureAccumulator>(StringComparer.OrdinalIgnoreCase);
        while (rows.MoveNext())
        {
            var fields = rows.Current;
            if (fields.All(string.IsNullOrWhiteSpace)) continue;
            var displayMs = ReadPositive(fields, displayIndex);
            var presentsMs = ReadPositive(fields, presentsIndex);
            if (!displayMs.HasValue && !presentsMs.HasValue) continue;

            var app = ReadField(fields, appIndex);
            if (app.Length == 0) app = "Unknown application";
            var processId = ReadField(fields, pidIndex);
            var swapChain = ReadField(fields, swapChainIndex);
            var key = $"{app}\u001f{processId}\u001f{swapChain}";
            if (!captures.TryGetValue(key, out var capture))
            {
                capture = new CaptureAccumulator(app);
                captures.Add(key, capture);
            }

            if (displayMs.HasValue) capture.DisplayIntervals.Add(displayMs.Value);
            if (presentsMs.HasValue) capture.PresentIntervals.Add(presentsMs.Value);
            AddPositive(capture.ClickToPhotonLatencies, fields, clickLatencyIndex);
            AddPositive(capture.PcLatencies, fields, pcLatencyIndex);
            AddPositive(capture.DisplayLatencies, fields, displayLatencyIndex);
        }

        if (captures.Count == 0)
            throw new InvalidDataException("No valid frame-time samples were found in the CSV.");

        var selected = captures.Values
            .OrderByDescending(c => c.DisplayIntervals.Count > 0 ? c.DisplayIntervals.Count : c.PresentIntervals.Count)
            .First();
        var intervals = selected.DisplayIntervals.Count > 0
            ? selected.DisplayIntervals
            : selected.PresentIntervals;
        var metric = selected.DisplayIntervals.Count > 0 ? "MsBetweenDisplayChange" : "MsBetweenPresents";
        intervals.Sort();
        var averageFrameTime = intervals.Average();
        var p99FrameTime = Percentile(intervals, 0.99);
        var slowFrameCount = Math.Max(1, (int)Math.Ceiling(intervals.Count * 0.01));
        var onePercentLowFrameTime = intervals.Skip(intervals.Count - slowFrameCount).Average();

        var latencySamples = selected.ClickToPhotonLatencies.Count > 0
            ? selected.ClickToPhotonLatencies
            : selected.PcLatencies.Count > 0
                ? selected.PcLatencies
                : selected.DisplayLatencies;
        var latencyMetric = selected.ClickToPhotonLatencies.Count > 0
            ? "MsClickToPhotonLatency"
            : selected.PcLatencies.Count > 0
                ? "MsPCLatency"
                : selected.DisplayLatencies.Count > 0 ? "DisplayLatency" : "";
        latencySamples.Sort();
        double? averageLatency = latencySamples.Count > 0 ? latencySamples.Average() : null;
        double? p95Latency = latencySamples.Count > 0 ? Percentile(latencySamples, 0.95) : null;

        return new PresentMonCaptureMetrics(
            selected.Application,
            intervals.Count,
            1000.0 / averageFrameTime,
            1000.0 / onePercentLowFrameTime,
            p99FrameTime,
            averageFrameTime,
            averageLatency,
            p95Latency,
            latencyMetric,
            metric,
            captures.Count > 1,
            intervals.Count < 1000);
    }

    private static int FindColumn(IReadOnlyDictionary<string, int> header, string name)
        => header.TryGetValue(name, out var index) ? index : -1;

    private static string ReadField(IReadOnlyList<string> fields, int index)
        => index >= 0 && index < fields.Count ? fields[index].Trim() : "";

    private static void AddPositive(List<double> target, IReadOnlyList<string> fields, int index)
    {
        var value = ReadPositive(fields, index);
        if (value.HasValue) target.Add(value.Value);
    }

    private static double? ReadPositive(IReadOnlyList<string> fields, int index)
    {
        if (index < 0 || index >= fields.Count) return null;
        var text = fields[index].Trim();
        return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
            && double.IsFinite(value) && value > 0
            ? value
            : null;
    }

    private static double Percentile(IReadOnlyList<double> sorted, double percentile)
    {
        if (sorted.Count == 0) return 0;
        var index = Math.Clamp((int)Math.Ceiling(sorted.Count * percentile) - 1, 0, sorted.Count - 1);
        return sorted[index];
    }

    /// <summary>Small RFC-4180-style parser: commas and escaped quotes inside quoted fields are preserved.</summary>
    private static IEnumerable<List<string>> ReadRows(TextReader reader)
    {
        var fields = new List<string>();
        var value = new StringBuilder();
        var quoted = false;
        var sawData = false;
        int read;
        while ((read = reader.Read()) >= 0)
        {
            var c = (char)read;
            if (quoted)
            {
                if (c == '"')
                {
                    if (reader.Peek() == '"')
                    {
                        reader.Read();
                        value.Append('"');
                    }
                    else quoted = false;
                }
                else value.Append(c);
                sawData = true;
                continue;
            }

            if (c == '"' && value.Length == 0)
            {
                quoted = true;
                sawData = true;
            }
            else if (c == ',')
            {
                fields.Add(value.ToString());
                value.Clear();
                sawData = true;
            }
            else if (c is '\r' or '\n')
            {
                if (c == '\r' && reader.Peek() == '\n') reader.Read();
                fields.Add(value.ToString());
                value.Clear();
                if (sawData || fields.Count > 1) yield return fields;
                fields = new List<string>();
                sawData = false;
            }
            else
            {
                value.Append(c);
                sawData = true;
            }
        }

        if (sawData || value.Length > 0 || fields.Count > 0)
        {
            fields.Add(value.ToString());
            yield return fields;
        }
    }

    private sealed class CaptureAccumulator(string application)
    {
        public string Application { get; } = application;
        public List<double> DisplayIntervals { get; } = new();
        public List<double> PresentIntervals { get; } = new();
        public List<double> ClickToPhotonLatencies { get; } = new();
        public List<double> PcLatencies { get; } = new();
        public List<double> DisplayLatencies { get; } = new();
    }
}
