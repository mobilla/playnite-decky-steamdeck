param([Parameter(Mandatory)][string]$Tag)

$ErrorActionPreference = 'Stop'
if ($Tag -cnotmatch '^v(\d+\.\d+\.\d+)(-rc[1-9]\d*)?$') {
    throw "Use vX.Y.Z or vX.Y.Z-rcN for a release tag."
}
$version = $Matches[1]
$toolbox = & "$PSScriptRoot/get-toolbox.ps1"
$work = (New-Item -ItemType Directory (Join-Path $env:RUNNER_TEMP ([Guid]::NewGuid().ToString('N')))).FullName
$staging = New-Item -ItemType Directory (Join-Path $work 'playnite-package')
$output = New-Item -ItemType Directory (Join-Path $work 'playnite-toolbox-output')
$release = (New-Item -ItemType Directory -Force release).FullName
# Toolbox excludes framework and Playnite-provided assemblies, including Newtonsoft.Json and System.ValueTuple.
$files = @('extension.yaml', 'PlayniteDeckyExtension.dll', 'setup-windows.ps1')
foreach ($file in $files) {
    Copy-Item -LiteralPath "playnite-PlayniteDecky/bin/Release/net462/$file" -Destination $staging.FullName
}
$process = Start-Process -FilePath $toolbox -ArgumentList @('pack', "`"$($staging.FullName)`"", "`"$($output.FullName)`"") -NoNewWindow -Wait -PassThru
if ($process.ExitCode -ne 0) { throw 'Toolbox failed to pack the Playnite extension.' }
$packages = @(Get-ChildItem -LiteralPath $output.FullName -Filter '*.pext')
if ($packages.Count -ne 1) { throw 'Expected exactly one Playnite package.' }
$package = Join-Path $release 'PlayniteDeckyExtension.pext'
Copy-Item -LiteralPath $packages[0].FullName -Destination $package

$zip = [System.IO.Compression.ZipFile]::OpenRead($package)
try {
    if (Compare-Object ($files | Sort-Object) ($zip.Entries.FullName | Sort-Object)) {
        throw 'Unexpected files in the Playnite package.'
    }
    $reader = [System.IO.StreamReader]::new($zip.GetEntry('extension.yaml').Open())
    try { $manifest = $reader.ReadToEnd() } finally { $reader.Dispose() }
    if ($manifest -cnotmatch ('(?m)^Version:\s*' + [regex]::Escape($version) + '\s*$')) {
        throw "The packed extension version does not match $Tag. Update extension.yaml on main before tagging."
    }
} finally {
    $zip.Dispose()
}

Copy-Item -LiteralPath $package -Destination $work
$windowsPowerShell = Join-Path ([Environment]::GetFolderPath('SystemX86')) 'WindowsPowerShell/v1.0/powershell.exe'
& $windowsPowerShell -NoProfile -NonInteractive -ExecutionPolicy Bypass -File "$PSScriptRoot/test-playnite-package.ps1" `
    -Package (Join-Path $work 'PlayniteDeckyExtension.pext') -Playnite (Split-Path $toolbox) -Version $version
if ($LASTEXITCODE -ne 0) { throw 'The packaged extension could not load with the Playnite assemblies.' }
