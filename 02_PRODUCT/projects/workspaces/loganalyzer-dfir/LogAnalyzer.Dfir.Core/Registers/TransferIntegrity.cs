using System.Text;
using System.Text.Json;
using LogAnalyzer.Dfir.Case;
using LogAnalyzer.Dfir.IO;

namespace LogAnalyzer.Dfir.Registers;

/// <summary>Whether the transfer register file is the one the application wrote: its SHA-256 against the sealed audit of the registers.</summary>
public sealed record TransferIntegrity(bool Confirmed, string Sha256, string Text)
{
    /// <summary>
    /// Only the entries that WRITE the transfer register count (a content verification records the hash of whatever file it found, so it confirms nothing). Every
    /// writing entry must start from the file the previous one left: a change made outside and followed by a normal entry stays visible. Never throws.
    /// </summary>
    public static TransferIntegrity Check(string registerPath)
    {
        static TransferIntegrity Bad(string sha, string why) => new(false, sha, "ATENȚIE: registrul de transferuri NU este confirmat de jurnalul de audit: " + why + " Nu îl semnați înainte de a lămuri diferența.");
        try
        {
            bool exists = File.Exists(registerPath);
            var sha = exists ? Hashing.Sha256File(registerPath) : "";
            var auditPath = RegisterStore.AuditPathFor(registerPath);
            var (content, verification) = new HashChain(auditPath).ReadVerified();
            var writes = new List<RegisterAuditEntry>();
            foreach (var line in Encoding.UTF8.GetString(content).Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                RegisterAuditEntry? e;
                try { e = JsonSerializer.Deserialize<RegisterAuditEntry>(line, Json.Line); }
                catch (JsonException) { continue; }   // a damaged line is reported by the chain verification
                if (e is { Register: "transfers" } && e.Action != "transfer.verify") writes.Add(e);
            }
            if (!exists && writes.Count == 0) return new(true, "", "Registrul de transferuri nu are încă nicio înregistrare.");
            if (!exists) return Bad("", "fișierul registrului lipsește, deși jurnalul arată că a fost scris.");
            if (writes.Count == 0) return Bad(sha, "jurnalul nu are nicio înregistrare a acestui fișier (scris în afara aplicației).");
            if (verification.Status != ChainStatus.Valid) return Bad(sha, "lanțul jurnalului nu este valid (" + verification.Message + ").");
            if (!string.Equals(writes[^1].AfterSha256, sha, StringComparison.OrdinalIgnoreCase)) return Bad(sha, "fișierul a fost modificat în afara aplicației (SHA-256 diferit de ultima înregistrare din jurnal).");
            var previous = "";
            foreach (var w in writes)
            {
                if (!string.Equals(w.BeforeSha256, previous, StringComparison.OrdinalIgnoreCase))
                    return Bad(sha, $"fișierul a fost modificat în afara aplicației înainte de înregistrarea din {Language.StationClock.Romanian(w.WhenUtc, "dd.MM.yyyy HH:mm")}, ora României.");
                previous = w.AfterSha256;
            }
            return new(true, sha, "SHA-256 al fișierului coincide cu ultima intrare din jurnalul de audit al registrelor; lanțul jurnalului este valid.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Bad("", "fișierul sau jurnalul nu a putut fi citit (" + LogAnalyzer.Dfir.Language.ErrorText.Of(ex) + ").");
        }
    }
}
