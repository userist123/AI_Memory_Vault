using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;
using LogAnalyzer.Dfir.Integrity;

namespace LogAnalyzer.Dfir.Windows.Native;

public static partial class Authenticode
{
    private const uint WTD_REVOCATION_CHECK_NONE = 0x10;

    /// <summary>
    /// Release signature self-check: the EMBEDDED signature of <paramref name="path"/> only (a catalog signature does not count) and the
    /// certificate that signed it, taken from the same WinVerifyTrust state. No revocation check and cache-only retrieval: no network traffic.
    /// Expiry and time stamps are whatever WinVerifyTrust decides; a missing chain is answered separately, because the application's own check of the
    /// signature (EmbeddedSignature) decides then, with the pinned certificate.
    /// </summary>
    public static SignatureCheck VerifyOwnExecutable(string path)
    {
        var file = new WINTRUST_FILE_INFO { cbStruct = (uint)Marshal.SizeOf<WINTRUST_FILE_INFO>(), pcwszFilePath = path };
        IntPtr pFile = Marshal.AllocHGlobal(Marshal.SizeOf<WINTRUST_FILE_INFO>());
        try
        {
            Marshal.StructureToPtr(file, pFile, false);
            var data = NewData(WTD_CHOICE_FILE, pFile);
            data.dwProvFlags |= WTD_REVOCATION_CHECK_NONE;
            var action = GenericVerifyV2;
            int result = WinVerifyTrust(new IntPtr(-1), ref action, ref data);
            try
            {
                if (result != 0) return new SignatureCheck(StateOf(result), Detail: Describe(result));
                using var signer = SignerFromState(data.hWVTStateData);
                return signer is null
                    ? new SignatureCheck(SignatureState.Unknown, Detail: "certificatul semnatarului nu poate fi citit")
                    : new SignatureCheck(SignatureState.Valid, signer.Thumbprint, signer.GetNameInfo(X509NameType.SimpleName, false));
            }
            finally
            {
                data.dwStateAction = WTD_STATEACTION_CLOSE;
                WinVerifyTrust(new IntPtr(-1), ref action, ref data);
            }
        }
        finally
        {
            Marshal.DestroyStructure<WINTRUST_FILE_INFO>(pFile);
            Marshal.FreeHGlobal(pFile);
        }
    }

    private static SignatureState StateOf(int hr) => hr switch
    {
        TRUST_E_NOSIGNATURE => SignatureState.Unsigned,
        unchecked((int)0x80096010) => SignatureState.Invalid,                     // TRUST_E_BAD_DIGEST
        unchecked((int)0x800B0109) or unchecked((int)0x800B010A) => SignatureState.ChainNotInstalled,   // CERT_E_UNTRUSTEDROOT, CERT_E_CHAINING
        unchecked((int)0x800B0101) => SignatureState.Expired,                                             // CERT_E_EXPIRED
        unchecked((int)0x800B0111) or unchecked((int)0x800B0004) => SignatureState.Untrusted,             // explicit distrust, subject not trusted
        _ => SignatureState.Unknown,
    };

    /// <summary>The leaf certificate of the first signer that WinVerifyTrust has just verified; null when it cannot be read.</summary>
    private static X509Certificate2? SignerFromState(IntPtr stateData)
    {
        if (stateData == IntPtr.Zero) return null;
        var provider = WTHelperProvDataFromStateData(stateData);
        if (provider == IntPtr.Zero) return null;
        var signer = WTHelperGetProvSignerFromChain(provider, 0, false, 0);
        if (signer == IntPtr.Zero) return null;
        var providerCert = WTHelperGetProvCertFromChain(signer, 0);
        if (providerCert == IntPtr.Zero) return null;
        // CRYPT_PROVIDER_CERT: DWORD cbStruct; PCCERT_CONTEXT pCert (pointer aligned).
        var context = Marshal.ReadIntPtr(providerCert, IntPtr.Size);
        return context == IntPtr.Zero ? null : new X509Certificate2(context);     // duplicates the context
    }

    [DllImport("wintrust.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern IntPtr WTHelperProvDataFromStateData(IntPtr hStateData);

    [DllImport("wintrust.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern IntPtr WTHelperGetProvSignerFromChain(IntPtr pProvData, uint idxSigner, [MarshalAs(UnmanagedType.Bool)] bool fCounterSigner, uint idxCounterSigner);

    [DllImport("wintrust.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern IntPtr WTHelperGetProvCertFromChain(IntPtr pSgnr, uint idxCert);
}
