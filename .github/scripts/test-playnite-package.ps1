$ErrorActionPreference = 'Stop'
if ([Environment]::Is64BitProcess) { throw 'Use 32-bit Windows PowerShell.' }

$package = (Resolve-Path 'release/PlayniteDeckyExtension.pext').Path
Add-Type -AssemblyName System.IO.Compression.FileSystem
$archive = [IO.Compression.ZipFile]::OpenRead($package)
$expected = @('extension.yaml', 'PlayniteDeckyExtension.dll', 'setup-windows.ps1')
try {
    if (Compare-Object $expected @($archive.Entries.FullName)) {
        throw 'The Toolbox package contains an unexpected file list.'
    }
    $directory = Join-Path $env:RUNNER_TEMP "extension-$([guid]::NewGuid())"
    [IO.Compression.ZipFileExtensions]::ExtractToDirectory($archive, $directory)
} finally {
    $archive.Dispose()
}

$playnite = Split-Path -Parent $env:PLAYNITE_TOOLBOX
foreach ($library in @('Newtonsoft.Json.dll', 'System.ValueTuple.dll', 'Playnite.SDK.dll', 'Playnite.dll')) {
    [void][Reflection.Assembly]::LoadFrom((Join-Path $playnite $library))
}
$addon = [Reflection.Assembly]::LoadFrom((Join-Path $directory 'PlayniteDeckyExtension.dll'))
[void]$addon.GetTypes()
$setupHash = ($addon.GetCustomAttributes([Reflection.AssemblyMetadataAttribute], $false) |
    Where-Object Key -eq 'WindowsSetupSha256').Value
if ((Get-FileHash -LiteralPath (Join-Path $directory 'setup-windows.ps1')).Hash -ne $setupHash) {
    throw 'The packaged setup script does not match the hash compiled into the extension.'
}

$manifest = Get-Content -Raw -LiteralPath (Join-Path $directory 'extension.yaml')
if ($manifest -notmatch '(?m)^Version: ([0-9]+\.[0-9]+\.[0-9]+)\r?$') {
    throw 'The packaged extension is missing a valid Version.'
}
$version = $Matches[1]
if ($env:GITHUB_REF_TYPE -eq 'tag' -and
    $env:GITHUB_REF_NAME -cnotmatch "^v$([regex]::Escape($version))(-rc\.?[1-9][0-9]*)?$") {
    throw "Tag $env:GITHUB_REF_NAME does not match packaged version $version."
}
$decky = [IO.Compression.ZipFile]::OpenRead((Resolve-Path 'release/playnite-decky.zip').Path)
try {
    $reader = [IO.StreamReader]::new($decky.GetEntry('playnite-decky/package.json').Open())
    try { $deckVersion = ($reader.ReadToEnd() | ConvertFrom-Json).version }
    finally { $reader.Dispose() }
} finally {
    $decky.Dispose()
}
if ($deckVersion -ne $version -or $addon.GetName().Version.ToString(3) -ne $version) {
    throw 'Playnite, Decky and DLL versions must agree.'
}

$settingsType = $addon.GetType('PlayniteDeckyExtension.PluginSettings', $true)
$serializer = [Playnite.Common.Serialization].GetMethod('FromJson').MakeGenericMethod($settingsType)
$settings = $serializer.Invoke($null, @('{"ApiPort":19822,"MatchMonitor":false}'))
$tuple = [ValueTuple[int,int]]::new($settings.ApiPort, 19822)
if ($tuple.Item1 -ne $tuple.Item2 -or $settings.MatchMonitor) {
    throw 'Playnite dependency and settings compatibility check failed.'
}
