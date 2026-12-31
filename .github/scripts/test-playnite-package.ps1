param([Parameter(Mandatory)][string]$Package, [Parameter(Mandatory)][string]$Playnite, [Parameter(Mandatory)][string]$Version)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression.FileSystem
$packageDirectory = Join-Path (Split-Path $Package) ([Guid]::NewGuid().ToString('N'))
[IO.Compression.ZipFile]::ExtractToDirectory($Package, $packageDirectory)
$hostJson = [Reflection.Assembly]::LoadFrom((Join-Path $Playnite 'Newtonsoft.Json.dll'))
[void][Reflection.Assembly]::LoadFrom((Join-Path $Playnite 'Playnite.SDK.dll'))
[void][Reflection.Assembly]::LoadFrom((Join-Path $Playnite 'System.ValueTuple.dll'))
$extension = [Reflection.Assembly]::LoadFrom((Join-Path $packageDirectory 'PlayniteDeckyExtension.dll'))
[void]$extension.GetTypes()
if ($extension.GetName().Version -ne [Version]"$Version.0") { throw 'The packaged assembly version does not match the extension manifest.' }
$inputType = $extension.GetType('PlayniteDeckyExtension.Services.JsonInput', $true)
$parse = $inputType.GetMethod('ReadObject', [Reflection.BindingFlags]'Static, NonPublic')
$dates = [Enum]::ToObject($parse.GetParameters()[1].ParameterType, 0)
$value = $parse.Invoke($null, @('{"name":"test"}', $dates))
if ($value.GetType().Assembly -ne $hostJson -or $value.ToString() -notmatch '"name": "test"') {
    throw 'Packaged JSON parsing did not use the Playnite assembly.'
}
$nested = ('{"child":' * 40) + 'null' + ('}' * 40)
try {
    [void]$parse.Invoke($null, @($nested, $dates))
    throw 'Packaged JSON parsing did not enforce the depth limit.'
} catch {
    if ($_.Exception.InnerException.GetType().FullName -ne 'Newtonsoft.Json.JsonReaderException') { throw }
}

$settingsType = $extension.GetType('PlayniteDeckyExtension.PluginSettings', $true)
$runtime = [Reflection.Assembly]::LoadFrom((Join-Path $Playnite 'Playnite.dll'))
$serialization = $runtime.GetType('Playnite.Common.Serialization', $true)
$settings = $serialization.GetMethod('FromJson').MakeGenericMethod($settingsType).Invoke($null, @('{"BearerToken":"obsolete"}'))
$legacy = $settingsType.GetProperty('HadLegacyToken', [Reflection.BindingFlags]'Instance, NonPublic')
$converters = [Array]::CreateInstance($hostJson.GetType('Newtonsoft.Json.JsonConverter', $true), 0)
$serialized = $serialization.GetMethod('ToJson').Invoke($null, @($settings, $false, $converters))
if (!$legacy.GetValue($settings) -or $serialized -match 'BearerToken|obsolete') {
    throw 'Playnite settings serialization did not migrate the legacy token.'
}
