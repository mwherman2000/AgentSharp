using System.Diagnostics;

namespace AgentSharpLib.Output;

/// <summary>
/// A console line, redrawn in place, shown during the two stretches of a model response with nothing else on
/// screen, either of which can last minutes: before the model starts answering ("Waiting for model... 45s") and
/// while it composes a tool call ("Preparing write_file... 42,180 characters received, 6m 10s").
/// A timer redraws it, so the elapsed time keeps moving when nothing is arriving. It appears only if the stretch
/// is still going after a short delay, and <see cref="Stop"/> erases it.
/// </summary>
public sealed class ToolInputStatusLine
{
    private readonly object _lock = new();
    private readonly Action<string> _write;
    private readonly Func<int> _width;
    private readonly Func<bool> _atLineStart;
    private readonly TimeSpan _interval;
    private readonly Stopwatch _elapsed = new();
    private Timer? _timer;
    private Func<TimeSpan, string>? _format;
    private int _characters;
    private int _drawnLength;
    private readonly Stopwatch _sinceData = new(); // not running until the request has received something
    private int _pings;
    private long _promptTokens;                    // the provider's count for this request's prompt; 0 until it says

    /// <param name="write">Writes text to the console as it is, with no added line break.</param>
    /// <param name="width">The console width; the line is cut to fit so it never wraps.</param>
    /// <param name="atLineStart">True if the cursor is in the first column.</param>
    /// <param name="interval">How long before the line first appears, and between redraws. Default one second.</param>
    public ToolInputStatusLine(Action<string> write, Func<int> width, Func<bool> atLineStart, TimeSpan? interval = null)
    {
        _write = write;
        _width = width;
        _atLineStart = atLineStart;
        _interval = interval ?? TimeSpan.FromSeconds(1);
    }

    /// <summary>Shows the line for a tool call being composed.</summary>
    public void Start(string toolName)
    {
        lock (_lock)
        {
            // The ping count restarts with the timer, so the line counts pings during this stretch only.
            _pings = 0;
            Begin(elapsed => Format(toolName, _characters, elapsed) + HeartbeatSuffix());
        }
    }

    /// <summary>Shows the line for a request the model has not started answering.</summary>
    public void StartWaiting(string? who = null)
    {
        lock (_lock)
        {
            // A new request: the last-data timer and ping count start over.
            _sinceData.Reset();
            _pings = 0;
            _promptTokens = 0;
            Begin(elapsed => FormatWaiting(elapsed, who) + HeartbeatSuffix());
        }
    }

    /// <summary>Shows a time bar for a wait that gives up after <paramref name="limit"/>.</summary>
    public void StartTimed(string label, TimeSpan limit) => Begin(elapsed => FormatTimed(label, elapsed, limit));

    private void Begin(Func<TimeSpan, string> format)
    {
        lock (_lock)
        {
            Stop();
            _format = format;
            _characters = 0;
            _elapsed.Restart();
            _timer = new Timer(_ => Draw(), null, _interval, _interval);
        }
    }

    public void Received(int totalCharacters)
    {
        lock (_lock) _characters = totalCharacters;
    }

    /// <summary>Records that the stream sent something; shown while <see cref="AgentFlags.Heartbeat"/> is on.</summary>
    public void Heartbeat(bool isPing)
    {
        lock (_lock)
        {
            _sinceData.Restart();
            if (isPing) _pings++;
        }
    }

    /// <summary>Records the provider's token count for this request's prompt; shown with the heartbeat.</summary>
    public void PromptTokens(long tokens)
    {
        lock (_lock) _promptTokens = tokens;
    }

    private string HeartbeatSuffix() => AgentFlags.Heartbeat
        ? FormatHeartbeat(_sinceData.IsRunning ? _sinceData.Elapsed : null, _pings, _promptTokens,
            _characters > 0 ? (long)(_characters / AgentSharpLib.Agent.HistoryCompactor.CharsPerStructuredToken) : null)
        : "";

    /// <summary>
    /// " (2 pings, 1m 05s; 1,098,968 tokens in, ~1,200 out)": pings so far, time since any data, and the tokens the
    /// provider counted in the prompt (exact) and the tool call composed so far (estimated, from its characters).
    /// A ping itself carries no count; these are the last figures the stream gave.
    /// </summary>
    internal static string FormatHeartbeat(TimeSpan? sinceData, int pings, long promptTokens = 0, long? outputEstimate = null)
    {
        if (sinceData is not { } since) return " (nothing received yet)";
        var tokens = promptTokens > 0 || outputEstimate > 0
            ? "; " + string.Join(", ", new[]
              {
                  promptTokens > 0 ? string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{promptTokens:N0} tokens in") : null,
                  outputEstimate > 0 ? string.Create(System.Globalization.CultureInfo.InvariantCulture, $"~{outputEstimate:N0} out") : null,
              }.Where(t => t is not null))
            : "";
        return $" ({pings} {(pings == 1 ? "ping" : "pings")}, {Time(since)}{tokens})";
    }

    public void Stop()
    {
        lock (_lock)
        {
            _timer?.Dispose();
            _timer = null;
            _format = null;
            if (_drawnLength == 0) return;
            _write("\r" + new string(' ', _drawnLength) + "\r");
            _drawnLength = 0;
        }
    }

    internal static string Format(string toolName, int characters, TimeSpan elapsed) =>
        string.Create(System.Globalization.CultureInfo.InvariantCulture,
            $"  Preparing {toolName}... {characters:N0} characters received, {Time(elapsed)}");

    internal static string FormatWaiting(TimeSpan elapsed, string? who = null) => $"  {(who is null ? "" : who + ": ")}Waiting for model... {Time(elapsed)}";

    internal static string FormatTimed(string label, TimeSpan elapsed, TimeSpan limit)
    {
        const int width = 30;
        var filled = (int)Math.Clamp(elapsed / limit * width, 0, width);
        return $"  {label} [{new string('#', filled)}{new string('-', width - filled)}] {Time(elapsed)} of {Time(limit)}";
    }

    /// <summary>"8s" under a minute, otherwise minutes and seconds: "2m 08s".</summary>
    internal static string Time(TimeSpan elapsed) =>
        elapsed.TotalMinutes >= 1 ? $"{(int)elapsed.TotalMinutes}m {elapsed.Seconds:00}s" : $"{elapsed.Seconds}s";

    private void Draw()
    {
        lock (_lock)
        {
            if (_format is null) return; // a tick that was already queued when Stop ran
            try
            {
                var text = _format(_elapsed.Elapsed);
                var max = Math.Max(1, _width() - 1);
                if (text.Length > max) text = text[..max];
                if (_drawnLength == 0 && !_atLineStart()) _write(Environment.NewLine);
                _write("\r" + text.PadRight(Math.Min(_drawnLength, max)));
                _drawnLength = text.Length;
            }
            catch (IOException) { } // no usable console; an exception on a timer thread would end the process
        }
    }
}
