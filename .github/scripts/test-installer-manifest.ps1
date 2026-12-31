$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/installer-manifest.ps1"
$arguments = @('1.0.0', '6.16.0', '2026-12-30', 'https://example.invalid/package.pext', 'https://example.invalid/release')
$empty = "AddonId: 8e2f1c6e-6a6a-4f0d-9b5c-7a0d1f8b2c44`r`nPackages: []`r`n"
$manifest = Add-InstallerVersion $empty @arguments
if (!$manifest.Contains('RequiredApiVersion: 6.16.0') -or $manifest.Contains('Packages: []')) {
    throw 'The first package entry was not written correctly.'
}
$again = Add-InstallerVersion ($manifest -replace "`n", "`r`n") @arguments
if ($again -cne $manifest) { throw 'A CRLF manifest gained a duplicate package.' }
