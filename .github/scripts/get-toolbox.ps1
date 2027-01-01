$ErrorActionPreference = 'Stop'
$archive = Join-Path $env:RUNNER_TEMP 'playnite-10.68.7z'
$expected = 'c452afea2dfe5029ca65f9b81a18db2e2a7087c67031cd9df59e8a64f7eb4d10'
$url = 'https://github.com/JosefNemec/Playnite/releases/download/10.68/10.68.7z'
if (-not (Test-Path -LiteralPath $archive)) {
    Invoke-WebRequest -Uri $url -OutFile $archive
}
if ((Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash -ne $expected) {
    throw 'The Playnite 10.68 archive does not match its pinned SHA-256.'
}
$directory = Join-Path $env:RUNNER_TEMP "playnite-$([guid]::NewGuid())"
New-Item -ItemType Directory -Path $directory | Out-Null
tar.exe -xf $archive -C $directory
if ($LASTEXITCODE -ne 0) { throw 'Could not extract the Playnite archive.' }
$toolbox = Join-Path $directory 'Toolbox.exe'
if (-not (Test-Path -LiteralPath $toolbox)) { throw 'Toolbox.exe is missing.' }
$toolbox
