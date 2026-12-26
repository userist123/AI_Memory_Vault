using LogAnalyzer.Dfir.IO;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Parsing;

namespace LogAnalyzer.Dfir.Windows.Parsers;

/// <summary>
/// The driver inventory of Amcache.hve (Root\InventoryDriverBinary): one entry for each driver file Windows found, with its path, version, company, service and DriverId, which is „0000”
/// and the SHA-1 of the first 31 MB of the file, as FileId of the programs. An entry says the file was on the station; it does not say that the driver was loaded.
/// A hive without this key (older Windows) has no such inventory: nothing is said, as for a driver without a fingerprint.
/// </summary>
internal static class AmcacheDrivers
{
    internal const string Key = @"Root\InventoryDriverBinary";

    internal static void Read(RawRegistry reg, EvidenceItem item, IEventSink sink, ParseResult result, CancellationToken ct)
    {
        foreach (var k in reg.SubKeys(Key))
        {
            ct.ThrowIfCancellationRequested();
            string V(string n) => k.Value(n)?.AsText ?? "";
            var keyName = k.Path[(k.Path.LastIndexOf('\\') + 1)..];   // the path of the driver, written with „/”
            var path = keyName.Replace('/', '\\');
            var sha1 = V("DriverId") is { Length: 44 } id && id.StartsWith("0000", StringComparison.Ordinal) ? id[4..].ToUpperInvariant() : V("DriverId");
            var name = V("DriverName") is { Length: > 0 } n ? n : path[(path.LastIndexOf('\\') + 1)..];
            sink.Add(new TimelineEvent
            {
                Time = Hive.KeyTime(k),
                Source = "Amcache", EvidenceId = item.EvidenceId, Path = path, Process = name, Hash = sha1,
                Summary = $"Amcache: driverul {name} ({(V("DriverCompany") is { Length: > 0 } c ? c : "editor neînregistrat")}{(V("DriverVersion") is { Length: > 0 } v ? $", versiunea {v}" : "")}) este în inventarul de drivere, la {path}",
                TimeSemantics = "Amcache entry last written (≈ first seen / install)",
                TemporalType = TemporalType.Historical, Classification = Classification.Direct, Confidence = Confidence.Medium,
                Locator = $@"Amcache.hve\{Key}\{keyName}",
                Fields =
                {
                    ["SHA1"] = sha1, ["Publisher"] = V("DriverCompany"), ["Version"] = V("DriverVersion"), ["ProductName"] = V("Product"), ["ServiceName"] = V("Service"),
                },
            });
            result.Records++;
        }
    }
}
