namespace LogAnalyzer.Dfir.Devices;

/// <summary>
/// The readings of the device list by one run of the monitor: whether they fail now, since when and why (pure). The sealed audit gets ONE record when they stop and one when they are
/// back, however many readings fail in between; the monitor seals what this returns, and check D05 counts the interval as not watched (<see cref="DeviceMonitorCoverage.Lost"/>).
/// </summary>
/// <param name="silence">A time between two readings longer than this is a pause of the monitor (the station slept), not a reading that failed.</param>
public sealed class DeviceReadings(TimeSpan silence)
{
    /// <summary>The reason of the record sealed at the first failed reading (the cause follows it); how long it lasts is not known yet.</summary>
    public const string StoppedReason = "lista dispozitivelor nu mai poate fi citită";

    /// <summary>The reason of the record sealed when the list was read again, or when the monitor was closed before that: the whole interval.</summary>
    public const string IntervalReason = "lista dispozitivelor nu a putut fi citită în acest interval";

    /// <summary>The reason of a silence between two readings.</summary>
    public const string PauseReason = "pauza monitorului (stația în repaus sau aplicația oprită din execuție)";

    private DateTimeOffset _startedUtc, _sinceUtc;

    /// <summary>The last attempt to read the list failed.</summary>
    public bool Failing { get; private set; }

    /// <summary>The time of the last good reading; null = none since the monitor started.</summary>
    public DateTimeOffset? LastGoodUtc { get; private set; }

    /// <summary>The start of this run.</summary>
    public DateTimeOffset StartedUtc => _startedUtc;

    /// <summary>The start of the interval without readings (meaningful while <see cref="Failing"/>).</summary>
    public DateTimeOffset SinceUtc => _sinceUtc;

    /// <summary>The cause of the last failure; "" while the list is read.</summary>
    public string Why { get; private set; } = "";

    public void Started(DateTimeOffset nowUtc) => _startedUtc = nowUtc;

    /// <summary>A reading that began at <paramref name="beganUtc"/> failed. Returns what is to be sealed: nothing after the first failure in a row.</summary>
    public IReadOnlyList<SealedGap> Failed(DateTimeOffset beganUtc, DateTimeOffset nowUtc, string why)
    {
        Why = why;
        if (Failing) return [];
        Failing = true;
        var last = LastGoodUtc ?? _startedUtc;
        // the station slept and the first reading after it failed: the pause keeps its own reason, the failure begins with this reading
        bool pause = beganUtc - last > silence;
        _sinceUtc = pause ? beganUtc : last;
        var stopped = new SealedGap(_sinceUtc, nowUtc, StoppedReason + ": " + why);
        return pause ? [new SealedGap(last, beganUtc, PauseReason), stopped] : [stopped];
    }

    /// <summary>The list was read, and everything that follows a reading was done. Returns the record of the interval that ends now, if there was one.</summary>
    public SealedGap? Good(DateTimeOffset nowUtc)
    {
        var ended = Failing ? new SealedGap(_sinceUtc, nowUtc, IntervalReason + ": " + Why) : null;
        LastGoodUtc = nowUtc;
        Failing = false;
        Why = "";
        return ended;
    }

    /// <summary>The monitor is closed: an interval still open ends with it.</summary>
    public SealedGap? Closed(DateTimeOffset nowUtc) =>
        Failing ? new SealedGap(_sinceUtc, nowUtc, IntervalReason + ", până la oprirea monitorului: " + Why) : null;

    /// <summary>
    /// What the page says at once while the readings fail ("" = they do not): since when, why, and what that means for a device connected now.
    /// </summary>
    /// <param name="time">Writes a moment in the clock of the page, for this sentence.</param>
    /// <param name="retry">„la 2 secunde”: how often the reading is tried again.</param>
    public string Banner(Func<DateTimeOffset, string> time, string retry)
    {
        if (!Failing) return "";
        var since = LastGoodUtc is { } good ? $"Lista dispozitivelor nu a mai fost citită de la {time(good)}: "
            : $"Lista dispozitivelor nu a putut fi citită niciodată de la pornirea monitorului ({time(_startedUtc)}): ";
        return since + Why.TrimEnd('.') + ". Ce se conectează acum nu se vede și nu se înregistrează, iar tabelul arată ultima stare cunoscută. Citirea se reîncearcă singură, " + retry + ".";
    }
}
