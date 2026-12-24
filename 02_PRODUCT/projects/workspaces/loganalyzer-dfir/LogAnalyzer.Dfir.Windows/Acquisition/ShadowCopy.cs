using LogAnalyzer.Dfir.Case;
using LogAnalyzer.Dfir.Language;

namespace LogAnalyzer.Dfir.Windows.Acquisition;

/// <summary>
/// What the collectors that read their files from one shadow copy share. The copy is written in the log of the case when it is made and when it is deleted: also when the collection is stopped in between,
/// or Windows refuses the deletion, the case and the footprint of the analysis (<see cref="AnalysisFootprint"/>) say that it was made and whether it may have stayed.
/// </summary>
internal static class ShadowCopyFiles
{
    public static (string Id, string Device) Create(WindowsSearchIndexCollector.ISnapshot snapshot, string volume, string collector, CaseWorkspace ws, CollectorOutcome o)
    {
        var (id, device) = snapshot.Create(volume);
        o.Commands.Add($"Win32_ShadowCopy.Create(Volume={volume}, Context=ClientAccessible) -> {id} {device}");
        Log(ws, AnalysisFootprint.ShadowCreated, collector, id);
        return (id, device);
    }

    public static bool Delete(WindowsSearchIndexCollector.ISnapshot snapshot, string id, string collector, CaseWorkspace ws, CollectorOutcome o)
    {
        try { snapshot.Delete(id); }
        catch (Exception ex)
        {
            o.Errors.Add($"copia de umbră {id} nu a putut fi ștearsă ({ErrorText.Of(ex).TrimEnd('.')}); ștergeți-o manual (vssadmin delete shadows /shadow={id})");
            Log(ws, AnalysisFootprint.ShadowLeft, collector, id);
            return false;
        }
        o.Commands.Add($"Win32_ShadowCopy {id}: șters");
        Log(ws, AnalysisFootprint.ShadowDeleted, collector, id);
        return true;
    }

    /// <summary>The shadow copy exists whatever happens to the log: a log that cannot be written must not leave it on the station.</summary>
    private static void Log(CaseWorkspace ws, string action, string collector, string id)
    {
        try { ws.Audit(action, $"{collector} {id}"); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>A link leads out of the shadow copy: to the live disk, or to another computer.</summary>
    public static bool IsLink(string path) => File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint);
    public const string LinkRefused = "este o legătură (reparse point), nu este urmată";

    /// <summary>Copies at most <paramref name="max"/> bytes; null on success, else why not (the partial copy is removed). A link is not followed.</summary>
    public static string? CopyCapped(string source, string dest, long max, CancellationToken ct)
    {
        try
        {
            if (IsLink(source)) return LinkRefused;
            bool tooBig;
            using (var src = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var dst = new FileStream(dest, FileMode.CreateNew, FileAccess.Write))
            {
                var buf = new byte[1 << 20]; long total = 0; int n;
                while ((n = src.Read(buf, 0, (int)Math.Min(buf.Length, max + 1 - total))) > 0) { ct.ThrowIfCancellationRequested(); dst.Write(buf, 0, n); total += n; if (total > max) break; }
                tooBig = total > max;
            }
            if (tooBig) { File.Delete(dest); return $"peste plafonul de {RoText.Count(max, "octet", "octeți")} în copia de umbră; necopiat"; }
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            try { if (File.Exists(dest)) File.Delete(dest); } catch (IOException) { }
            return $"nu a putut fi copiat din copia de umbră ({ErrorText.Of(ex).TrimEnd('.')})";
        }
    }
}

/// <summary>Creates, counts and deletes Volume Shadow Copies through WMI Win32_ShadowCopy (ClientAccessible). Shared by the collectors that read from one shadow copy.</summary>
internal sealed class WmiShadowCopy : WindowsSearchIndexCollector.ISnapshot
{
    public (string Id, string DeviceObject) Create(string volumeRoot)
    {
        using var cls = new System.Management.ManagementClass(@"\\.\root\cimv2", "Win32_ShadowCopy", null);
        using var args = cls.GetMethodParameters("Create");
        args["Volume"] = volumeRoot; args["Context"] = "ClientAccessible";
        using var res = cls.InvokeMethod("Create", args, null);
        var rc = Convert.ToUInt32(res["ReturnValue"]);
        if (rc != 0) throw new InvalidOperationException($"Win32_ShadowCopy.Create a întors {rc}");
        var id = (string)res["ShadowID"];
        try
        {
            using var s = new System.Management.ManagementObjectSearcher(@"\\.\root\cimv2", $"SELECT DeviceObject FROM Win32_ShadowCopy WHERE ID='{id.Replace("'", "")}'");
            using var col = s.Get();
            foreach (System.Management.ManagementObject m in col) using (m) if (m["DeviceObject"] is string dev && dev.Length > 0) return (id, dev);
        }
        catch (Exception) { TryDeleteOrphan(id); throw; }
        // created but not found: delete it here, the caller never learns its id (a ClientAccessible copy is persistent and would stay behind)
        var deleted = TryDeleteOrphan(id);
        throw new InvalidOperationException($"copia de umbră {id} a fost creată, dar nu poate fi găsită" + (deleted ? "; a fost ștearsă" : $"; ștergeți-o manual (vssadmin delete shadows /shadow={id})"));
    }

    public void Delete(string id)
    {
        using var s = new System.Management.ManagementObjectSearcher(@"\\.\root\cimv2", $"SELECT * FROM Win32_ShadowCopy WHERE ID='{id.Replace("'", "")}'");
        using var col = s.Get();
        foreach (System.Management.ManagementObject m in col) using (m) m.Delete();
    }

    private bool TryDeleteOrphan(string id)
    {
        try { Delete(id); return true; } catch (Exception) { return false; }
    }

    /// <summary>Number of shadow copies of the station right now (before / after a collection, to prove that the collector left none behind).</summary>
    public static int Count()
    {
        using var s = new System.Management.ManagementObjectSearcher(@"\\.\root\cimv2", "SELECT ID FROM Win32_ShadowCopy");
        using var col = s.Get();
        int n = 0;
        foreach (System.Management.ManagementBaseObject m in col) using (m) n++;
        return n;
    }
}
