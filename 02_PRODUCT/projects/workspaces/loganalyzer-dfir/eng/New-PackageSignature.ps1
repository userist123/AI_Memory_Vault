<#
.SYNOPSIS
  Semnează SHA256SUMS al unui pachet: scrie SHA256SUMS.p7s (CMS detașat, SHA-256, cu certificatul semnatarului). Numai PowerShell 7.

.PARAMETER CertificateThumbprint
  Certificat cu cheie privată din Cert:\CurrentUser\My, cu utilizarea „code signing”.

.PARAMETER Certificate
  Numai pentru teste: obiectul certificat, în locul căutării în magazin.

.PARAMETER TimestampUrl
  Serviciu de marcă temporală RFC 3161. Fără el semnătura nu are marcă temporală.

.PARAMETER TimestampTransport
  Numai pentru teste: primește cererea (octeți) și întoarce răspunsul, în locul apelului HTTP.
#>
[CmdletBinding(DefaultParameterSetName = 'Store')]
param(
    [Parameter(Mandatory)][string] $PackageDirectory,
    [Parameter(Mandatory, ParameterSetName = 'Store')][ValidatePattern('^[0-9A-Fa-f]{40}$')][string] $CertificateThumbprint,
    [Parameter(Mandatory, ParameterSetName = 'Object')][Security.Cryptography.X509Certificates.X509Certificate2] $Certificate,
    [string] $TimestampUrl,
    [scriptblock] $TimestampTransport
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
if ($PSVersionTable.PSVersion.Major -lt 7) { throw 'New-PackageSignature.ps1 cere PowerShell 7.' }
Import-Module ([IO.Path]::Combine($PSScriptRoot, 'install', 'LogAnalyzer.Installer.psm1')) -Force

$directory = (Resolve-Path -LiteralPath $PackageDirectory).ProviderPath
$manifestPath = [IO.Path]::Combine($directory, 'SHA256SUMS')
$signaturePath = [IO.Path]::Combine($directory, 'SHA256SUMS.p7s')
if (-not [IO.File]::Exists($manifestPath)) { throw "Lipsește SHA256SUMS din $directory." }
if ([IO.File]::Exists($signaturePath)) { throw "SHA256SUMS.p7s există deja în $directory; nu se suprascrie." }

if ($PSCmdlet.ParameterSetName -eq 'Store') {
    $found = @(Get-ChildItem -LiteralPath "Cert:\CurrentUser\My\$CertificateThumbprint" -ErrorAction SilentlyContinue)
    if ($found.Count -ne 1) { throw "Certificatul $CertificateThumbprint nu este în Cert:\CurrentUser\My." }
    $Certificate = $found[0]
}
if (-not $Certificate.HasPrivateKey) { throw 'Certificatul nu are cheie privată.' }
$usages = @($Certificate.Extensions | Where-Object { $_ -is [Security.Cryptography.X509Certificates.X509EnhancedKeyUsageExtension] } |
    ForEach-Object { $_.EnhancedKeyUsages } | ForEach-Object { $_.Value })
if ($usages -notcontains '1.3.6.1.5.5.7.3.3') { throw 'Certificatul nu are utilizarea „code signing” (1.3.6.1.5.5.7.3.3).' }

$bytes = [IO.File]::ReadAllBytes($manifestPath)
[void](ConvertFrom-LaHashManifest -Bytes $bytes)
$content = [Security.Cryptography.Pkcs.ContentInfo]::new([byte[]]$bytes)
$cms = [Security.Cryptography.Pkcs.SignedCms]::new($content, $true)
$signer = [Security.Cryptography.Pkcs.CmsSigner]::new($Certificate)
$signer.DigestAlgorithm = [Security.Cryptography.Oid]::new('2.16.840.1.101.3.4.2.1')
$signer.IncludeOption = [Security.Cryptography.X509Certificates.X509IncludeOption]::EndCertOnly
$cms.ComputeSignature($signer)

if ($TimestampUrl) {
    $request = [Security.Cryptography.Pkcs.Rfc3161TimestampRequest]::CreateFromSignerInfo(
        $cms.SignerInfos[0], [Security.Cryptography.HashAlgorithmName]::SHA256, $null, $null, $true, $null)
    $encoded = $request.Encode()
    if ($TimestampTransport) { $response = [byte[]](& $TimestampTransport $encoded) }
    else {
        $client = [Net.Http.HttpClient]::new()
        try {
            $client.Timeout = [TimeSpan]::FromSeconds(60)
            $body = [Net.Http.ByteArrayContent]::new($encoded)
            $body.Headers.ContentType = [Net.Http.Headers.MediaTypeHeaderValue]::new('application/timestamp-query')
            $reply = $client.PostAsync($TimestampUrl, $body).GetAwaiter().GetResult()
            [void]$reply.EnsureSuccessStatusCode()
            $response = $reply.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult()
        } finally { $client.Dispose() }
    }
    # ProcessResponse verifică răspunsul față de cerere (amprentă, nonce, semnătura serviciului) și aruncă excepție dacă nu corespunde.
    $consumed = 0
    $token = $request.ProcessResponse($response, [ref]$consumed)
    $cms.SignerInfos[0].AddUnsignedAttribute([Security.Cryptography.AsnEncodedData]::new(
            [Security.Cryptography.Oid]::new('1.2.840.113549.1.9.16.2.14'), $token.AsSignedCms().Encode()))
}

$signature = $cms.Encode()
# Nu se livrează o semnătură pe care instalatorul ar refuza-o.
$checked = Get-LaManifestSigner -ManifestBytes $bytes -SignatureBytes $signature
[IO.File]::WriteAllBytes($signaturePath, $signature)
$stamp = if ($TimestampUrl) { 'cu marcă temporală RFC 3161' } else { 'fără marcă temporală' }
Write-Host "SHA256SUMS.p7s scris ($stamp); semnatar $($checked.Subject), amprenta $($checked.Thumbprint)."
