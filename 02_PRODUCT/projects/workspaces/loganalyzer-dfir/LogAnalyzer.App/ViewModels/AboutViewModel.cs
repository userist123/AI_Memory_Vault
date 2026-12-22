using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using CommunityToolkit.Mvvm.ComponentModel;
using LogAnalyzer.Core.Services;
using LogAnalyzer.Core.Services.Edition;
using LicenseService = LogAnalyzer.Core.Services.LicenseService;

namespace LogAnalyzer.UI.ViewModels
{
    /// <summary>
    /// What the „Despre și licență” window states: the module, the version, the signature check made at start and the licence verified in this process.
    /// It reads only; it verifies no file again and changes no licence state.
    /// </summary>
    public sealed class AboutViewModel : ObservableObject
    {
        public const int WarningDays = 30;
        public const string NoticesFileName = "THIRD_PARTY_NOTICES.md";
        /// <summary>Assembly metadata set by the build (Directory.Build.props, from the repository variable LOGANALYZER_SUPPORT_CONTACT).</summary>
        public const string SupportContactKey = "LaSupportContact";

        /// <param name="signatureText">The result of the start-up signature check (ReleaseSignature.Current); null when none was made.</param>
        /// <param name="readOnlyBanner">LicenseGate.ReadOnlyBanner: not null when the application is read-only now.</param>
        public AboutViewModel(LicenseService license, string? signatureText, string? readOnlyBanner, DateTime effectiveUtcNow, string baseDirectory, Func<string>? hardwareId = null,
            string? supportContact = null)
        {
            var contact = (supportContact ?? SupportContactOf(typeof(AboutViewModel).Assembly))?.Trim();
            SupportContact = string.IsNullOrEmpty(contact) ? null : contact;
            var posture = license.CompiledPosture;
            ProductName = ModuleCatalog.ProductName + " · " + ModuleCatalog.DisplayName(posture);
            Version = VersionOf(typeof(AboutViewModel).Assembly);
            SignatureState = signatureText ?? "neverificată în această sesiune";

            try
            {
                HardwareId = (hardwareId ?? license.GetHardwareId)();
                HardwareIdNotice = license.HardwareIdUsesSmbiosUuid ? LicenseService.HardwareIdChangedNotice : null;
                CanCopyHardwareId = true;
            }
            catch (HardwareIdUnavailableException ex) { HardwareId = ""; HardwareIdNotice = ex.Message; }

            var claims = license.VerifiedClaims ?? license.ExpiredClaims;
            if (claims is null)
            {
                Holder = Module = Expiry = DaysLeft = "—";
                LicenseState = "Nu există o licență verificată în această sesiune.";
            }
            else
            {
                Holder = claims.IsLegacy ? "nu este înscris în licență (format vechi LA1)" : claims.Holder;
                Module = LicenseFeatures.PostureOf(claims.Module) is { } licensed ? ModuleCatalog.ModuleName(licensed) : claims.Module;
                if (claims.IsLegacy) Module += " (licență în format vechi, fără modul înscris)";
                var floor = license.RecordedFloorFor(claims);
                var now = effectiveUtcNow > floor ? effectiveUtcNow : floor;
                var day = claims.ExpiresUtcDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                Expiry = day + " (toată ziua, UTC)";
                var days = (claims.ExpiresUtcDate.Date - now.Date).Days;
                if (readOnlyBanner is not null || days < 0)
                {
                    DaysLeft = "0";
                    LicenseState = "Licență expirată.";
                    Warning = readOnlyBanner ?? $"Licența a expirat la {day}.";
                }
                else
                {
                    DaysLeft = days == 0 ? "expiră astăzi" : days.ToString(CultureInfo.InvariantCulture);
                    LicenseState = "Licență verificată în această sesiune.";
                    if (days <= WarningDays) Warning = (days == 0 ? $"Licența expiră astăzi ({day})." : $"Licența expiră în {days} {(days == 1 ? "zi" : days < 20 ? "zile" : "de zile")} (la {day}).") + " Cereți din timp o licență nouă.";
                }
                Rights = claims.Features.Select(LicenseFeatures.DisplayName).ToList();
            }

            var notices = Path.Combine(baseDirectory, NoticesFileName);
            NoticesPath = File.Exists(notices) ? notices : null;
            HasGuide = LogAnalyzer.UI.Services.ProductGuide.ExistsIn(baseDirectory);
        }

        public string ProductName { get; }
        /// <summary>The vendor's support contact compiled into this build; null when the build has none (then no row is shown).</summary>
        public string? SupportContact { get; }
        public bool HasSupportContact => SupportContact is not null;
        public string Version { get; }
        public string SignatureState { get; }
        public string LicenseState { get; }
        public string Holder { get; }
        public string Module { get; }
        public string Expiry { get; }
        public string DaysLeft { get; }
        public string? Warning { get; }
        public bool HasWarning => Warning is not null;
        public IReadOnlyList<string> Rights { get; } = [];
        public string HardwareId { get; }
        public string? HardwareIdNotice { get; }
        public bool HasHardwareIdNotice => HardwareIdNotice is not null;
        public bool CanCopyHardwareId { get; }
        public string? NoticesPath { get; }
        public bool HasNotices => NoticesPath is not null;
        public bool HasGuide { get; }

        internal static string? SupportContactOf(Assembly assembly) =>
            assembly.GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(a => a.Key == SupportContactKey)?.Value;

        /// <summary>The informational version without the source-revision suffix ("1.0.0").</summary>
        internal static string VersionOf(Assembly assembly) =>
            assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0]
            ?? assembly.GetName().Version?.ToString(3) ?? "necunoscută";
    }
}
