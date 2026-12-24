using System.Diagnostics;

namespace LogAnalyzer.Dfir.Windows.Investigation;

/// <summary>
/// The progress of an analysis, with the time of every phase that took longer than one second, one line each, so a slow run says where the time goes.
/// A phase lasts from its own message to the next one.
/// </summary>
internal sealed class PhaseTimes(IProgress<string> inner, Func<TimeSpan>? clock = null) : IProgress<string>
{
    private readonly Func<TimeSpan> _now = clock ?? Started();
    private string _phase = "";
    private TimeSpan _since;

    private static Func<TimeSpan> Started() { var w = Stopwatch.StartNew(); return () => w.Elapsed; }

    public void Report(string value)
    {
        Finish();
        _phase = value;
        _since = _now();
        inner.Report(value);
    }

    /// <summary>Closes the last phase.</summary>
    public void Finish()
    {
        var took = _now() - _since;
        if (_phase.Length > 0 && took > TimeSpan.FromSeconds(1))
            inner.Report($"Durată: {took.TotalSeconds.ToString("0.0", System.Globalization.CultureInfo.GetCultureInfo("ro-RO"))} s pentru „{_phase}”");
        _phase = "";
    }
}
