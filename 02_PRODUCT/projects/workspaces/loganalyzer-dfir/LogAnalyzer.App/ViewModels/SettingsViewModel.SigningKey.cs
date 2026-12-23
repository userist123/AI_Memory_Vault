using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security;
using System.Security.Cryptography;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LogAnalyzer.Core.Services;
using LogAnalyzer.Dfir.Auth;
using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.Reporting;
using LogAnalyzer.UI.Services;
using LogAnalyzer.UI.Views;
using Microsoft.Win32;

namespace LogAnalyzer.UI.ViewModels
{
    /// <summary>
    /// „Setări”, the signature key of the reports made inside the application. What is written down about it (audit, page) is its fingerprint and where its files are: never the
    /// password, never the key. The password goes from the window that asks for it straight into <see cref="MakeSigningKeyAsync"/> and is kept nowhere.
    /// </summary>
    public sealed partial class SettingsViewModel
    {
        /// <summary>The key made on this visit to the page: its fingerprint, its two files and what to do with them; "" = none.</summary>
        [ObservableProperty] private string _newKeyText = "";

        /// <summary>The window that asks for the folder and the password; a test answers itself.</summary>
        internal Action<SettingsViewModel> AskForNewKey { get; set; } = page => SigningKeyWindow.Ask(page);

        /// <summary>Folders that are the operator's own.</summary>
        internal IReadOnlyList<string> PersonalFolders { get; set; } =
            [Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)];

        [RelayCommand]
        private void CreateSigningKey()
        {
            if (!LicenseGate.RequireWritable(out var refusal)) { SigningStatus = refusal; return; }
            AskForNewKey(this);
        }

        /// <summary>The folder of the chosen key: the public key, to be handed over, is there beside the private one.</summary>
        [RelayCommand]
        private void OpenKeyFolder() =>
            SigningStatus = Path.GetDirectoryName(Investigation.SigningKeyPath.Trim()) is { Length: > 0 } folder ? OpenFolder(folder)
                : "Nu este aleasă nicio cheie de semnare: creați una sau alegeți fișierul ei.";

        internal string OfferedKeyFolder() => ReportSignatureKeyFiles.OfferedFolder(PersonalFolders, KeyFolderProblem);

        private string? KeyFolderProblem(string folder) =>
            ReportSignatureKeyFiles.FolderProblem(folder, [_sources.BaseDirectory, _sources.CommonDirectory, _sources.DataDirectory]);

        /// <summary>A key is in use already: a new one takes its place, and that is said before it is made.</summary>
        internal string KeyInUseNote() => Investigation.SigningKeyPath.Trim() is { Length: > 0 } now
            ? $"Se folosește deja cheia „{now}”. Cheia nouă îi ia locul la semnare. Fișierul vechi nu se schimbă, iar rapoartele semnate cu el se verifică mai departe cu cheia lui publică."
            : "";

        /// <summary>
        /// Makes the key and saves the settings, so that the reports are signed from now on. Null = done (<see cref="NewKeyText"/> says what was made and <see cref="SigningStatus"/>
        /// whether the settings were saved); otherwise why there is no key and what to do. The two files are written as every file given to a person is: the sealed audit has their
        /// names and their folder before the disk does, without it nothing is written, and afterwards it has the SHA-256 of each and the medium they are on.
        /// </summary>
        /// <param name="folder">Where the key is kept; null = the person chooses it now, in the folder window of Windows.</param>
        internal async Task<string?> MakeSigningKeyAsync(string? folder, string password, string repeated)
        {
            if (!LicenseGate.RequireWritable(out var refusal)) return refusal;
            if (!string.Equals(password, repeated, StringComparison.Ordinal)) return "Cele două parole nu sunt la fel. Scrieți-le din nou.";
            if (PasswordRules.Check(password, OperatorIdentity.WhoDomainQualified) is { } weak) return UiSentence.Start(weak) + ". Scrieți altă parolă.";
            const string None = "Nu s-a creat nicio cheie: ";
            if (folder is null)
            {
                var dlg = new OpenFolderDialog { Title = "Folderul în care se păstrează cheia de semnare" };
                if (dlg.ShowDialog() != true) return None + "nu ați ales folderul în care se păstrează. Apăsați din nou „Creează cheia” și alegeți unul.";
                folder = dlg.FolderName;
            }
            if (KeyFolderProblem(folder) is { } notThere) return notThere;
            ReportSignatureKeyFiles key;
            try
            {
                key = await Task.Run(() => ReportSignatureKeyFiles.Prepare(folder, password));
                string[] files = [key.PrivatePath, key.PublicPath];
                if (await Task.Run(() => ExportAudit.RunBundle("", "cheie-semnare-rapoarte", Path.GetDirectoryName(key.PrivatePath)!, [.. files.Select(f => Path.GetFileName(f))],
                        () => { key.Write(password); return files; })) is { } notAudited)
                    return None + $"jurnalul de audit nu poate fi scris ({notAudited.Replace(ExportAudit.RefusedPrefix, "", StringComparison.Ordinal).TrimEnd('.')}). Anunțați administratorul, apoi încercați din nou.";
            }
            catch (Exception ex) when (IsKeyProblem(ex)) { return None + ErrorText.Of(ex) + KeyAdvice(ex); }
            AuthApp.Record("report.signing_key_new", $"amprenta={key.KeyId}; protejată cu parolă; drepturi numai pentru proprietar={(key.OwnerOnly ? "da" : "nu")}");
            Investigation.SigningKeyPath = key.PrivatePath;
            var trusted = Investigation.TrustedKeysText.TrimEnd();
            Investigation.TrustedKeysText = trusted.Length == 0 ? key.PublicKey : trusted + Environment.NewLine + key.PublicKey;   // the operator can verify the own reports
            NewKeyText = KeyInWords(key, Investigation.SignerName.Trim().Length > 0);
            SaveSigning();
            return null;
        }

        /// <summary>What to do: another folder helps only when the folder was the trouble, not when the system could not encrypt.</summary>
        internal static string KeyAdvice(Exception ex) => ex is IOException or UnauthorizedAccessException or SecurityException
            ? " Alegeți alt folder sau încercați din nou."
            : " Eroarea este a criptării din Windows, nu a folderului: închideți aplicația, reporniți calculatorul și încercați din nou. Dacă se repetă, anunțați administratorul stației.";

        private static bool IsKeyProblem(Exception ex) =>
            ex is IOException or UnauthorizedAccessException or CryptographicException or ArgumentException or NotSupportedException or SecurityException;

        internal static string KeyInWords(ReportSignatureKeyFiles key, bool signerWritten) => string.Join(Environment.NewLine, new[]
        {
            $"Cheia de semnare a fost creată. Amprenta ei: {key.KeyId}",
            $"Cheia privată, numai a dumneavoastră: {key.PrivatePath}",
            $"Cheia publică, pentru cei care primesc rapoarte: {key.PublicPath}",
            "Cine primește rapoarte are nevoie de cheia publică. Dați-i-o pe altă cale decât raportul și citiți-i amprenta, ca să o compare cu cea pe care o vede el.",
            key.OwnerOnly ? "" : "Pe acest suport Windows nu poate opri alte conturi să citească fișierul cheii private: îl apără numai parola. Țineți suportul încuiat.",
            signerWritten ? "" : "Câmpul „Semnatar” este gol, deci lângă semnătură se scrie numele contului Windows. Scrieți numele, apoi apăsați „Salvează setările semnăturii”.",
        }.Where(line => line.Length > 0));

        /// <summary>The fingerprint of every key in the field, to be compared with the one its owner reads out; what is not a public key is named, so it is not saved for one.</summary>
        public string TrustedKeysLine => KeysInWords(Investigation.TrustedKeysText);

        internal static string KeysInWords(string text)
        {
            var ids = text.Split(['\r', '\n', ';', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(ReportSignature.KeyIdOrNull).ToList();
            var good = ids.OfType<string>().ToList();
            var bad = ids.Select((id, i) => id is null ? i + 1 : 0).Where(i => i > 0).ToList();
            var lines = new List<string>();
            if (good.Count > 0) lines.Add((good.Count == 1 ? "Amprenta cheii: " : "Amprentele cheilor: ") + string.Join(", ", good) + ". Comparați cu amprenta spusă de proprietarul cheii.");
            if (bad.Count > 0)
                lines.Add($"{(bad.Count == 1 ? "Cheia" : "Cheile")} {string.Join(", ", bad)} din listă nu {(bad.Count == 1 ? "este o cheie publică" : "sunt chei publice")}: lipiți tot conținutul fișierului primit (cheie-publica-….txt).");
            return string.Join(" ", lines);
        }
    }
}
