using System.Reflection;
using LogAnalyzer.Dfir.Auth;
using LogAnalyzer.Dfir.Case;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Parsing;
using LogAnalyzer.Dfir.Registers;
using LogAnalyzer.Dfir.Windows.Acquisition;
using LogAnalyzer.Dfir.Windows.Investigation;
using LogAnalyzer.Dfir.Windows.Parsers;
using S = LogAnalyzer.Dfir.Tests.Demo.DemoStory;

namespace LogAnalyzer.Dfir.Tests.Demo;

/// <summary>The finished demonstration case: the real pipeline over the synthetic evidence plus the synthetic event logs.</summary>
internal static class DemoCase
{
    public const string CaseId = "DEMONSTRATIE-STATIE-DEMO-20261112";
    public const string Zone = "GTB Standard Time";

    public static CaseScope Scope => new()
    {
        Purpose = S.Marking + ": control al stației după conectarea unui stick de memorie necunoscut",
        PeriodFromUtc = new DateTimeOffset(S.Utc(10, 0, 0)), PeriodToUtc = new DateTimeOffset(S.CaseEnd),
        SystemsInScope = [S.Station + " (" + S.Marking + ")"], Approver = S.Marking,
        LegalBasis = LegalBasis.Control, Network = NetworkCategory.AirGappedNetwork, Classification = ClassificationLevel.Unclassified,   // synthetic data carry no classification level
    };

    internal static ParserRegistry Registry()
    {
        // the registry does not expose its parsers: the shipped list is taken as it is, plus the parser of the synthetic events
        var field = typeof(ParserRegistry).GetField("_parsers", BindingFlags.NonPublic | BindingFlags.Instance)!;
        var shipped = (IReadOnlyList<IEvidenceParser>)field.GetValue(WindowsParsers.Registry)!;
        return new ParserRegistry([.. shipped, new DemoEventParser()]);
    }

    public const string Operator = "Operator demonstrativ";

    /// <summary>
    /// Signs the demonstration operator in the way the application does (first-run administrator, then password), so custody and audit show a named person and
    /// never the account of the build machine. The account store is made in <paramref name="folder"/> and removed on dispose.
    /// </summary>
    public static IDisposable SignedIn(string folder)
    {
        var store = Path.Combine(folder, "autentificare-demonstrativa");
        var auth = new AuthService(store);
        const string password = "Parola-numai-pentru-demonstratie-2026!";
        var created = auth.CreatePrimaryAdmin(Operator, Operator, password);
        var signIn = auth.SignInWithPassword(Operator, password, acknowledgeUnprotectedStore: true);
        if (!created.Ok || signIn.Session is null) throw new InvalidOperationException("Operatorul demonstrativ nu a putut fi autentificat: " + signIn.Reason);
        var scope = OperatorIdentity.Scope(signIn.Session, authenticationRequired: true);
        return new SignOut(scope, store);
    }

    private sealed class SignOut(IDisposable scope, string store) : IDisposable
    {
        public void Dispose()
        {
            scope.Dispose();
            foreach (var f in Directory.EnumerateFiles(store, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
            Directory.Delete(store, true);
        }
    }

    /// <summary>
    /// What the import does, with one difference: the case records where the file lies inside the package, never the folder of the computer that made the
    /// package (custody, notes and titles would otherwise show it to a buyer).
    /// </summary>
    private static void Register(CaseWorkspace ws, string file, string packagePath, string source, string type, string notes)
    {
        var stored = Path.Combine(ws.RawDir(source), Path.GetFileName(file));
        File.Copy(file, stored);
        File.SetLastWriteTimeUtc(stored, File.GetLastWriteTimeUtc(file));
        ws.RegisterStored(stored, packagePath, source, type, TemporalType.Historical, "Import", DfirInfo.ApplicationVersion, action: "imported",
            notes: notes + "Importat de operator din: " + packagePath, timezone: Zone);
    }

    /// <summary>Writes <c>folder/probe</c> (what the application imports) and <c>folder/caz/&lt;id&gt;</c> (the finished case).</summary>
    public static InvestigationResult Write(string folder)
    {
        var evidence = Path.Combine(folder, "probe");
        DemoEvidence.Write(evidence);
        var created = new DateTimeOffset(S.CaseEnd);
        var ws = CaseWorkspace.Create(Path.Combine(folder, "caz", CaseId), new CaseInfo
        {
            CaseId = CaseId, Name = S.Marking + " — stick necunoscut pe " + S.Station, Host = S.Station, User = S.User, CreatedAtUtc = created,
            Investigator = S.Marking, Os = S.Marking, Architecture = "X64", Timezone = Zone, CollectionMode = "investigation", Scope = Scope,
        });
        ws.SetCollectionContext(new CollectionContext(S.Marking, S.Station, S.Station, ""));
        foreach (var file in Directory.GetFiles(evidence, "*", SearchOption.AllDirectories).OrderBy(f => f, StringComparer.Ordinal))
        {
            var type = InvestigationPipeline.ImportType(file);
            Register(ws, file, "probe/" + Path.GetRelativePath(evidence, file).Replace('\\', '/'), "Import:" + type, type, notes: "");
        }
        var events = Path.Combine(folder, "evenimente-date-sintetice");
        Directory.CreateDirectory(events);
        foreach (var (name, bytes) in DemoEvents.Files())
        {
            var path = Path.Combine(events, name);
            File.WriteAllBytes(path, bytes);
            Register(ws, path, "evenimente-date-sintetice/" + name, "DATE SINTETICE", DemoEvents.SourceType, S.Marking + ". ");
        }
        // empty registers: the media register page is switched off in the application, so the case shows only what a buyer can reproduce
        var result = new InvestigationPipeline(Registry()).Run(ws, CollectionProfile.Standard, collect: false,
            mediaRegister: new MediaRegister(), usersRegister: new UsersRegister(), systemZone: Zone);
        Directory.Delete(events, true);   // the case holds its own copies
        return result;
    }
}
