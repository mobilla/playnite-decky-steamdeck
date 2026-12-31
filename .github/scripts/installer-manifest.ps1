function Add-InstallerVersion([string]$Manifest, [string]$Version, [string]$SdkVersion, [string]$Date, [string]$Url, [string]$ReleaseUrl) {
    $Manifest = ($Manifest -replace "`r`n", "`n").TrimEnd()
    if ($Manifest -match ('(?m)^  - Version: ' + [regex]::Escape($Version) + '$')) { return $Manifest }

    $Manifest = $Manifest -replace '(?m)^Packages: \[\]$', 'Packages:'
    return $Manifest + "`n  - Version: $Version`n    RequiredApiVersion: $SdkVersion`n    ReleaseDate: $Date`n    PackageUrl: $Url`n    Changelog:`n      - See the release notes at $ReleaseUrl."
}
