using System;
using System.Collections.Generic;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace LogAnalyzer.Core.Services
{
    public class SanitizationCertificateData
    {
        public string CertificateId { get; set; } = $"SAN-RAP-{DateTime.UtcNow:yyyyMMdd}-{Guid.NewGuid():N}".Substring(0, 24).ToUpperInvariant();
        /// <summary>What was done, not a compliance claim: a file-level overwrite does not certify the device (SSD wear-leveling, copies elsewhere).</summary>
        public string StandardCompliance { get; set; } = "Suprascriere la nivel de fișier după metoda NIST SP 800-88r2 Clear — NU certifică dispozitivul fizic";
        public string DeviceVendor { get; set; } = string.Empty;
        public string DeviceModel { get; set; } = string.Empty;
        public string HardwareSerialNumber { get; set; } = string.Empty; // P16
        public long DeviceCapacityBytes { get; set; }
        public string SanitizationMethodName { get; set; } = string.Empty;
        public int TotalPasses { get; set; }
        public string PreSanitizationSha256 { get; set; } = string.Empty;
        public string PostSanitizationSha256 { get; set; } = string.Empty;
        public string PrimaryOperator { get; set; } = string.Empty;
        public string VerifierOperator { get; set; } = string.Empty; // 4-Eyes
        public string SystemHostId { get; set; } = Environment.MachineName;
        public DateTime TimestampUtc { get; set; }
        public string TamperEvidentAuditHash { get; set; } = string.Empty;
        /// <summary>True only when the engine read every byte back as 0x00 (<see cref="SanitizationResult.ReadBackVerified"/>).</summary>
        public bool IsVerifiedZeroized { get; set; }
        /// <summary>True when the read-back found non-zero data: the wipe FAILED, which is stronger than "not verified".</summary>
        public bool ReadBackFoundData { get; set; }

        /// <summary>Result line of the certificate: CONFIRMED, FAILED (data found) or NOT CONFIRMED.</summary>
        public string ZeroizationText => IsVerifiedZeroized ? "CONFIRMATĂ prin citire (fișierul conține doar 0x00)"
            : ReadBackFoundData ? "EȘUATĂ: citirea de verificare a găsit date nenule" : "NECONFIRMATĂ";

        /// <summary>
        /// Certificate from a real run. Fields the application cannot know (device serial, second operator) stay empty and are
        /// printed as NEDECLARAT; the audit hash is SHA-256 over the certificate's own fields, so any later edit shows.
        /// </summary>
        public static SanitizationCertificateData FromResult(SanitizationResult result, string targetPath, string primaryOperator)
        {
            var c = new SanitizationCertificateData
            {
                DeviceVendor = "Fișier",
                DeviceModel = System.IO.Path.GetFileName(targetPath),
                DeviceCapacityBytes = result.TotalBytesSanitized,
                SanitizationMethodName = result.Method.ToString(),
                TotalPasses = result.TotalPassesExecuted,
                PreSanitizationSha256 = result.PreSanitizationSha256,
                PostSanitizationSha256 = result.PostSanitizationSha256,
                PrimaryOperator = primaryOperator,
                TimestampUtc = result.CompletedAtUtc,
                IsVerifiedZeroized = result.Success && result.ReadBackVerified,
                ReadBackFoundData = result.ReadBackFoundData,
            };
            c.TamperEvidentAuditHash = c.ComputeAuditHash();
            return c;
        }

        public string ComputeAuditHash()
        {
            var canonical = string.Join("\n", CertificateId, StandardCompliance, DeviceVendor, DeviceModel, HardwareSerialNumber,
                DeviceCapacityBytes.ToString(CultureInfo.InvariantCulture), SanitizationMethodName, TotalPasses.ToString(CultureInfo.InvariantCulture),
                PreSanitizationSha256, PostSanitizationSha256, PrimaryOperator, VerifierOperator, SystemHostId,
                TimestampUtc.ToString("o", CultureInfo.InvariantCulture), IsVerifiedZeroized ? "1" : "0") + (ReadBackFoundData ? "\nREADBACK_FOUND_DATA" : "");
            return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical))).ToLowerInvariant();
        }

        public static string OrUndeclared(string value) => string.IsNullOrWhiteSpace(value) ? "NEDECLARAT" : value;
    }

    public class SanitizationCertificateGenerator
    {
        /// <summary>
        /// Raportul unei suprascrieri de fișier, ca text: ce s-a făcut și ce s-a recitit.
        /// </summary>
        public string GenerateTextCertificate(SanitizationCertificateData data)
        {
            if (data == null) throw new ArgumentNullException(nameof(data));

            var sb = new StringBuilder();
            sb.AppendLine("================================================================================");
            sb.AppendLine("                    Raport de suprascriere a datelor                            ");
            sb.AppendLine("   Referință metodologică: NIST SP 800-88r2 (conformitate neatestată aici)      ");
            sb.AppendLine("================================================================================");
            sb.AppendLine();
            sb.AppendLine($"  ID raport:                  {data.CertificateId}");
            sb.AppendLine($"  DATA ȘI ORA (UTC):          {data.TimestampUtc:yyyy-MM-dd HH:mm:ss} UTC");
            sb.AppendLine($"  METODĂ DE REFERINȚĂ:        {data.StandardCompliance}");
            sb.AppendLine();
            sb.AppendLine("--------------------------------------------------------------------------------");
            sb.AppendLine(" 1. CE S-A SUPRASCRIS");
            sb.AppendLine("--------------------------------------------------------------------------------");
            sb.AppendLine($"  Tip:                        {data.DeviceVendor}");
            sb.AppendLine($"  Nume:                       {data.DeviceModel}");
            sb.AppendLine($"  Număr de serie declarat:    {SanitizationCertificateData.OrUndeclared(data.HardwareSerialNumber)}");
            sb.AppendLine($"  Octeți suprascriși:         {LogAnalyzer.Dfir.Language.RoText.Count(data.DeviceCapacityBytes, "octet", "octeți")} ({LogAnalyzer.Dfir.Language.RoText.Number((double)data.DeviceCapacityBytes / (1024 * 1024 * 1024), "F2")} GB)");
            sb.AppendLine($"  Calculatorul folosit:       {data.SystemHostId}");
            sb.AppendLine();
            sb.AppendLine("--------------------------------------------------------------------------------");
            sb.AppendLine(" 2. DETALII PROCEDURĂ SANITIZARE");
            sb.AppendLine("--------------------------------------------------------------------------------");
            sb.AppendLine($"  Metodă Utilizată:           {data.SanitizationMethodName}");
            sb.AppendLine($"  Număr Treceri Executate:    {data.TotalPasses}");
            sb.AppendLine($"  Hash Pre-Sanitizare:        {data.PreSanitizationSha256}");
            sb.AppendLine($"  Hash Post-Sanitizare:       {data.PostSanitizationSha256}");
            sb.AppendLine($"  Verificare Zeroizare:       {data.ZeroizationText}");
            sb.AppendLine();
            sb.AppendLine("--------------------------------------------------------------------------------");
            sb.AppendLine(" 3. PERSOANE");
            sb.AppendLine("--------------------------------------------------------------------------------");
            sb.AppendLine($"  Operator Principal:         {data.PrimaryOperator}");
            sb.AppendLine($"  Martor declarat:            {SanitizationCertificateData.OrUndeclared(data.VerifierOperator)}");
            sb.AppendLine($"  Amprenta câmpurilor:        {SanitizationCertificateData.OrUndeclared(data.TamperEvidentAuditHash)}");
            sb.AppendLine();
            sb.AppendLine("================================================================================");
            sb.AppendLine(" Documentul consemnează suprascrierea fișierului de mai sus și rezultatul verificării prin citire.");
            sb.AppendLine(" Nu atestă distrugerea datelor de pe dispozitivul fizic (copii, zone remapate, SSD).");
            sb.AppendLine("================================================================================");

            return sb.ToString();
        }

        /// <summary>
        /// Aceleași câmpuri ca JSON.
        /// </summary>
        public string GenerateJsonCertificate(SanitizationCertificateData data)
        {
            if (data == null) throw new ArgumentNullException(nameof(data));
            return JsonSerializer.Serialize(data, new JsonSerializerOptions { WriteIndented = true });
        }
    }
}
