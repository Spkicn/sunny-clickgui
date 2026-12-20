using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace Sunny.ClickGui.Runtime;

/// <summary>
/// Opt-in frame telemetry for reproducible performance baselines. It is silent unless the
/// SUNNY_PERF_LOG environment variable names an output file, and never feeds back into rendering.
/// Output is a small TSV: the first column is the record type, times are milliseconds relative to
/// recorder creation. 'frame' rows are written after Present returns; 'event' rows mark show/hide.
/// </summary>
internal sealed class FramePerfRecorder : IDisposable
{
    private readonly StreamWriter _writer;
    private readonly double _ticksToMs = 1000.0 / Stopwatch.Frequency;
    private readonly long _origin = Stopwatch.GetTimestamp();
    private bool _failed;

    private FramePerfRecorder(StreamWriter writer) => _writer = writer;

    public static FramePerfRecorder? TryCreateFromEnvironment()
    {
        string? path = Environment.GetEnvironmentVariable("SUNNY_PERF_LOG");
        if (string.IsNullOrWhiteSpace(path)) return null;
        try
        {
            path = Path.GetFullPath(path);
            string? dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.ReadWrite);
            var writer = new StreamWriter(stream, new UTF8Encoding(false)) { AutoFlush = true };
            var recorder = new FramePerfRecorder(writer);
            recorder.Mark("host-ready");
            return recorder;
        }
        catch (Exception ex)
        {
            GuiLog.Write($"FramePerfRecorder disabled: {ex.Message}");
            return null;
        }
    }

    public void Mark(string name) => Write(FormattableString.Invariant($"event\t{ElapsedMs():F3}\t{name}"));

    public void Frame(long startTimestamp, bool closing)
    {
        double elapsed = ElapsedMs();
        double duration = (Stopwatch.GetTimestamp() - startTimestamp) * _ticksToMs;
        Write(FormattableString.Invariant($"frame\t{elapsed:F3}\t{(closing ? "close" : "open")}\t{duration:F3}"));
    }

    private double ElapsedMs() => (Stopwatch.GetTimestamp() - _origin) * _ticksToMs;

    private void Write(string line)
    {
        if (_failed) return;
        try { _writer.WriteLine(line); }
        catch { _failed = true; }
    }

    public void Dispose()
    {
        try { _writer.Dispose(); } catch { }
    }
}
