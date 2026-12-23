namespace LogAnalyzer.Dfir.Model;

/// <summary>
/// How an item entered the case. The method alone does not say it: in a case of an earlier build a collector too wrote „imported” for what it had copied itself from the station, and the files of a
/// package that the application's script collected on another station are „imported” as well.
/// </summary>
public static class EvidenceEntry
{
    /// <summary>The collector written for a file that somebody chose, and for the files of a package of another station.</summary>
    public const string Import = "Import", RemotePackage = "LogAnalyzer remote package";

    /// <summary>A file that somebody copied into the case: what happened to it before is not known to the case.</summary>
    public static bool IsBrought(this EvidenceItem e) => e.AcquisitionMethod == "imported" && e.Collector == Import;

    /// <summary>A file of a package collected on another station, or its manifest.</summary>
    public static bool IsFromPackage(this EvidenceItem e) => e.AcquisitionMethod == "imported" && e.Collector == RemotePackage;

    /// <summary>Copied by the application itself from the station it runs on.</summary>
    public static bool IsCollectedHere(this EvidenceItem e) => e.AcquisitionMethod is "acquired" or "imported" && !e.IsBrought() && !e.IsFromPackage();
}
