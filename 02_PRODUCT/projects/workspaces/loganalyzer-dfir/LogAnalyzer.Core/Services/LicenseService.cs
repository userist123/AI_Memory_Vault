using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Management;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Threading;
using LogAnalyzer.Core.Services.Edition;
using LogAnalyzer.Dfir.Language;

namespace LogAnalyzer.Core.Services
{
    /// <summary>Outcome of a licence check. Only <see cref="Valid"/> activates the application.</summary>
    public enum LicenseCheck { Valid, Malformed, LegacyScheme, NoTrustedKey, BadSignature, WrongHardware, Expired, WrongProduct, HardwareIdUnavailable, WrongModule, FeatureNotAllowed, LegacyModule, SaveFailed, ClockBeforeIssue }

    /// <summary>
    /// The processor or base-board identity could not be read through WMI (independent review, finding 6). There is no fallback id: a constant
    /// would make one licence valid on every station where WMI fails.
    /// </summary>
    public sealed class HardwareIdUnavailableException(string message) : InvalidOperationException(message);

    /// <summary>
    /// What a signed licence states. <c>Module</c> is "insula" | "arhipelag" | "continent"; a legacy LA1 licence names no module and is treated as
    /// Insula (the product it was issued for before modules existed): <c>Features</c> is the base set of Insula and <c>IsLegacy</c> is true.
    /// </summary>
    public sealed record LicenseClaims(string LicenseId, string HardwareId, DateTime ExpiresUtcDate, string Product,
        string Module = "", IReadOnlyList<string>? FeatureList = null, string Holder = "", bool IsLegacy = true)
    {
        public IReadOnlyList<string> Features { get; init; } = FeatureList ?? [];

        /// <summary>The signed UTC issue date (claim <c>iat</c>); null for licences issued before the claim existed.</summary>
        public DateTime? IssuedUtcDate { get; init; }

        /// <summary>True when the licence grants the capability (a name from <see cref="LicenseFeatures"/>).</summary>
        public bool Has(string feature) => Features.Contains(feature, StringComparer.Ordinal);
    }

    /// <summary>
    /// Licence verification (security audit #3). A licence is <c>LA1.&lt;payload&gt;.&lt;signature&gt;</c> (base64url): the payload is JSON
    /// {v, id, hw, exp, product}, the signature is ECDSA P-256 / SHA-256 (IEEE P1363) over the payload bytes, made with the licence
    /// private key that only exists offline (<c>LogAnalyzer.KeyGen license-keygen</c> / <c>license-sign</c>). The editions hold only the
    /// public key(s), compiled in from <c>LogAnalyzer.Core/Licensing/license-public-keys.txt</c> (one base64 SubjectPublicKeyInfo per
    /// line; two lines allow a rotation). With no public key compiled in, every licence is refused (fail closed).
    /// The former "KEY|yyyy-MM-dd" scheme (salted SHA-256, salt in public source) is recognised only to tell the user it is no longer valid.
    /// </summary>
    public class LicenseService
    {
        public const string Prefix = "LA1";
        public const string PrefixV2 = "LA2";
        public const int MaxHolderLength = 120;
        /// <summary>Largest LA2 payload accepted (bytes of the decoded JSON); larger is Malformed before any parsing.</summary>
        public const int MaxPayloadBytes = 8192;
        public const string Product = "LogAnalyzer";
        public const string PublicKeysResource = "license-public-keys.txt";

        private static readonly Regex LegacyFormat = new(@"^[0-9A-Fa-f]{20}\|\d{4}-\d{2}-\d{2}$", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
        private static readonly JsonSerializerOptions PayloadJson = new() { DefaultIgnoreCondition = JsonIgnoreCondition.Never };

        private readonly string _licenseFilePath;
        private readonly IReadOnlyList<string> _trustedKeys;
        private readonly Func<string> _hardwareId;
        private readonly StationPosture? _module;
        private readonly Func<DateTime> _utcNow;
        private LicenseClaims? _savedClaims;
        private ILicenseTimeMemory? _timeMemory;

        /// <summary>
        /// What the station recorded about time and licences (read from the sealed audit), given BEFORE the start-up licence check. The expiry comparison uses
        /// max(clock, the time recorded for that licence), so a clock set back past the expiry date does not skip the read-only start. Only the expiry
        /// comparison uses it: signature, product, hardware and module checks are untouched.
        /// </summary>
        public void UseTimeMemory(ILicenseTimeMemory? memory) => _timeMemory = memory;

        /// <summary>The recorded time the expiry of this licence is measured against, besides the clock; <see cref="DateTime.MinValue"/> when none.</summary>
        public DateTime RecordedFloorFor(LicenseClaims? claims) =>
            claims is null || _timeMemory is null ? DateTime.MinValue : _timeMemory.FloorFor(claims.LicenseId);

        /// <summary>True when the clock is behind the recorded floor of the licence in use (the expiry is then measured against the floor).</summary>
        public bool ClockBehindFloor => RecordedFloorFor(VerifiedClaims ?? ExpiredClaims) is var floor && floor > DateTime.MinValue && _utcNow() < floor - ClockBehindTolerance;

        /// <summary>Review L2: a small clock step back (NTP) is not reported as "ceasul este în urmă" (same tolerance as ClockMemoryCheck).</summary>
        public static readonly TimeSpan ClockBehindTolerance = TimeSpan.FromMinutes(2);

        /// <summary><see cref="Check"/> with the expiry measured against max(clock, the recorded time of this very licence).</summary>
        private LicenseCheck CheckRecorded(string hardwareId, string text, out LicenseClaims? claims)
        {
            var now = _utcNow();
            var result = Check(hardwareId, text, now, out claims);
            if (result is not (LicenseCheck.Valid or LicenseCheck.WrongModule)) return result;   // a later time can only make it expired
            var floor = RecordedFloorFor(claims);
            return floor > now ? Check(hardwareId, text, floor, out claims) : result;
        }

        /// <summary>
        /// The issue date an own time can start from: this station has never met the licence, the licence is signed with an issue date, and at
        /// max(clock, issue date) it is valid. Null otherwise.
        /// </summary>
        private DateTime? OwnTimeStart(string hardwareId, string text, LicenseClaims? claims)
        {
            if (_timeMemory is null || claims?.IssuedUtcDate is not { } issued || !LogAnalyzer.Dfir.Case.LicenseTimeRecord.IsRecordableId(claims.LicenseId) || _timeMemory.HasSeen(claims.LicenseId)) return null;
            var now = _utcNow();
            return Check(hardwareId, text, now > issued ? now : issued, out _) == LicenseCheck.Valid ? issued : null;
        }

        /// <summary>Production: public keys compiled into this assembly, license.lic next to the executable, hardware id of this PC.</summary>
        public LicenseService() : this(EmbeddedPublicKeys(), null, null) { }

        public LicenseService(IReadOnlyList<string> trustedPublicKeys, string? licenseFilePath = null, Func<string>? hardwareId = null, StationPosture? module = null, Func<DateTime>? utcNow = null)
        {
            _module = module;
            _utcNow = utcNow ?? (() => DateTime.UtcNow);
            _trustedKeys = trustedPublicKeys.Select(k => k.Trim()).Where(k => k.Length > 0).ToList();
            _licenseFilePath = licenseFilePath ?? Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "license.lic");
            _hardwareId = hardwareId ?? GetHardwareId;
        }

        /// <summary>True when at least one licence public key is compiled into this build.</summary>
        public bool HasTrustedKey => _trustedKeys.Count > 0;

        public static IReadOnlyList<string> EmbeddedPublicKeys()
        {
            using var st = typeof(LicenseService).Assembly.GetManifestResourceStream(PublicKeysResource);
            if (st is null) return [];
            using var r = new StreamReader(st);
            return r.ReadToEnd().Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0 && !l.StartsWith('#')).ToList();
        }

        /// <summary>The hardware id of this PC; throws <see cref="HardwareIdUnavailableException"/> when WMI cannot be read.</summary>
        public string GetHardwareId()
        {
            var cpu = GetWmiProperty("Win32_Processor", "ProcessorId");
            var board = GetWmiProperty("Win32_BaseBoard", "SerialNumber");
            var fallback = board is not null && IsPlaceholderBoardSerial(board);
            var id = ComputeHardwareId(cpu, board, fallback ? GetWmiProperty("Win32_ComputerSystemProduct", "UUID") : null);
            HardwareIdUsesSmbiosUuid = fallback;
            return id;
        }

        /// <summary>True after <see cref="GetHardwareId"/> when the base board reports no usable serial, so the id was computed with the SMBIOS UUID.</summary>
        public bool HardwareIdUsesSmbiosUuid { get; private set; }

        /// <summary>Shown by the activation window on a station whose id is computed with the SMBIOS UUID.</summary>
        public const string HardwareIdChangedNotice =
            "Placa de bază a acestei stații nu raportează un număr de serie propriu, deci Hardware ID-ul este calculat și din identificatorul SMBIOS al calculatorului. " +
            "Dacă stația a avut o licență emisă de o versiune anterioară, Hardware ID-ul ei s-a schimbat: cereți vânzătorului o licență nouă pentru ID-ul afișat aici.";

        public const string HardwareIdUnavailableMessage =
            "Hardware ID-ul acestei stații nu poate fi citit (interogarea WMI a procesorului sau a plăcii de bază a eșuat), deci licența nu poate fi activată " +
            "sau verificată. Reporniți stația sau serviciul Windows Management Instrumentation și încercați din nou; dacă problema rămâne, contactați administratorul.";

        public const string HardwareIdPlaceholderMessage =
            "Hardware ID-ul acestei stații nu poate fi calculat: nici placa de bază, nici identificatorul SMBIOS al calculatorului nu raportează o valoare " +
            "care identifică stația (valoare goală sau text generic al producătorului, de exemplu „To be filled by O.E.M.” sau „Default string”); procesorul " +
            "singur este același pe toate stațiile cu același model. Un astfel de Hardware ID ar fi același pe multe stații, deci licența nu poate fi activată " +
            "sau verificată. Contactați administratorul sau furnizorul stației.";

        /// <summary>
        /// Values firmware reports when the real one was never written (review of the remediations #5): empty, a known placeholder text, or only
        /// zeros / only F's (ignoring spaces, dashes, dots and colons). Such a value identifies no station.
        /// </summary>
        public static bool IsPlaceholderHardwareValue(string? value)
        {
            if (value is null) return true;
            var compact = Normalise(value);   // nothing but punctuation ("-", "..") is empty here
            if (compact.Length == 0 || PlaceholderHardwareValues.Contains(compact)) return true;
            return compact.All(c => c == '0') || compact.All(c => c == 'F');
        }

        /// <summary>Upper case, letters and digits only: "Default_string", "default string" and "To be filled by O.E.M" match however firmware spells them.</summary>
        private static string Normalise(string value) => new(value.Where(char.IsLetterOrDigit).Select(char.ToUpperInvariant).ToArray());

        private static readonly HashSet<string> PlaceholderHardwareValues = new(new[]
        {
            "To be filled by O.E.M.", "O.E.M.", "Default string", "None", "System Serial Number",
            "Base Board Serial Number", "Not Specified", "Not Applicable", "Not Available", "N/A", "Unknown", "Invalid", "Serial", "SerialNumber",
            "Not Defined", "Type2 - Board Serial Number", "Type2 - Board Serial Number1", "Board Serial Number", "Chassis Serial Number",
            "BSN12345678901234567", "12345678", "0123456789ABCDEF", "SN", "x.x", "Empty", "No Asset Tag", "Unknow",
        }.Select(Normalise), StringComparer.Ordinal);

        /// <summary>A base-board serial that identifies no board: a placeholder, one character repeated, or the usual counting filler.</summary>
        public static bool IsPlaceholderBoardSerial(string? value)
        {
            if (IsPlaceholderHardwareValue(value)) return true;
            var v = value!.Trim();
            return v.Length >= 4 && v.Distinct().Count() == 1 || v is "123456789" or "1234567890" or "0123456789";
        }

        /// <summary>A SMBIOS UUID that identifies no computer: not a GUID, all zeros, all F, one digit repeated, or a value vendors ship unchanged.</summary>
        public static bool IsPlaceholderSmbiosUuid(string? value)
        {
            if (IsPlaceholderHardwareValue(value) || !Guid.TryParse(value!.Trim(), out var g)) return true;
            var compact = g.ToString("N").ToUpperInvariant();
            return compact.Distinct().Count() == 1 || VendorConstantUuids.Contains(compact);
        }

        private static readonly HashSet<string> VendorConstantUuids = new(StringComparer.Ordinal)
        {
            "03000200040005000006000700080009",   // AMI firmware default, shipped by several board makers
            "00020003000400050006000700080009",
            "12345678123456781234567812345678",
            "123456781234567890ABCDDEEFAABBCC",
        };

        /// <summary>
        /// The 16-hex-character id of a station. With a real base-board serial it is computed exactly as before (processor id + serial), so licences
        /// already issued stay valid. With a placeholder serial the processor id is not enough (it is the same on every machine with that model), so
        /// the SMBIOS UUID is the second factor; without one the id is refused. A value that could not be read (null) is refused, never replaced.
        /// </summary>
        public static string ComputeHardwareId(string? cpuId, string? boardId, string? smbiosUuid)
        {
            if (cpuId is null || boardId is null || smbiosUuid is null && IsPlaceholderBoardSerial(boardId))
                throw new HardwareIdUnavailableException(HardwareIdUnavailableMessage);
            string source;
            if (!IsPlaceholderBoardSerial(boardId)) source = cpuId + boardId;
            else if (!IsPlaceholderSmbiosUuid(smbiosUuid)) source = "smbios|" + cpuId + "|" + Guid.Parse(smbiosUuid!.Trim()).ToString("D").ToUpperInvariant();
            else throw new HardwareIdUnavailableException(HardwareIdPlaceholderMessage);
            return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(source)))[..16];
        }

        /// <summary>The id when no SMBIOS UUID is offered at all (an explicit null above means that it could not be read).</summary>
        public static string ComputeHardwareId(string? cpuId, string? boardId) => ComputeHardwareId(cpuId, boardId, "");

        /// <summary>Runs the hardware-id provider; null when it cannot be read.</summary>
        private string? TryHardwareId()
        {
            try { return _hardwareId(); }
            catch (HardwareIdUnavailableException) { return null; }
        }

        private sealed record Payload(
            [property: JsonPropertyName("v")] int V,
            [property: JsonPropertyName("id")] string Id,
            [property: JsonPropertyName("hw")] string Hw,
            [property: JsonPropertyName("exp")] string Exp,
            [property: JsonPropertyName("product")] string Product);

        private sealed record PayloadV2(
            [property: JsonPropertyName("v")] int V,
            [property: JsonPropertyName("id")] string Id,
            [property: JsonPropertyName("hw")] string Hw,
            [property: JsonPropertyName("exp")] string Exp,
            [property: JsonPropertyName("product")] string Product,
            [property: JsonPropertyName("mod")] string Mod,
            [property: JsonPropertyName("feat")] string[] Feat,
            [property: JsonPropertyName("holder")] string Holder,
            [property: JsonPropertyName("iat")] string Iat);

        /// <summary>Signs an LA2 licence (module, capabilities, holder). Refuses what the verifier would refuse, so a bad licence is never issued.</summary>
        public static string SignV2(ECDsa privateKey, string hardwareId, DateTime expiryDate, string module, string holder,
            IEnumerable<string>? features = null, string? licenseId = null, DateTime? issuedUtcDate = null)
        {
            // default: today (UTC); never after the expiry, which the verifier would refuse (only tests sign an already expired licence)
            var today = DateTime.UtcNow.Date;
            var issued = issuedUtcDate?.Date ?? (today < expiryDate.Date ? today : expiryDate.Date);
            if (issued > expiryDate.Date) throw new ArgumentException("Data emiterii nu poate fi după data expirării.", nameof(issuedUtcDate));
            // an id the station cannot write in its audit never gets an own time there, and its activation is not remembered
            if (licenseId is not null && !LogAnalyzer.Dfir.Case.LicenseTimeRecord.IsRecordableId(licenseId))
                throw new ArgumentException("Id de licență invalid: 1–64 caractere, numai litere fără diacritice, cifre, „-”, „_” și „.”.", nameof(licenseId));
            var hw = NormaliseHardwareId(hardwareId);
            if (!IsHardwareId(hw)) throw new ArgumentException("Hardware ID invalid: 16 caractere hexazecimale, exact cum apare în fereastra de activare.", nameof(hardwareId));
            if (!LicenseFeatures.IsKnownModule(module)) throw new ArgumentException("Modul necunoscut: insula, arhipelag sau continent.", nameof(module));
            holder = (holder ?? "").Trim();
            if (holder.Length == 0 || holder.Length > MaxHolderLength || holder.Any(char.IsControl)) throw new ArgumentException($"Titularul trebuie să aibă între 1 și {MaxHolderLength} caractere, fără caractere de control.", nameof(holder));
            var feat = (features ?? LicenseFeatures.IssueDefaultFor(module)).ToArray();
            if (feat.Length == 0 || feat.Distinct(StringComparer.Ordinal).Count() != feat.Length) throw new ArgumentException("Lista de capabilități este goală sau are duplicate.", nameof(features));
            foreach (var f in feat)
            {
                if (!LicenseFeatures.IsKnown(f)) throw new ArgumentException($"Capabilitate necunoscută: {f}.", nameof(features));
                if (!LicenseFeatures.IsAllowedFor(module, f)) throw new ArgumentException($"Capabilitatea {f} nu este permisă modulului {module}.", nameof(features));
            }
            var payload = JsonSerializer.SerializeToUtf8Bytes(new PayloadV2(2, licenseId ?? Guid.NewGuid().ToString("N")[..12].ToUpperInvariant(), hw,
                expiryDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), Product, module, feat, holder, issued.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)), PayloadJson);
            var sig = privateKey.SignData(payload, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
            return $"{PrefixV2}.{B64Url(payload)}.{B64Url(sig)}";
        }

        /// <summary>Signs a legacy LA1 licence. No tool issues it any more; kept so that the verification of licences already issued stays tested. Expiry is a calendar date: the licence is valid through that whole day (UTC).</summary>
        public static string Sign(ECDsa privateKey, string hardwareId, DateTime expiryDate, string? licenseId = null)
        {
            var hw = NormaliseHardwareId(hardwareId);
            if (!IsHardwareId(hw)) throw new ArgumentException("Hardware ID invalid: 16 caractere hexazecimale, exact cum apare în fereastra de activare.", nameof(hardwareId));
            var payload = JsonSerializer.SerializeToUtf8Bytes(new Payload(1, licenseId ?? Guid.NewGuid().ToString("N")[..12].ToUpperInvariant(), hw,
                expiryDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), Product), PayloadJson);
            var sig = privateKey.SignData(payload, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
            return $"{Prefix}.{B64Url(payload)}.{B64Url(sig)}";
        }

        public static bool IsHardwareId(string s) => s.Length == 16 && s.All(Uri.IsHexDigit);

        private static string NormaliseHardwareId(string s) => (s ?? "").Trim().ToUpperInvariant();

        /// <summary>Pure check (no file, no WMI): signature by a trusted key, this hardware id, not expired at <paramref name="utcNow"/>.</summary>
        public LicenseCheck Check(string hardwareId, string fullInput, DateTime utcNow, out LicenseClaims? claims)
        {
            claims = null;
            var text = (fullInput ?? "").Trim();
            if (LegacyFormat.IsMatch(text)) return LicenseCheck.LegacyScheme;
            var parts = text.Split('.');
            if (parts.Length != 3 || (parts[0] != Prefix && parts[0] != PrefixV2)) return LicenseCheck.Malformed;
            var v2 = parts[0] == PrefixV2;
            if (v2 && parts[1].Length > MaxPayloadBytes * 2) return LicenseCheck.Malformed; // base64url of far more than 8 KB; refused before decoding
            byte[] payloadBytes, sig;
            try { payloadBytes = FromB64Url(parts[1]); sig = FromB64Url(parts[2]); }
            catch (FormatException) { return LicenseCheck.Malformed; }
            if (v2 && payloadBytes.Length > MaxPayloadBytes) return LicenseCheck.Malformed;
            if (_trustedKeys.Count == 0) return LicenseCheck.NoTrustedKey;
            if (!_trustedKeys.Any(k => VerifyWith(k, payloadBytes, sig))) return LicenseCheck.BadSignature;
            if (v2) return CheckV2(hardwareId, payloadBytes, utcNow, out claims);

            Payload? p;
            try { p = JsonSerializer.Deserialize<Payload>(payloadBytes, PayloadJson); }
            catch (JsonException) { return LicenseCheck.Malformed; }
            if (p is null || p.V != 1 || p.Hw is null || p.Exp is null || p.Id is null) return LicenseCheck.Malformed;
            if (!DateTime.TryParseExact(p.Exp, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var exp)) return LicenseCheck.Malformed;
            claims = new LicenseClaims(p.Id, p.Hw, exp, p.Product ?? "", LicenseFeatures.ModuleInsula, LicenseFeatures.DefaultFor(LicenseFeatures.ModuleInsula), "", true);
            if (!string.Equals(p.Product, Product, StringComparison.Ordinal)) return LicenseCheck.WrongProduct;
            if (!string.Equals(NormaliseHardwareId(p.Hw), NormaliseHardwareId(hardwareId), StringComparison.Ordinal)) return LicenseCheck.WrongHardware;
            // an LA1 licence carries no module: only the Insula build accepts it (and never offers its read-only start to another module)
            if (CompiledModule != LicenseFeatures.ModuleInsula) return LicenseCheck.LegacyModule;
            if (utcNow >= exp.Date.AddDays(1)) return LicenseCheck.Expired;
            return LicenseCheck.Valid;
        }

        /// <summary>
        /// LA2 payload, read token by token so that a duplicated key, an unknown key or a wrong type is Malformed (never the last-one-wins of a
        /// deserializer). Order of the verdicts after the signature: structure (Malformed / FeatureNotAllowed), product, hardware, expiry, module.
        /// </summary>
        private LicenseCheck CheckV2(string hardwareId, byte[] payload, DateTime utcNow, out LicenseClaims? claims)
        {
            claims = null;
            int? v = null; string? id = null, hw = null, exp = null, product = null, mod = null, holder = null, iat = null; List<string>? feat = null;
            try
            {
                var seen = new HashSet<string>(StringComparer.Ordinal);
                var r = new Utf8JsonReader(payload, new JsonReaderOptions { CommentHandling = JsonCommentHandling.Disallow, AllowTrailingCommas = false, MaxDepth = 8 });
                if (!r.Read() || r.TokenType != JsonTokenType.StartObject) return LicenseCheck.Malformed;
                while (r.Read() && r.TokenType != JsonTokenType.EndObject)
                {
                    if (r.TokenType != JsonTokenType.PropertyName) return LicenseCheck.Malformed;
                    var name = r.GetString()!;
                    if (!seen.Add(name)) return LicenseCheck.Malformed;
                    if (!r.Read()) return LicenseCheck.Malformed;
                    switch (name)
                    {
                        case "v": if (r.TokenType != JsonTokenType.Number || !r.TryGetInt32(out var vv)) return LicenseCheck.Malformed; v = vv; break;
                        case "id": if (r.TokenType != JsonTokenType.String) return LicenseCheck.Malformed; id = r.GetString(); break;
                        case "hw": if (r.TokenType != JsonTokenType.String) return LicenseCheck.Malformed; hw = r.GetString(); break;
                        case "exp": if (r.TokenType != JsonTokenType.String) return LicenseCheck.Malformed; exp = r.GetString(); break;
                        case "product": if (r.TokenType != JsonTokenType.String) return LicenseCheck.Malformed; product = r.GetString(); break;
                        case "mod": if (r.TokenType != JsonTokenType.String) return LicenseCheck.Malformed; mod = r.GetString(); break;
                        case "holder": if (r.TokenType != JsonTokenType.String) return LicenseCheck.Malformed; holder = r.GetString(); break;
                        case "iat": if (r.TokenType != JsonTokenType.String) return LicenseCheck.Malformed; iat = r.GetString(); break;
                        case "feat":
                            if (r.TokenType != JsonTokenType.StartArray) return LicenseCheck.Malformed;
                            feat = [];
                            while (r.Read() && r.TokenType != JsonTokenType.EndArray)
                            {
                                if (r.TokenType != JsonTokenType.String) return LicenseCheck.Malformed;
                                feat.Add(r.GetString()!);
                            }
                            if (r.TokenType != JsonTokenType.EndArray) return LicenseCheck.Malformed;
                            break;
                        default: return LicenseCheck.Malformed;
                    }
                }
                if (r.TokenType != JsonTokenType.EndObject || r.Read()) return LicenseCheck.Malformed; // truncated, or trailing content
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException) { return LicenseCheck.Malformed; }

            if (v != 2 || id is null || hw is null || exp is null || product is null || mod is null || feat is null || holder is null) return LicenseCheck.Malformed;
            if (!DateTime.TryParseExact(exp, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var expiry)) return LicenseCheck.Malformed;
            DateTime? issued = null;
            if (iat is not null)
            {
                if (!DateTime.TryParseExact(iat, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var i) || i > expiry) return LicenseCheck.Malformed;
                issued = i;
            }
            if (!LicenseFeatures.IsKnownModule(mod)) return LicenseCheck.Malformed;
            if (holder.Trim().Length == 0 || holder.Length > MaxHolderLength || holder.Any(char.IsControl)) return LicenseCheck.Malformed;
            if (feat.Count == 0 || feat.Distinct(StringComparer.Ordinal).Count() != feat.Count || feat.Any(f => !LicenseFeatures.IsKnown(f))) return LicenseCheck.Malformed;
            if (feat.Any(f => !LicenseFeatures.IsAllowedFor(mod, f))) return LicenseCheck.FeatureNotAllowed;

            claims = new LicenseClaims(id, hw, expiry, product, mod, feat.AsReadOnly(), holder, false) { IssuedUtcDate = issued };
            if (!string.Equals(product, Product, StringComparison.Ordinal)) return LicenseCheck.WrongProduct;
            if (!string.Equals(NormaliseHardwareId(hw), NormaliseHardwareId(hardwareId), StringComparison.Ordinal)) return LicenseCheck.WrongHardware;
            // a clock set before the issue date does not lengthen the licence: the effective time is never earlier than the signed issue date
            var at = issued is { } from && utcNow < from ? from : utcNow;
            if (at >= expiry.Date.AddDays(1)) return LicenseCheck.Expired;
            if (!string.Equals(mod, CompiledModule, StringComparison.Ordinal)) return LicenseCheck.WrongModule;
            return LicenseCheck.Valid;
        }

        /// <summary>The licence module id of this executable (its compiled posture).</summary>
        public string CompiledModule => LicenseFeatures.ModuleId(_module ?? StationPostureContext.Current);

        /// <summary>The licence the saved license.lic states, when it is valid for this PC now; null otherwise.</summary>
        public LicenseClaims? CurrentLicense()
        {
            try
            {
                if (!File.Exists(_licenseFilePath) || TryHardwareId() is not { } hw) return _savedClaims = null;
                var r = CheckRecorded(hw, File.ReadAllText(_licenseFilePath), out var c);
                return _savedClaims = r == LicenseCheck.Valid ? c : null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return _savedClaims = null; }
        }

        /// <summary>
        /// True when the licence file as it is NOW is valid for this PC and grants the capability. The file is read and its signature and expiry verified at every
        /// call (cheap), so a deleted, replaced or expired license.lic is never answered from memory; a missing or unreadable file grants nothing (false for every
        /// capability, fail closed: the running window decides from the rights it read at start, see MainViewModel).
        /// </summary>
        public bool Has(string feature) => CurrentLicense() is { } c && c.Has(feature);

        private static bool VerifyWith(string publicKeyBase64, byte[] payload, byte[] sig)
        {
            try
            {
                using var k = ECDsa.Create();
                k.ImportSubjectPublicKeyInfo(Convert.FromBase64String(publicKeyBase64), out _);
                return k.VerifyData(payload, sig, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
            }
            catch (Exception ex) when (ex is CryptographicException or FormatException) { return false; }
        }

        public bool VerifyLicenseString(string hwId, string fullInput, DateTime utcNow) => Check(hwId, fullInput, utcNow, out _) == LicenseCheck.Valid;

        /// <summary>Plain Romanian explanation shown in the activation window.</summary>
        public static string Explain(LicenseCheck c) => c switch
        {
            LicenseCheck.Valid => "Licența este validă pentru această stație.",
            LicenseCheck.LegacyScheme =>
                "Această cheie este din schema veche de licențiere (cheie de 20 de caractere urmată de „|” și dată). Cheile din schema veche nu mai sunt valabile, " +
                "pentru că oricine le putea calcula. Trimiteți Hardware ID-ul de mai sus celui care v-a dat licența și cereți o licență nouă, semnată (începe cu „LA2.”).",
            LicenseCheck.NoTrustedKey =>
                "Această versiune a aplicației nu conține nicio cheie publică de licență, deci nu poate accepta nicio licență. " +
                "Cereți o versiune a aplicației construită cu cheia publică a celui care emite licențele.",
            LicenseCheck.BadSignature => "Semnătura licenței nu este validă: licența a fost modificată sau nu a fost emisă de cel care emite licențele pentru această aplicație.",
            LicenseCheck.WrongHardware => "Licența a fost emisă pentru altă stație (alt Hardware ID). Cereți o licență pentru Hardware ID-ul afișat mai sus.",
            LicenseCheck.Expired => "Licența a expirat. Cereți o licență nouă pentru Hardware ID-ul afișat mai sus.",
            LicenseCheck.WrongProduct => "Licența este pentru alt produs.",
            LicenseCheck.HardwareIdUnavailable => HardwareIdUnavailableMessage,
            LicenseCheck.WrongModule => "Licența este pentru alt modul decât cel al acestui program. Cereți o licență pentru modulul acestui program.",
            LicenseCheck.FeatureNotAllowed => "Licența conține o capabilitate pe care modulul ei nu o permite, deci nu este acceptată. Cereți o licență nouă celui care o emite.",
            LicenseCheck.LegacyModule =>
                "Licența este în formatul vechi (LA1), care nu indică modulul și este acceptată numai de modulul Insula. " +
                "Cereți vânzătorului o licență nouă pentru acest modul, pentru Hardware ID-ul afișat mai sus.",
            LicenseCheck.ClockBeforeIssue => "Ceasul stației arată o dată dinaintea datei la care a fost emisă licența. Corectați data stației și încercați din nou.",
            LicenseCheck.SaveFailed => "Licența este validă, dar fișierul license.lic nu a putut fi salvat. Verificați drepturile de scriere în folderul aplicației.",
            _ => "Textul introdus nu este o licență: o licență începe cu „LA2.” (sau „LA1.”, pentru licențele vechi ale modulului Insula) și se copiază întreagă, exact cum a fost primită.",
        };

        /// <summary>Like <see cref="Explain(LicenseCheck)"/>, but WrongModule names both modules: "Licența este pentru modulul X; acest program este modulul Y."</summary>
        public static string Explain(LicenseCheck c, LicenseClaims? claims, StationPosture compiledModule)
        {
            if (c == LicenseCheck.WrongModule && claims is not null && LicenseFeatures.PostureOf(claims.Module) is { } licensed)
                return $"Licența este pentru modulul {ModuleCatalog.ModuleName(licensed)}; acest program este modulul {ModuleCatalog.ModuleName(compiledModule)}.";
            return Explain(c);
        }

        /// <summary>The compiled module of this executable.</summary>
        public StationPosture CompiledPosture => _module ?? StationPostureContext.Current;

        public bool ValidateAndSaveKey(string fullInput) => ValidateAndSaveKey(fullInput, out _);

        /// <summary>The claims of the licence last passed to <see cref="ValidateAndSaveKey(string, out LicenseCheck)"/> (for a precise refusal message); null when it did not parse.</summary>
        public LicenseClaims? LastClaims { get; private set; }

        /// <summary>Checks the licence for this PC and, only when it is valid, saves it to license.lic.</summary>
        public bool ValidateAndSaveKey(string fullInput, out LicenseCheck result)
        {
            if (TryHardwareId() is not { } hw) { result = LicenseCheck.HardwareIdUnavailable; return false; }
            result = CheckRecorded(hw, fullInput, out var claims);
            LastClaims = claims;
            LastFloorExplanation = null;
            // signature, product and hardware passed (Check orders them before the expiry): a station clock more than a day before the issue date is wrong
            if (result is LicenseCheck.Valid or LicenseCheck.Expired or LicenseCheck.WrongModule && claims?.IssuedUtcDate is { } issued && _utcNow() < issued.AddDays(-1))
            {
                result = LicenseCheck.ClockBeforeIssue;
                return false;
            }
            // expired only by a time recorded before this station met the licence: it gets its own time (once, see LicenseTimeRecord)
            var ownTimeFrom = result == LicenseCheck.Expired ? OwnTimeStart(hw, fullInput, claims) : null;
            if (ownTimeFrom is not null) result = LicenseCheck.Valid;
            if (result == LicenseCheck.Expired) LastFloorExplanation = FloorExplanation(claims);
            if (result != LicenseCheck.Valid) return false;
            LastSaveError = null;
            // remembered BEFORE it is saved: a licence whose own time could not be recorded is not used
            try { _timeMemory?.Remember(claims!.LicenseId, ownTimeFrom); }
            catch (InvalidOperationException ex)
            {
                result = LicenseCheck.SaveFailed;
                LastSaveError = ErrorText.Of(ex) + " Licența nu a fost salvată.";
                return false;
            }
            try { WriteReplacing(_licenseFilePath, fullInput.Trim()); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                result = LicenseCheck.SaveFailed;
                LastSaveError = $"Licența este validă, dar fișierul nu a putut fi salvat în {_licenseFilePath}: {ErrorText.Of(ex)}";
                return false;
            }
            _savedClaims = null; VerifiedClaims = claims; ExpiredClaims = null;
            return true;
        }

        /// <summary>Why the last valid licence could not be saved (path and the system's reason, never the licence); null otherwise.</summary>
        public string? LastSaveError { get; private set; }

        /// <summary>The message for the refusal of the last <see cref="ValidateAndSaveKey(string, out LicenseCheck)"/>.</summary>
        public string ExplainRefusal(LicenseCheck result) => result switch
        {
            LicenseCheck.SaveFailed when LastSaveError is { } saveError => saveError,
            LicenseCheck.Expired when LastFloorExplanation is { } floor => floor,
            LicenseCheck.ClockBeforeIssue when LastClaims?.IssuedUtcDate is { } issued =>
                $"Data stației este {Day(_utcNow())}, dar licența a fost emisă la {Day(issued)}. Corectați data și ora stației, apoi activați din nou. " +
                "Dacă data stației este cea reală, anunțați vânzătorul: data de emitere a licenței este greșită.",
            _ => Explain(result, LastClaims, CompiledPosture),
        };

        private string? LastFloorExplanation { get; set; }

        private static string Day(DateTime d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        /// <summary>
        /// For a licence that is valid on the station's current date but expired at the recorded (floor) date: both dates and the way out. Null otherwise.
        /// </summary>
        public string? FloorExplanation(LicenseClaims? claims)
        {
            var now = _utcNow();
            if (claims is null) return null;
            var end = claims.ExpiresUtcDate.Date.AddDays(1);
            var floor = RecordedFloorFor(claims);
            if (now >= end || floor < end) return null;
            return $"Data stației este {Day(now)}, dar aplicația a înregistrat deja o dată mai târzie: {Day(floor)}. Expirarea se măsoară față de data înregistrată, " +
                   $"iar la acea dată licența (valabilă până la {Day(claims.ExpiresUtcDate)}) este expirată. Dacă data stației nu este cea reală, corectați-o. " +
                   "Dacă greșită a fost data înregistrată (ceasul a fost cândva dat înainte), corectați ceasul și cereți vânzătorului o licență nouă: " +
                   "o licență care nu a mai fost folosită pe această stație se măsoară de la data emiterii ei.";
        }

        /// <summary>Writes a temporary file in the same folder and then replaces the target with it, so a failed write never loses the old licence.</summary>
        private static void WriteReplacing(string path, string content)
        {
            var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    stream.Write(new UTF8Encoding(false).GetBytes(content));
                    stream.Flush(flushToDisk: true);   // on the disk before it takes the old licence's place
                }
                File.Move(temp, path, overwrite: true);
            }
            finally
            {
                try { if (File.Exists(temp)) File.Delete(temp); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* a leftover temporary file must not hide the real error */ }
            }
        }

        /// <summary>Checked at every start: license.lic exists and holds a licence valid for this PC now.</summary>
        public bool IsActivated() => CheckSaved() == LicenseCheck.Valid;

        public LicenseCheck CheckSaved()
        {
            ExpiredClaims = null;   // every early return below (no file, no hardware id, unreadable file) leaves the read-only state OFF
            _savedRefusalClaims = null; _savedReadError = null;
            try
            {
                if (!File.Exists(_licenseFilePath)) return LicenseCheck.Malformed;
                if (TryHardwareId() is not { } hw) return LicenseCheck.HardwareIdUnavailable;
                var r = CheckRecorded(hw, File.ReadAllText(_licenseFilePath), out var claims);
                _savedRefusalClaims = claims;
                if (r == LicenseCheck.Valid) { VerifiedClaims = claims; ExpiredClaims = null; }
                // read-only state (planner #9 item 6): ONLY an expired licence whose signature, product and hardware passed (Check orders them before expiry) and whose module is this build's
                else ExpiredClaims = r == LicenseCheck.Expired && claims is not null && string.Equals(claims.Module, CompiledModule, StringComparison.Ordinal) ? claims : null;
                return r;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _savedReadError = ErrorText.Of(ex); return LicenseCheck.Malformed; }
        }

        private LicenseClaims? _savedRefusalClaims;
        private string? _savedReadError;

        /// <summary>Why the saved license.lic is not accepted, for the activation window at start; null when there is no file or it is valid.</summary>
        public string? ExplainSaved()
        {
            if (!File.Exists(_licenseFilePath)) return null;
            var r = CheckSaved();
            if (r == LicenseCheck.Valid) return null;
            if (_savedReadError is { } error) return "Licența salvată pe această stație nu a putut fi citită: " + error;
            if (r == LicenseCheck.LegacyScheme) return "Licența salvată pe această stație este din schema veche și nu mai este valabilă. " + Explain(r);
            var reason = r == LicenseCheck.Expired && _savedRefusalClaims is { } c
                ? FloorExplanation(c) ?? $"Licența a expirat la {Day(c.ExpiresUtcDate)}. Cereți o licență nouă pentru Hardware ID-ul afișat mai sus."
                : Explain(r, _savedRefusalClaims, CompiledPosture);
            return "Licența salvată pe această stație nu este acceptată. " + reason;
        }

        /// <summary>
        /// The claims of the licence verified at start (<see cref="CheckSaved"/>) or just activated (<see cref="ValidateAndSaveKey(string, out LicenseCheck)"/>); null when no licence
        /// was verified in this process. Review of R2b: the main window takes its rights from here, so a licence that expires, is renamed or is half-written between the
        /// start and the end of sign-in never turns into the module's full set; it keeps exactly the rights that were verified.
        /// </summary>
        public LicenseClaims? VerifiedClaims { get; private set; }

        /// <summary>
        /// The claims of a licence found at start that is EXPIRED but otherwise valid for this build and this PC (trusted signature, product, hardware id, this module); null for every
        /// other outcome (bad signature, wrong module / hardware / product, malformed, missing). It grants nothing: <see cref="LicenseGate"/> refuses every capability while only this is set.
        /// </summary>
        public LicenseClaims? ExpiredClaims { get; private set; }

        private static string B64Url(byte[] b) => Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_');

        private static byte[] FromB64Url(string s)
        {
            if (s.Length == 0 || s.Any(c => !(char.IsAsciiLetterOrDigit(c) || c is '-' or '_'))) throw new FormatException();
            var t = s.Replace('-', '+').Replace('_', '/');
            return Convert.FromBase64String(t + new string('=', (4 - t.Length % 4) % 4));
        }

        /// <summary>The first value of the WMI property; null when WMI cannot be queried or returns no instance (never a constant placeholder).</summary>
        private static string? GetWmiProperty(string wmiClass, string property) => ReadWithRetry(() => QueryWmiProperty(wmiClass, property), Thread.Sleep);

        /// <summary>A read that failed (null) is tried again after a short pause; WMI is often not ready right after the station starts.</summary>
        public static string? ReadWithRetry(Func<string?> read, Action<int> pause, int attempts = 3)
        {
            for (var i = 1; ; i++)
            {
                if (read() is { } value) return value;
                if (i >= attempts) return null;
                pause(300);
            }
        }

        private static string? QueryWmiProperty(string wmiClass, string property)
        {
            try
            {
                if (OperatingSystem.IsWindows())
                {
                    using var searcher = new ManagementObjectSearcher($"SELECT {property} FROM {wmiClass}");
                    foreach (var obj in searcher.Get()) return obj[property]?.ToString() ?? "";
                }
            }
            catch (Exception ex) when (ex is ManagementException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException or PlatformNotSupportedException) { }
            return null;
        }
    }
}
