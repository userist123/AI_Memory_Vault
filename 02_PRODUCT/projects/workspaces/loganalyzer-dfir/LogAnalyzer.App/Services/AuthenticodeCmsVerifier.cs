using System;
using System.Linq;
using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using LogAnalyzer.Dfir.Integrity;

namespace LogAnalyzer.UI.Services
{
    /// <summary>
    /// The CMS part of the release signature check: the PKCS#7 of an Authenticode signature has exactly one signer, signs SPC_INDIRECT_DATA with a
    /// SHA-2 digest and its signature is mathematically correct for the certificate it carries. No chain is built and nothing is downloaded: who the
    /// signer is, is decided by the pinned thumbprint.
    /// </summary>
    public sealed class AuthenticodeCmsVerifier : IAuthenticodeCmsVerifier
    {
        public static AuthenticodeCmsVerifier Instance { get; } = new();

        private const string ContentTypeAttributeOid = "1.2.840.113549.1.9.3";
        private static readonly string[] Sha2 = ["2.16.840.1.101.3.4.2.1", "2.16.840.1.101.3.4.2.2", "2.16.840.1.101.3.4.2.3"];

        public AuthenticodeCms Verify(byte[] pkcs7)
        {
            try
            {
                var signed = new SignedCms();
                signed.Decode(pkcs7);
                if (signed.ContentInfo.ContentType.Value != EmbeddedSignature.SpcIndirectDataOid) return No("conținutul semnat nu este o semnătură de executabil");
                if (signed.SignerInfos.Count != 1) return No("semnătura trebuie să aibă exact un semnatar");
                var signer = signed.SignerInfos[0];
                if (signer.SignerIdentifier.Type == SubjectIdentifierType.NoSignature || signer.Certificate is null) return No("semnătura nu conține certificatul semnatarului");
                if (!Sha2.Contains(signer.DigestAlgorithm.Value)) return No("semnătura folosește un algoritm de amprentă neacceptat (numai SHA-256, SHA-384 sau SHA-512)");
                // The signed attribute, not only the unsigned header, must say what was signed (another kind of signature of the same key is not accepted).
                var types = signer.SignedAttributes.Cast<CryptographicAttributeObject>().Where(a => a.Oid.Value == ContentTypeAttributeOid).ToList();
                if (types.Count != 1 || types[0].Values.Count != 1 || !IsSpc(types[0]))
                    return No("atributul semnat „tip de conținut” lipsește sau nu corespunde");
                signer.CheckSignature(verifySignatureOnly: true);
                using var certificate = System.Security.Cryptography.X509Certificates.X509CertificateLoader.LoadCertificate(signer.Certificate.RawData);
                return new AuthenticodeCms(true, signed.ContentInfo.Content, certificate.Thumbprint,
                    certificate.GetNameInfo(System.Security.Cryptography.X509Certificates.X509NameType.SimpleName, false));
            }
            catch (Exception ex) { return No($"semnătura nu a putut fi verificată ({ex.GetType().Name})"); }
        }

        private static bool IsSpc(CryptographicAttributeObject attribute)
        {
            var type = new Pkcs9ContentType();
            type.CopyFrom(attribute.Values[0]);
            return type.ContentType.Value == EmbeddedSignature.SpcIndirectDataOid;
        }

        private static AuthenticodeCms No(string detail) => new(false, Detail: detail);
    }
}
