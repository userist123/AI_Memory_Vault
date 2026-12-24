using System.Text;
using System.Text.Json;
using LogAnalyzer.Dfir.IO;
using LogAnalyzer.Dfir.Language;

namespace LogAnalyzer.Dfir.Profile;

/// <summary>Result of an import / paste / load: what was accepted and every problem found, per line. Nothing is dropped silently.</summary>
public sealed class ProfileImportResult
{
    public ProcedureProfile? Profile { get; init; }
    /// <summary>Set by <see cref="ProfileStore.Load"/> when a profile file is there but gives no profile: why, in words. Null = no file, or the profile was read.</summary>
    public string? Unreadable { get; init; }
    public int RowsAccepted { get; init; }
    public int RowsRejected { get; init; }
    public List<ProfileIssue> Issues { get; init; } = [];
    public bool HasErrors => Issues.Any(i => i.IsError);
}

public static class ProfileImport
{
    /// <summary>The profile's own JSON format. A newer major version is refused; unparseable JSON is one error, not an empty profile.</summary>
    /// <summary>
    /// The security officers and the anchor code are not profile data: they live in their own store and change only through the officer flows. A profile
    /// file that carries them (hand-edited, or from an older build) is imported without them, with this warning; the caller records it in the audit.
    /// </summary>
    public const string OfficerEntriesIgnored = "lista ofițerilor de securitate și codul de ancorare nu se importă din profil; intrările din fișier au fost ignorate (ofițerii se înregistrează doar din pagina de control)";

    private static bool CarriesOfficerEntries(string json)
    {
        try
        {
            using var d = System.Text.Json.JsonDocument.Parse(json);
            return d.RootElement.ValueKind == System.Text.Json.JsonValueKind.Object &&
                   d.RootElement.EnumerateObject().Any(x => x.Name.Equals("securityOfficers", StringComparison.OrdinalIgnoreCase) || x.Name.Equals("lastAnchorCode", StringComparison.OrdinalIgnoreCase));
        }
        catch (System.Text.Json.JsonException) { return false; }
    }

    public static ProfileImportResult FromJson(string json)
    {
        ProcedureProfile? p;
        try { p = JsonSerializer.Deserialize<ProcedureProfile>(json, Json.Options); }
        catch (JsonException ex) { return Failed("Fișierul nu poate fi citit: " + ErrorText.Of(ex).TrimEnd('.')); }
        if (p is null) return Failed("JSON gol");
        if (SchemaVersions.Major(p.SchemaVersion) < 1 || SchemaVersions.Major(p.SchemaVersion) > 1)
            return Failed($"schema_version „{p.SchemaVersion}” nu este suportată (profil de procedură 1.x)");
        // Null lists in a hand-edited file are empty tables.
        p.WorkingHours ??= []; p.Holidays ??= []; p.Shifts ??= []; p.ApprovedAccounts ??= []; p.MaintenanceWindows ??= []; p.RotationProcedure ??= [];
        p.ApprovedSoftware ??= []; p.ExpectedPolicies ??= []; p.Zones ??= []; p.TransferChannels ??= []; p.NetworkDestinations ??= []; p.ClassifiedFolders ??= [];
        var issues = ProfileOps.Validate(p);
        if (CarriesOfficerEntries(json)) issues.Add(new ProfileIssue(null, 0, OfficerEntriesIgnored, IsError: false));
        int rows = ProfileTables.All.Sum(t => ProfileTables.Count(p, t));
        var bad = issues.Where(i => i.IsError && i.Line > 0).Select(i => (i.Table, i.Line)).Distinct().Count();
        return new ProfileImportResult { Profile = p, RowsAccepted = rows - bad, RowsRejected = bad, Issues = issues };

        static ProfileImportResult Failed(string msg) => new() { Issues = [new ProfileIssue(null, 0, msg)] };
    }

    /// <summary>
    /// CSV or tab-separated text (clipboard paste from Excel / a table) for ONE table, added to <paramref name="target"/>. A header row with the
    /// column names is optional (columns are then matched by name); without one the columns are positional. Valid rows are appended; every
    /// invalid row is listed with its line number and is NOT added.
    /// </summary>
    public static ProfileImportResult Text(ProcedureProfile target, ProfileTable table, string text, bool replace = false, Func<string, string>? label = null)
    {
        var issues = new List<ProfileIssue>();
        var lines = SplitRecords(text, out var delimiter);
        var cols = ProfileTables.Columns(table);
        var map = Enumerable.Range(0, cols.Count).ToArray();   // column i of the table <- field map[i] of the line
        int first = 0;
        if (lines.Count > 0)
        {
            var header = lines[0].Fields;
            var byName = cols.Select(c => header.FindIndex(h => LogAnalyzer.Dfir.Registers.RegisterImport.IsColumn(h, c, label))).ToArray();
            if (byName.Count(i => i >= 0) >= Math.Max(1, cols.Count / 2) && byName[0] >= 0 || byName.Count(i => i >= 0) == cols.Count) { map = byName; first = 1; }
        }
        var accepted = new List<string[]>();
        var existing = replace ? [] : ProfileTables.Cells(target, table);
        var zones = target.Zones.Select(z => z.Name.Trim()).ToList();
        if (table == ProfileTable.Zones) zones = [];
        int rejected = 0;
        int named = first == 1 ? lines[0].Fields.Count : int.MaxValue;
        var added = new List<Record>();
        for (int i = first; i < lines.Count; i++)
        {
            var (lineNo, f, _) = lines[i];
            if (f.All(string.IsNullOrWhiteSpace)) continue;
            if (WhyMisread(lines[i], named, map[0], delimiter) is { } misread)
            {
                issues.Add(new ProfileIssue(table, lineNo, misread));
                rejected++; continue;
            }
            if (f.Any(LogAnalyzer.Dfir.Registers.RegisterText.Damaged))
            {
                issues.Add(new ProfileIssue(table, lineNo, LogAnalyzer.Dfir.Registers.RegisterText.DamagedRow));
                rejected++; continue;
            }
            var cells = map.Select(ix => ix >= 0 && ix < f.Count ? f[ix].Trim() : "").ToArray();
            if (table is ProfileTable.Holidays or ProfileTable.MaintenanceWindows) { int at = table == ProfileTable.Holidays ? 0 : 1; cells[at] = ProfileTables.NormalizeDate(cells[at]); }
            if (f.Count > cols.Count && map.SequenceEqual(Enumerable.Range(0, cols.Count)))
                issues.Add(new ProfileIssue(table, lineNo, $"{f.Count} câmpuri în loc de {cols.Count}; câmpurile în plus ({string.Join(" | ", f.Skip(cols.Count))}) nu sunt folosite", false));
            // Validate against the zones known so far (the zones table may be pasted first, in another call).
            var problems = ProfileTables.ValidateRow(table, cells, table == ProfileTable.Zones ? null : zones);
            if (problems.Any(x => x.IsError))
            {
                rejected++;
                foreach (var (msg, err) in problems) issues.Add(new ProfileIssue(table, lineNo, msg, err));
                continue;
            }
            foreach (var (msg, err) in problems) issues.Add(new ProfileIssue(table, lineNo, msg, err));
            accepted.Add(cells);
            added.Add(lines[i]);
        }
        if (first == 1 && Uneven(added, lines[0].Fields) is { } uneven) issues.Add(new ProfileIssue(table, 0, uneven, false));
        ProfileTables.SetCells(target, table, existing.Concat(accepted));
        return new ProfileImportResult { Profile = target, RowsAccepted = accepted.Count, RowsRejected = rejected, Issues = issues };
    }

    // ---- minimal RFC 4180 reader (quotes, embedded delimiters / newlines); delimiter = tab, semicolon or comma, whichever the header line uses ----

    /// <param name="OpenQuote">A value began with „"” and does not end with one: the mark is kept as a character, so that the next lines stay lines.</param>
    internal sealed record Record(int Line, List<string> Fields, bool OpenQuote = false);

    /// <summary>
    /// Why a line cannot be trusted to be one row with its values in their places; null when it can. A value that holds the delimiter without quotation marks moves the ones after it: with the
    /// columns named in the first line (<paramref name="named"/> of them), one more value than names shows it.
    /// </summary>
    internal static string? WhyMisread(Record r, int named, int identity, char delimiter)
    {
        const string LeftOut = "; rândul nu a fost adăugat";
        if (r.OpenQuote) return "o ghilimea (\") deschisă la începutul unei valori nu este închisă la sfârșitul ei" + LeftOut + ". Scoateți ghilimeaua sau închideți-o";
        if (identity >= 0 && identity < r.Fields.Count && r.Fields[identity].Trim().Contains('\n'))
            return $"prima valoare se întinde pe mai multe linii, până la linia {LastLine(r)}: o ghilimea (\") nu este la locul ei{LeftOut}, nici cele cuprinse în el";
        // in any other column the value can be a note on more lines; with the delimiter in it, it can be the next rows of the file, whose accounts would go to this one
        if (r.Fields.Any(x => x.Contains('\n') && x.Contains(delimiter)))
            return $"o valoare se întinde pe mai multe linii, până la linia {LastLine(r)}, și cuprinde separatorul: poate cuprinde rândurile următoare, din cauza unei ghilimele (\") care nu este la locul ei{LeftOut}, nici cele cuprinse în el. Scoateți ghilimeaua sau scrieți valoarea pe o singură linie";
        if (r.Fields.Skip(named).Any(x => !string.IsNullOrWhiteSpace(x)))
            return $"{r.Fields.Count} valori, dar antetul are {LogAnalyzer.Dfir.Language.RoText.CountFem(named, "coloană", "coloane")}: probabil o valoare cuprinde separatorul și nu este între ghilimele{LeftOut}";
        return null;
    }

    private static int LastLine(Record r) => r.Line + r.Fields.Sum(x => x.Count(c => c == '\n'));

    /// <summary>
    /// The added rows that do not have one value for each column named in the first line; null when all do. Excel itself leaves out or adds empty values at the end of a line, so such a row is
    /// not refused, but an unquoted delimiter that moved the values looks the same („Popescu; Ion;ion;”): the lines are named, so that somebody looks at them.
    /// </summary>
    internal static string? Uneven(IReadOnlyList<Record> added, List<string> header)
    {
        const int Shown = 20;
        int columns = header.FindLastIndex(h => !string.IsNullOrWhiteSpace(h)) + 1;
        var rows = added.Where(r => r.Fields.Count > header.Count || r.Fields.Count < columns).ToList();
        if (rows.Count == 0) return null;
        return $"antetul are {RoText.CountFem(columns, "coloană", "coloane")}, dar {RoText.Count(rows.Count, "rând adăugat are", "rânduri adăugate au")} alt număr de valori: " +
               string.Join(", ", rows.Take(Shown).Select(r => $"linia {r.Line} ({RoText.CountFem(r.Fields.Count, "valoare", "valori")})")) + (rows.Count > Shown ? $" și încă {RoText.Number(rows.Count - Shown)}" : "") +
               ". Verificați dacă fiecare valoare a intrat în coloana ei";
    }

    /// <summary>The quotation mark that ends the value opened at <paramref name="open"/> stands right before a delimiter, the end of the line or of the text; -1 when there is none.</summary>
    private static int ClosingQuote(string text, int open, char delimiter)
    {
        for (int k = open + 1; k < text.Length; k++)
        {
            if (text[k] != '"') continue;
            if (k + 1 < text.Length && text[k + 1] == '"') { k++; continue; }
            return k + 1 == text.Length || text[k + 1] == delimiter || text[k + 1] is '\r' or '\n' ? k : -1;
        }
        return -1;
    }

    internal static List<Record> SplitRecords(string text, out char delimiter)
    {
        text = text.TrimStart('﻿');
        var firstLine = text.Split('\n', 2)[0];
        delimiter = firstLine.Contains('\t') ? '\t' : firstLine.Contains(';') && !firstLine.Contains(',') ? ';' : ',';
        char between = delimiter;
        var records = new List<Record>();
        var fields = new List<string>();
        var sb = new StringBuilder();
        bool quoted = false, any = false, open = false;
        int line = 1, recordLine = 1;
        void EndField() { fields.Add(sb.ToString()); sb.Clear(); any = true; }
        void EndRecord() { if (any || sb.Length > 0) { EndField(); records.Add(new Record(recordLine, fields, open)); } fields = []; any = open = false; recordLine = line; }
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (quoted)
            {
                if (c == '"' && i + 1 < text.Length && text[i + 1] == '"') { sb.Append('"'); i++; }
                else if (c == '"') quoted = false;
                else { sb.Append(c); if (c == '\n') line++; }
            }
            else if (c == '"' && sb.Length == 0)
            {
                if (ClosingQuote(text, i, between) >= 0) quoted = any = true;
                else { open = true; sb.Append(c); }
            }
            else if (c == delimiter) EndField();
            else if (c == '\r') { }
            else if (c == '\n') { line++; EndRecord(); }
            else sb.Append(c);
        }
        EndRecord();
        return records;
    }
}
