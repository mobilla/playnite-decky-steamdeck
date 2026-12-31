param([Parameter(Mandatory)][string]$Tag, [switch]$DryRun)

$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/installer-manifest.ps1"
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
$releaseBase = "https://github.com/$env:GITHUB_REPOSITORY/releases"
$url = "$releaseBase/download/$Tag/PlayniteDeckyExtension.pext"
$manifestPath = (Resolve-Path 'installer.yaml').Path
git fetch --depth=1 --no-tags origin "refs/tags/$Tag"
if ($LASTEXITCODE -ne 0) { throw "Could not fetch $Tag." }
$project = git show 'FETCH_HEAD:playnite-PlayniteDecky/PlayniteDeckyExtension.csproj'
if ($LASTEXITCODE -ne 0) { throw "Could not read the Playnite project at $Tag." }
$sdk = ([xml]($project -join "`n")).SelectSingleNode('//PackageReference[@Include="PlayniteSDK"]/@Version')
if (!$sdk -or $sdk.Value -notmatch '^\[([0-9]+\.[0-9]+\.[0-9]+)\]$') { throw "Could not read the exact Playnite SDK version at $Tag." }
$sdkVersion = $Matches[1]
$original = Get-Content -LiteralPath $manifestPath -Raw
$manifest = Add-InstallerVersion $original $version $sdkVersion $date $url "$releaseBase/tag/$Tag"
if (($original -replace "`r`n", "`n").TrimEnd() -cne $manifest) {
    Set-Content -LiteralPath $manifestPath -Value "$manifest`n" -NoNewline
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
git ls-remote --exit-code --heads origin "refs/heads/$branch" | Out-Null
if ($LASTEXITCODE -eq 0) {
    git fetch --depth=1 --no-tags origin "refs/heads/$branch"
    if ($LASTEXITCODE -ne 0) { throw "Could not fetch $branch." }
    $existing = git show 'FETCH_HEAD:installer.yaml'
    if ($LASTEXITCODE -ne 0) { throw "Could not read installer.yaml from $branch." }
    if (($existing -join "`n").TrimEnd() -cne $manifest) { throw "$branch already has a different installer manifest." }
    "Open a pull request from ``$branch`` into ``main`` to publish the existing manifest update." >> $env:GITHUB_STEP_SUMMARY
    return
}
if ($LASTEXITCODE -ne 2) { throw "Could not check whether $branch exists." }
git switch -c $branch
if ($LASTEXITCODE -ne 0) { throw "Could not create $branch." }
git add -- installer.yaml
if ($LASTEXITCODE -ne 0) { throw 'Could not stage installer.yaml.' }
git -c user.name='github-actions[bot]' -c user.email='41898282+github-actions[bot]@users.noreply.github.com' commit -m "List Playnite Decky $Tag in installer manifest"
if ($LASTEXITCODE -ne 0) { throw 'Could not commit installer.yaml.' }
git push origin "HEAD:refs/heads/$branch"
if ($LASTEXITCODE -ne 0) { throw "Could not push $branch." }
"Open a pull request from ``$branch`` into ``main`` to publish the manifest update." >> $env:GITHUB_STEP_SUMMARY
