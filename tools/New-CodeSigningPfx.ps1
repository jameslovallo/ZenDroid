#requires -Version 5.1
<#
.SYNOPSIS
Creates a self-signed code-signing certificate and exports a PFX for local testing.

.DESCRIPTION
This is for development and for testing the signing pipeline. A self-signed
certificate is not trusted on other machines and does not satisfy SmartScreen or
Smart App Control. Use a certificate issued by a publicly trusted CA for releases.

The script writes:
  <BaseName>.pfx          private key + certificate
  <BaseName>.cer          public certificate
  <BaseName>.pfx.base64   base64 text for the CODE_SIGNING_PFX_BASE64 GitHub secret

Keep the PFX and its password out of source control. Move them to secure storage
after adding the GitHub environment secrets.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string]$Subject,

    [string]$OutputDirectory = (Join-Path $env:USERPROFILE 'CodeSigning'),

    [string]$BaseName = 'zendroid-codesign',

    [ValidateRange(1, 10)]
    [int]$Years = 2,

    [SecureString]$Password
)

$ErrorActionPreference = 'Stop'

if (-not $Password) {
    $Password = Read-Host -AsSecureString "Enter a strong password for $BaseName.pfx"
}

New-Item -ItemType Directory -Path $OutputDirectory -Force | Out-Null

$pfxPath = Join-Path $OutputDirectory "$BaseName.pfx"
$cerPath = Join-Path $OutputDirectory "$BaseName.cer"
$base64Path = Join-Path $OutputDirectory "$BaseName.pfx.base64"

foreach ($path in @($pfxPath, $cerPath, $base64Path)) {
    if (Test-Path -LiteralPath $path) {
        throw "Refusing to overwrite existing $path. Move it first or choose another -BaseName."
    }
}

$cert = New-SelfSignedCertificate `
    -Type CodeSigningCert `
    -Subject $Subject `
    -KeyAlgorithm RSA `
    -KeyLength 3072 `
    -HashAlgorithm SHA256 `
    -KeyUsage DigitalSignature `
    -KeyExportPolicy Exportable `
    -CertStoreLocation Cert:\CurrentUser\My `
    -NotAfter (Get-Date).AddYears($Years)

try {
    Export-PfxCertificate -Cert $cert -FilePath $pfxPath -Password $Password | Out-Null
    Export-Certificate -Cert $cert -FilePath $cerPath | Out-Null

    $base64 = [Convert]::ToBase64String([IO.File]::ReadAllBytes($pfxPath))
    Set-Content -LiteralPath $base64Path -Value $base64 -NoNewline -Encoding ascii
}
catch {
    Remove-Item -LiteralPath $pfxPath, $cerPath, $base64Path -Force -ErrorAction SilentlyContinue
    throw
}

Write-Host "Certificate thumbprint: $($cert.Thumbprint)"
Write-Host "PFX:                 $pfxPath"
Write-Host "Public certificate:  $cerPath"
Write-Host "Base64 for GitHub:   $base64Path"
Write-Host ''
Write-Host 'Next steps:'
Write-Host '  1. Add CODE_SIGNING_PFX_BASE64 from the .base64 file to the release environment.'
Write-Host '  2. Add CODE_SIGNING_PFX_PASSWORD with the password you just entered.'
Write-Host '  3. Delete the .pfx and .base64 files, or move them to secure offline storage.'
Write-Host ''
Write-Warning 'Self-signed certificates do not establish trust on other machines. Use a CA-issued certificate for public releases.'
