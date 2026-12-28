# Builds the Decky plugin and installs it on a Steam Deck over SSH.
# One-time Deck setup is in README.md under "Development".
param(
    [string]$DeckHost = 'steamdeck',
    [string]$DeckUser = 'deck'
)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false

function Assert-Success($step) {
    if ($LASTEXITCODE -ne 0) { throw "$step failed (exit code $LASTEXITCODE)." }
}

$source = Join-Path $PSScriptRoot 'decky-PlayniteDecky'
Push-Location $source
try {
    if (-not (Test-Path node_modules)) {
        npx -y pnpm@12 install --frozen-lockfile
        Assert-Success 'Dependency install'
    }
    npm run build
    Assert-Success 'Build'
}
finally { Pop-Location }

# Stage only what the plugin needs, under its installed folder name.
$stage = Join-Path ([IO.Path]::GetTempPath()) "playnite-decky-deploy-$PID"
$plugin = Join-Path $stage 'playnite-decky'
$archive = Join-Path $stage 'playnite-decky.tar.gz'
try {
    $files = @('plugin.json', 'package.json', 'main.py', 'dist/index.js')
    $files += Get-ChildItem (Join-Path $source 'backend') -Recurse -Filter *.py |
        ForEach-Object { $_.FullName.Substring($source.Length + 1) }
    foreach ($file in $files) {
        $target = Join-Path $plugin $file
        New-Item -ItemType Directory -Force (Split-Path $target) | Out-Null
        Copy-Item (Join-Path $source $file) $target
    }
    tar -czf $archive -C $stage playnite-decky
    Assert-Success 'Archive'

    scp $archive "${DeckUser}@${DeckHost}:/tmp/playnite-decky.tar.gz"
    Assert-Success 'Copy to the Deck'

    $install = 'cd /home/deck/homebrew/plugins && sudo rm -rf playnite-decky && ' +
        'sudo tar -xzf /tmp/playnite-decky.tar.gz && sudo chmod -R a+rX playnite-decky && ' +
        'sudo systemctl restart plugin_loader && rm /tmp/playnite-decky.tar.gz'
    ssh -t "${DeckUser}@${DeckHost}" $install
    Assert-Success 'Install on the Deck'
}
finally {
    Remove-Item -Recurse -Force $stage -ErrorAction SilentlyContinue
}
Write-Host "Deployed to $DeckHost. Reopen the Quick Access menu to load the new build."
