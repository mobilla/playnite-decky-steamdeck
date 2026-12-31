$ErrorActionPreference = 'Stop'
$version = '10.68'
$sha256 = 'c452afea2dfe5029ca65f9b81a18db2e2a7087c67031cd9df59e8a64f7eb4d10'
$directory = Join-Path $env:RUNNER_TEMP "Playnite-$version"
$archive = "$directory.7z"
Invoke-WebRequest -Uri "https://github.com/JosefNemec/Playnite/releases/download/$version/$version.7z" -OutFile $archive
if ((Get-FileHash -Algorithm SHA256 -LiteralPath $archive).Hash -ne $sha256) {
    throw "Playnite $version download failed SHA-256 verification."
}
7z x $archive "-o$directory" -y | Out-Host
if ($LASTEXITCODE -ne 0) { throw "Could not extract Playnite $version." }
$toolbox = @(Get-ChildItem -LiteralPath $directory -Recurse -Filter Toolbox.exe)
if ($toolbox.Count -ne 1) { throw "Expected one Toolbox.exe in Playnite $version." }
$toolbox[0].FullName
