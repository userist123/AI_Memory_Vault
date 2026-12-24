using LogAnalyzer.Dfir.IO;

namespace LogAnalyzer.Dfir.Motor;

/// <summary>
/// The way of the engine through one log. The application finds the places of the records itself (<see cref="EvtxRepair.Inspect"/>), so an engine that was taken
/// over by the log it reads cannot leave out a record: each one it gives must be the next of the file. A full log begins at its oldest chunk and goes on at the
/// start of the file; so the first chunk can be any, and from there the chunks follow each other in a circle.
/// </summary>
/// <param name="chunks">All chunks of the file that the engine reads, in the order of the file.</param>
public sealed class MotorCourse(IReadOnlyList<EvtxChunkInfo> chunks)
{
    private int _first = -1, _chunk, _next;

    /// <summary>Null = the record at this place is the next one. Otherwise what is wrong, in words that follow „motorul rapid s-a oprit”.</summary>
    public string? Next(uint chunk, uint offset)
    {
        if (chunk >= chunks.Count) return $"a dat o înregistrare din chunk-ul {chunk}, pe care fișierul nu îl are întreg";
        int now = (int)chunk;
        if (_first < 0) _first = _chunk = now;
        else if (now != _chunk)
        {
            if (LeftOut(now) is { } missing) return missing;
            (_chunk, _next) = (now, 0);
        }
        var places = chunks[now].Records;
        if (_next == places.Count) return $"a dat mai multe înregistrări decât are chunk-ul {now} ({places.Count})";
        if (offset > places[_next]) return Skipped(now, _next);
        if (offset < places[_next]) return $"a dat o înregistrare de la poziția {offset} din chunk-ul {now}, unde fișierul nu are una";
        _next++;
        return null;
    }

    /// <summary>The engine says that it finished. Null = it gave every record of the file.</summary>
    public string? End()
    {
        if (_first >= 0) return LeftOut(_first);
        int with = Enumerable.Range(0, chunks.Count).FirstOrDefault(i => chunks[i].Records.Count > 0, -1);
        return with < 0 ? null : Skipped(with, 0);
    }

    /// <summary>What is still in the current chunk, and in the chunks between it and <paramref name="next"/>.</summary>
    private string? LeftOut(int next)
    {
        if (_next < chunks[_chunk].Records.Count) return Skipped(_chunk, _next);
        for (int i = (_chunk + 1) % chunks.Count; i != next; i = (i + 1) % chunks.Count)
            if (chunks[i].Records.Count > 0) return Skipped(i, 0);
        return null;
    }

    private string Skipped(int chunk, int record) => $"a sărit înregistrarea de la poziția {chunks[chunk].Records[record]} din chunk-ul {chunk}";
}
