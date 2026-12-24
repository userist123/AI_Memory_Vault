namespace LogAnalyzer.Dfir.Reporting;

/// <summary>
/// The classification marking line printed on a report (header and every footer). The marking is typed by the operator and never checked by the
/// application (it is not verified against the content and not per paragraph); an empty marking is printed as "Fără marcaj introdus", never omitted.
/// </summary>
public static class MarkingText
{
    public const string Note = "marcaj introdus manual, neverificat de aplicație";
    public const string None = "Fără marcaj introdus";

    /// <summary>"Marcaj: … (marcaj introdus manual, neverificat de aplicație)", or <see cref="None"/> alone: there is no marking to call "entered manually".</summary>
    public static string Line(string? marking) =>
        string.IsNullOrWhiteSpace(marking) ? None : $"Marcaj: {marking.Trim()} ({Note})";
}
