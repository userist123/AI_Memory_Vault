using System.Text.Json;
using LogAnalyzer.Dfir.Auth;
using LogAnalyzer.Dfir.Case;
using LogAnalyzer.Dfir.IO;
using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.Profile;

namespace LogAnalyzer.Dfir.Registers;

/// <summary>Result of an import / paste / load: what was accepted and every problem found, per line. Nothing is dropped silently.</summary>
public sealed class RegisterImportResult<T> where T : class, IRegisterData
{
    public T? Register { get; init; }
    public int RowsAccepted { get; init; }
    public int RowsRejected { get; init; }
    public List<RegisterIssue> Issues { get; init; } = [];
    public bool HasErrors => Issues.Any(i => i.IsError);
    /// <summary>True when the person was asked about a column that would be lost and said no: the target is unchanged.</summary>
    public bool GivenUp { get; init; }
}

public static class RegisterImport
{
    /// <summary>The register's own JSON format. A newer major version is refused; unparseable JSON is one error, not an empty register.</summary>
    public static RegisterImportResult<T> FromJson<T>(string json) where T : class, IRegisterData, new()
    {
        var title = new T().Title;
        T? r;
        try { r = JsonSerializer.Deserialize<T>(json, Json.Options); }
        catch (JsonException ex) { return Failed("Fișierul nu poate fi citit: " + ErrorText.Of(ex).TrimEnd('.')); }
        if (r is null) return Failed("JSON gol");
        if (SchemaVersions.Major(r.SchemaVersion) != 1) return Failed($"schema_version „{r.SchemaVersion}” nu este suportată (registru 1.x)");
        var issues = r.Validate();
        int rows = r.Cells().Count;
        int bad = issues.Where(i => i.IsError && i.Line > 0).Select(i => i.Line).Distinct().Count();
        return new RegisterImportResult<T> { Register = r, RowsAccepted = rows - bad, RowsRejected = bad, Issues = issues };

        RegisterImportResult<T> Failed(string msg) => new() { Issues = [new RegisterIssue(title, 0, msg)] };
    }

    /// <summary>
    /// CSV or tab-separated text (clipboard paste from Excel / a table), added to <paramref name="target"/>. A header row with the column names is optional
    /// (columns are then matched by name); without one the columns are positional. Valid rows are appended; every invalid row is listed with its line number
    /// and is NOT added.
    /// </summary>
    /// <param name="goOnWithout">Asked before any row is added when a column that was not recognised holds values and may be a date or a clearance; false = nothing is added.</param>
    public static RegisterImportResult<T> Text<T>(T target, string text, bool replace = false, Func<string, string>? label = null,
                                                  Func<IReadOnlyList<string>, bool>? goOnWithout = null) where T : class, IRegisterData
    {
        var issues = new List<RegisterIssue>();
        var lines = ProfileImport.SplitRecords(text, out var delimiter);
        var cols = target.Columns;
        var map = Enumerable.Range(0, cols.Count).ToArray();
        int first = 0;
        if (lines.Count > 0)
        {
            var header = lines[0].Fields;
            var byName = cols.Select(c => header.FindIndex(h => IsColumn(h, c, label))).ToArray();
            // two names of columns in one line are a header: read as positions, its rows would land in the wrong columns
            if (byName.Count(i => i >= 0) >= Math.Max(1, cols.Count / 2) && byName[0] >= 0 || byName.Count(i => i >= 0) == cols.Count || byName.Count(i => i >= 0) >= 2) { map = byName; first = 1; }
        }
        if (first == 1)
        {
            var header = lines[0].Fields;
            var lost = Enumerable.Range(0, header.Count).Where(i => !map.Contains(i))
                .Select(i => (Name: header[i].Trim(), Filled: lines.Skip(1).Any(l => i < l.Fields.Count && !string.IsNullOrWhiteSpace(l.Fields[i]) && !IsExample(l.Fields))))
                .Where(x => x.Name.Length > 0 || x.Filled).ToList();
            foreach (var x in lost)
                issues.Add(new RegisterIssue(target.Title, lines[0].Line, $"coloana „{x.Name}” nu a fost recunoscută și nu a fost citită", false));
            bool termMissing = Enumerable.Range(0, cols.Count).Any(c => map[c] < 0 && IsTerm(cols[c]));
            var risky = lost.Where(x => x.Filled && (termMissing || Key(x.Name) is var k && TermWords.Any(k.Contains))).Select(x => x.Name).ToList();
            if (risky.Count > 0 && goOnWithout?.Invoke(risky) == false)
                return new RegisterImportResult<T> { Register = target, Issues = issues, GivenUp = true };
        }
        var existing = replace ? [] : target.Cells();
        var accepted = new List<string[]>();
        int rejected = 0;
        int named = first == 1 ? lines[0].Fields.Count : int.MaxValue;
        var added = new List<ProfileImport.Record>();
        for (int i = first; i < lines.Count; i++)
        {
            var (lineNo, f, _) = lines[i];
            if (f.All(string.IsNullOrWhiteSpace)) continue;
            if (IsExample(f)) { issues.Add(new RegisterIssue(target.Title, lineNo, "rândul de exemplu din fișierul gol nu a fost importat", false)); continue; }
            if (ProfileImport.WhyMisread(lines[i], named, map[0], delimiter) is { } misread) { issues.Add(new RegisterIssue(target.Title, lineNo, misread)); rejected++; continue; }
            var cells = RegisterRules.NormalizeDates(cols, map.Select(ix => ix >= 0 && ix < f.Count ? f[ix].Trim() : "").ToArray());
            if (f.Count > cols.Count && map.SequenceEqual(Enumerable.Range(0, cols.Count)))
                issues.Add(new RegisterIssue(target.Title, lineNo, $"{f.Count} câmpuri în loc de {cols.Count}; câmpurile în plus ({string.Join(" | ", f.Skip(cols.Count))}) nu sunt folosite", false));
            if (f.Any(RegisterText.Damaged))
            {
                issues.Add(new RegisterIssue(target.Title, lineNo, RegisterText.DamagedRow));
                rejected++; continue;
            }
            var problems = target.ValidateRow(cells, existing.Concat(accepted).ToList());
            foreach (var (msg, err) in problems) issues.Add(new RegisterIssue(target.Title, lineNo, msg, err));
            if (problems.Any(x => x.IsError)) { rejected++; continue; }
            accepted.Add(cells);
            added.Add(lines[i]);
        }
        if (first == 1 && ProfileImport.Uneven(added, lines[0].Fields) is { } uneven) issues.Add(new RegisterIssue(target.Title, 0, uneven, false));
        if (rejected > 0) issues.Add(new RegisterIssue(target.Title, 0, "coloanele așteptate, în ordine (prima linie poate fi antetul cu aceste nume): " + string.Join(" · ", cols.Select(c => label?.Invoke(c) ?? c)), false));
        target.SetCells(existing.Concat(accepted));
        return new RegisterImportResult<T> { Register = target, RowsAccepted = accepted.Count, RowsRejected = rejected, Issues = issues };
    }

    /// <summary>The first cell of the example line of the empty file starts with this; such a line is never imported.</summary>
    public const string ExampleMark = "EXEMPLU:";

    private static bool IsExample(IReadOnlyList<string> fields) => fields.Count > 0 && fields[0].TrimStart().StartsWith(ExampleMark, StringComparison.OrdinalIgnoreCase);

    /// <summary>The empty file to fill in: the names of the columns as the table shows them and one example line that the import leaves out.</summary>
    public static string EmptyCsv(IRegisterData register, Func<string, string>? label = null)
    {
        var example = register.Columns.Select((c, i) => (i == 0 ? ExampleMark + " " : "") + (IsTerm(c) && c != "Clearance" ? "2026-01-31" : c switch
        {
            "Person" => "Ion Popescu", "Accounts" => "LAB-PC\\user", "Clearance" => "", _ => "",
        }));
        return string.Join(";", register.Columns.Select(c => label?.Invoke(c) ?? c)) + "\r\n" + string.Join(";", example) + "\r\n";
    }

    /// <summary>A column whose loss makes a term or a clearance disappear.</summary>
    private static bool IsTerm(string column) => column.Contains("Date", StringComparison.Ordinal) || column.Contains("Valid", StringComparison.Ordinal)
        || column is "Clearance" or "Classification" or "LastTraining" or "PledgeSigned";

    private static readonly string[] TermWords = ["DATA", "VALAB", "EXPIR", "AUTORIZ", "ABILIT", "NIVEL", "CLASIFIC", "INSTRUI", "ANGAJAMENT", "TERMEN"];

    /// <summary>The other names people give the columns (compared without case, diacritics and punctuation).</summary>
    private static readonly Dictionary<string, string[]> OtherNames = new()
    {
        ["Person"] = ["Nume", "Nume si prenume", "Numele si prenumele", "Persoana"],
        ["Accounts"] = ["Conturile", "Cont", "Conturi Windows"],
        ["Sids"] = ["Identificatorii de cont", "SID"],
        ["Clearance"] = ["Autorizare", "Autorizarea", "Autorizatia", "Abilitare", "Nivel de acces", "Nivel autorizare"],
        ["ClearanceValidFrom"] = ["Autorizare valabila de la", "Valabila de la", "Valabil de la", "Data emiterii", "Data acordarii"],
        ["ClearanceValidTo"] = ["Autorizare valabila pana la", "Valabila pana la", "Valabil pana la", "Data expirarii", "Data expirare", "Expira la", "Expira"],
        ["NeedToKnow"] = ["Nevoia de a cunoaste"],
        ["ZonesAllowed"] = ["Zone"],
        ["LastTraining"] = ["Data ultimei instruiri", "Instruire"],
        ["PledgeSigned"] = ["Angajament", "Angajament de confidentialitate"],
        ["ValidFrom"] = ["Valabila de la"],
        ["ValidTo"] = ["Valabila pana la", "Data expirarii", "Data expirare", "Expira la", "Expira"],
        ["Serial"] = ["Serie", "Seria"],
    };

    private static string Key(string s) => new(s.Normalize(System.Text.NormalizationForm.FormD)
        .Where(char.IsLetterOrDigit).Select(char.ToUpperInvariant).ToArray());

    /// <summary>A header cell names a column by its internal name, by the name the table shows or by one of the usual other names.</summary>
    internal static bool IsColumn(string header, string column, Func<string, string>? label)
    {
        var key = Key(header);
        return key == Key(column) || label is not null && key == Key(label(column)) || OtherNames.TryGetValue(column, out var names) && names.Any(n => key == Key(n));
    }
}

/// <summary>One line of the register audit: who changed which register, when, from what to what.</summary>
public sealed record RegisterAuditEntry(string Register, string Action, string Who, string WhoSource, DateTimeOffset WhenUtc,
    string BeforeSha256, string AfterSha256, List<string[]> Before, List<string[]> After);

/// <summary>
/// Reads and writes a register file (data the operator entered; never applied to the system) and keeps an append-only, hash-chained register audit
/// (<c>register_audit.jsonl</c>, the same <see cref="HashChain"/> as the case custody) next to it.
/// </summary>
public static class RegisterStore
{
    public const string AuditFileName = "register_audit.jsonl";
    /// <summary>Used only when nobody is signed in and authentication is not required (tests, tools); the application always signs in first (decision 33).</summary>
    public const string WhoSourceNote = "cont de sistem de operare; autentificarea în aplicație nu este activă în acest context";

    /// <summary>%PROGRAMDATA%\LogAnalyzer\registers</summary>
    public static string DefaultDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "LogAnalyzer", "registers");
    public static string DefaultPath<T>() where T : IRegisterData, new() => Path.Combine(DefaultDir, new T().FileName);
    public static string AuditPathFor(string registerPath) => Path.Combine(Path.GetDirectoryName(Path.GetFullPath(registerPath))!, AuditFileName);
    public static ChainVerification VerifyAudit(string registerPath) => new HashChain(AuditPathFor(registerPath)).Verify();

    /// <summary>A missing file is "no register" (null, no issues); an unreadable or invalid one is reported, never treated as an empty register.</summary>
    public static RegisterImportResult<T> Load<T>(string? path = null) where T : class, IRegisterData, new()
    {
        path ??= DefaultPath<T>();
        try { return RegisterImport.FromJson<T>(File.ReadAllText(path)); }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return new RegisterImportResult<T>(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { return new RegisterImportResult<T> { Issues = [new RegisterIssue(new T().Title, 0, $"registrul nu poate fi citit: {ErrorText.Of(ex).TrimEnd('.')}")] }; }
    }

    /// <summary>
    /// Validates and writes. If any row is invalid nothing is written (and nothing is audited) and every error is returned. A change goes to the audit chain
    /// with who/when/before/after; saving an unchanged register adds no audit line. <paramref name="sha256"/> is the SHA-256 of the file.
    /// </summary>
    public static List<RegisterIssue> Save<T>(T register, string? path, out string sha256, string? who = null, string action = "save", string? writerSchema = null) where T : class, IRegisterData, new()
    {
        sha256 = "";
        if (!OperatorIdentity.MayEditAdministration) return [new RegisterIssue(register.Title, 0, OperatorIdentity.AdministratorOnlyMessage)];
        var issues = register.Validate();
        issues.AddRange(register.Cells().Select((r, i) => (Row: r, Line: i + 1)).Where(x => x.Row.Any(RegisterText.Damaged))
            .Select(x => new RegisterIssue(register.Title, x.Line, "rândul are caractere care nu au putut fi citite („\uFFFD”); scrieți-l din nou")));
        if (issues.Any(i => i.IsError)) return issues;
        path ??= DefaultPath<T>();
        var before = File.Exists(path) ? Load<T>(path).Register?.Cells() ?? [] : [];
        var beforeSha = File.Exists(path) ? Hashing.Sha256File(path) : "";
        var after = register.Cells();
        if (beforeSha.Length > 0 && SameCells(before, after)) { sha256 = beforeSha; return issues; }
        writerSchema ??= SchemaWrittenBy(typeof(T));
        if (File.Exists(path) && StoredSchema(path) is { } stored && IsNewer(stored, writerSchema))
            return [new RegisterIssue(register.Title, 0, $"Registrul a fost salvat de o versiune mai nouă a aplicației (schema {stored}); nu se suprascrie, ca să nu se piardă coloane.")];
        register.SchemaVersion = writerSchema;
        register.UpdatedUtc = DateTimeOffset.UtcNow;
        Json.Write(path, register);
        sha256 = Hashing.Sha256File(path);
        new HashChain(AuditPathFor(path)).Append(new RegisterAuditEntry(register.Kind, action, who ?? OperatorIdentity.WhoDomainQualified, OperatorIdentity.WhoSource,
            DateTimeOffset.UtcNow, beforeSha, sha256, before, after));
        return issues;
    }

    /// <summary>The schema version this build writes for a register type (1.1 users register: training and pledge columns; the others 1.0).</summary>
    public static string SchemaWrittenBy(Type registerType) => registerType == typeof(UsersRegister) ? UsersRegister.CurrentSchemaVersion : "1.0";

    private static string? StoredSchema(string path)
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            return doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("schema_version", out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>Review r2: a newer MAJOR (e.g. "2.0" against "1.1") is newer too; Load refuses it and would show an empty register that a save then overwrote.</summary>
    private static bool IsNewer(string stored, string writer)
    {
        int sm = LogAnalyzer.Dfir.IO.SchemaVersions.Major(stored), wm = LogAnalyzer.Dfir.IO.SchemaVersions.Major(writer);
        return sm > wm || (sm == wm && Minor(stored) > Minor(writer));
    }

    private static int Minor(string version) => version.Split('.') is { Length: > 1 } p && int.TryParse(p[1], out var m) ? m : 0;

    private static bool SameCells(List<string[]> a, List<string[]> b) => a.Count == b.Count && a.Zip(b).All(p => p.First.SequenceEqual(p.Second, StringComparer.Ordinal));
}
