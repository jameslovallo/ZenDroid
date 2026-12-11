#requires -Version 5.1
<#
.SYNOPSIS
Authenticode-signs and verifies a published Windows executable.

.DESCRIPTION
Uses a PFX file and the CODE_SIGNING_PFX_PASSWORD environment variable by default,
so the password does not need to be passed on the command line in CI.

The PFX is expected to be a temporary file in CI. Keep the real PFX out of source
control and delete temporary copies after signing.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string]$Path,

    [Parameter(Mandatory)]
    [string]$PfxPath,

    [string]$PfxPassword = $env:CODE_SIGNING_PFX_PASSWORD,

    [string]$TimestampUrl = 'http://timestamp.digicert.com'
)

$ErrorActionPreference = 'Stop'

function Get-SignToolPath {
    $command = Get-Command signtool.exe -ErrorAction SilentlyContinue
    if ($command) { return $command.Source }

    $roots = @(
        (Join-Path $env:USERPROFILE '.nuget\packages\microsoft.windows.sdk.buildtools'),
        (Join-Path ${env:ProgramFiles(x86)} 'Windows Kits\10\bin'),
        (Join-Path $env:ProgramFiles 'Windows Kits\10\bin')
    ) | Where-Object { $_ -and (Test-Path -LiteralPath $_) }

    foreach ($root in $roots) {
        $found = Get-ChildItem -LiteralPath $root -Recurse -Filter signtool.exe -ErrorAction SilentlyContinue |
            Where-Object { $_.FullName -match '\\x64\\signtool\.exe$' } |
            Sort-Object FullName -Descending |
            Select-Object -First 1
        if ($found) { return $found.FullName }
    }

    throw 'signtool.exe not found. Install the Windows SDK or restore Microsoft.Windows.SDK.BuildTools.'
}

if (-not $PfxPassword) {
    throw 'PfxPassword is required. Pass -PfxPassword or set CODE_SIGNING_PFX_PASSWORD.'
}
if (-not (Test-Path -LiteralPath $Path)) { throw "File not found: $Path" }
if (-not (Test-Path -LiteralPath $PfxPath)) { throw "PFX not found: $PfxPath" }

$file = (Resolve-Path -LiteralPath $Path).Path
$pfx = (Resolve-Path -LiteralPath $PfxPath).Path
$signtool = Get-SignToolPath

Write-Host "Signing $file"
& $signtool sign /fd SHA256 /td SHA256 /tr $TimestampUrl /f $pfx /p $PfxPassword $file
if ($LASTEXITCODE -ne 0) { throw "signtool sign failed ($LASTEXITCODE)" }

& $signtool verify /pa /all $file
if ($LASTEXITCODE -ne 0) { throw "signtool verify failed ($LASTEXITCODE)" }

$signature = Get-AuthenticodeSignature -LiteralPath $file
if ($signature.Status -ne 'Valid') {
    throw "Signature status is $($signature.Status), not Valid."
}

Write-Host "Signed and verified: $file"
