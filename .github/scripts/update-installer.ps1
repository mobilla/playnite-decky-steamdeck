param([Parameter(Mandatory)][string]$Tag, [switch]$DryRun)

$ErrorActionPreference = 'Stop'
if ($Tag -cnotmatch '^v(\d+\.\d+\.\d+)$') { throw 'Choose a stable vX.Y.Z release.' }
$version = $Matches[1]
$releaseJson = gh release view $Tag --repo $env:GITHUB_REPOSITORY --json tagName,isDraft,isPrerelease,publishedAt,assets
if ($LASTEXITCODE -ne 0) { throw "Could not read release $Tag." }
$release = $releaseJson | ConvertFrom-Json -DateKind String
$package = @($release.assets | Where-Object name -CEQ 'PlayniteDeckyExtension.pext')
if ($release.tagName -cne $Tag -or $release.isDraft -or $release.isPrerelease -or !$release.publishedAt -or $package.Count -ne 1) {
    throw "A published stable release with a Playnite package is required for $Tag."
}
$date = [DateTimeOffset]::Parse($release.publishedAt).UtcDateTime.ToString('yyyy-MM-dd')
$url = "https://github.com/$env:GITHUB_REPOSITORY/releases/download/$Tag/PlayniteDeckyExtension.pext"
$manifestPath = (Resolve-Path 'installer.yaml').Path
$manifest = (Get-Content -LiteralPath $manifestPath -Raw).TrimEnd()
if ($manifest -notmatch ('(?m)^  - Version: ' + [regex]::Escape($version) + '$')) {
    $manifest = $manifest -replace '(?m)^Packages: \[\]$', 'Packages:'
    $manifest += "`n  - Version: $version`n    RequiredApiVersion: 6.16.0`n    ReleaseDate: $date`n    PackageUrl: $url`n    Changelog:`n      - See the release notes at https://github.com/$env:GITHUB_REPOSITORY/releases/tag/$Tag."
    Set-Content -LiteralPath $manifestPath -Value $manifest
}

$toolbox = & "$PSScriptRoot/get-toolbox.ps1"
for ($attempt = 1; $attempt -le 4; $attempt++) {
    $process = Start-Process -FilePath $toolbox -ArgumentList @('verify', 'installer', "`"$manifestPath`"") -NoNewWindow -Wait -PassThru
    if ($process.ExitCode -eq 0) { break }
    if ($attempt -eq 4) { throw 'Toolbox failed to verify the installer manifest.' }
    Start-Sleep -Seconds 15
}

if ($DryRun) { Get-Content -LiteralPath $manifestPath; return }
git diff --quiet -- installer.yaml
if ($LASTEXITCODE -eq 0) { return }
if ($LASTEXITCODE -ne 1) { throw 'Could not check the installer manifest diff.' }
$branch = "release/$Tag"
git switch -c $branch
if ($LASTEXITCODE -ne 0) { throw "Could not create $branch." }
git add -- installer.yaml
if ($LASTEXITCODE -ne 0) { throw 'Could not stage installer.yaml.' }
git -c user.name='github-actions[bot]' -c user.email='41898282+github-actions[bot]@users.noreply.github.com' commit -m "List Playnite Decky $Tag in installer manifest"
if ($LASTEXITCODE -ne 0) { throw 'Could not commit installer.yaml.' }
git push origin "HEAD:refs/heads/$branch"
if ($LASTEXITCODE -ne 0) { throw "Could not push $branch." }
"Open a pull request from ``$branch`` into ``main`` to publish the manifest update." >> $env:GITHUB_STEP_SUMMARY
