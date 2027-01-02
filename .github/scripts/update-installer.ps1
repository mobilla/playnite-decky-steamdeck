$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true

$tag = $env:RELEASE_TAG
if ($tag -cnotmatch '^v((0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*))$') {
    throw 'The installer manifest requires a stable vX.Y.Z tag.'
}
$version = $Matches[1]
$release = gh release view $tag --json isDraft,isPrerelease,isImmutable,publishedAt,assets | ConvertFrom-Json
if ($release.isDraft -or $release.isPrerelease -or -not $release.publishedAt -or
    $release.assets.name -cnotcontains 'PlayniteDeckyExtension.pext') {
    throw "$tag must be a published stable release containing PlayniteDeckyExtension.pext."
}
$dryRun = $env:DRY_RUN -eq 'true'
if (-not $dryRun -and -not $release.isImmutable) {
    throw 'Enable immutable releases before publishing a release for Playnite updates.'
}

$project = [xml](git show "${tag}:playnite-PlayniteDecky/PlayniteDeckyExtension.csproj" | Out-String)
$sdk = ([string]($project.Project.ItemGroup.PackageReference | Where-Object Include -eq 'PlayniteSDK').Version).Trim([char[]]'[]')
$extension = git show "${tag}:playnite-PlayniteDecky/extension.yaml" | Out-String
if ($sdk -notmatch '^\d+\.\d+(\.\d+)?$' -or
    $extension -notmatch '(?m)^Id: ([0-9a-fA-F-]{36})\r?$') {
    throw 'Cannot read the SDK version or add-on ID from the tag.'
}
$addonId = $Matches[1]
$date = ([DateTimeOffset]$release.publishedAt).UtcDateTime.ToString('yyyy-MM-dd')
$branch = "release/$tag"
if (-not $dryRun) {
    $remoteBranch = git branch --remotes --list "origin/$branch"
    if ($remoteBranch) {
        git switch --track "origin/$branch"
        git -c user.name=github-actions[bot] -c user.email=41898282+github-actions[bot]@users.noreply.github.com merge --no-edit origin/main
    } else {
        git switch --create $branch
    }
}

$path = (Resolve-Path 'playnite-installer.yaml').Path
$manifest = (Get-Content -LiteralPath $path -Raw).Replace("`r`n", "`n").TrimEnd()
$header = "AddonId: $addonId`nPackages:"
if ($manifest -ceq "$header []") {
    $manifest = $header
} elseif (-not $manifest.StartsWith("$header`n", [StringComparison]::Ordinal)) {
    throw 'The installer manifest has a different add-on ID or an unexpected format.'
}
$entry = @"
  - Version: $version
    RequiredApiVersion: $sdk
    ReleaseDate: $date
    PackageUrl: https://github.com/$env:GH_REPO/releases/download/$tag/PlayniteDeckyExtension.pext
    Changelog:
      - See the GitHub release notes for changes.
"@
$oldEntry = "(?ms)^  - Version: $([regex]::Escape($version))`$(?:\n.*?)(?=^  - Version: |\z)"
$previous = [regex]::Matches($manifest, $oldEntry)
if ($previous.Count -gt 1) { throw "Duplicate installer entries for $version." }
if ($previous.Count -eq 1) {
    $old = $previous[0]
    $manifest = $manifest.Remove($old.Index, $old.Length).Insert($old.Index, "$entry`n").TrimEnd()
} else {
    $manifest += "`n$entry"
}
[IO.File]::WriteAllText($path, "$manifest`n")

for ($attempt = 1; $attempt -le 3; $attempt++) {
    $PSNativeCommandUseErrorActionPreference = $false
    & $env:PLAYNITE_TOOLBOX verify installer $path
    $verifyExit = $LASTEXITCODE
    $PSNativeCommandUseErrorActionPreference = $true
    if ($verifyExit -eq 0) { break }
    if ($attempt -eq 3) { throw 'Toolbox could not verify the installer manifest.' }
    Start-Sleep -Seconds 10
}

git diff -- playnite-installer.yaml
if ($dryRun) { return }
git add -- playnite-installer.yaml
if (git diff --cached --name-only -- playnite-installer.yaml) {
    git -c user.name=github-actions[bot] -c user.email=41898282+github-actions[bot]@users.noreply.github.com commit -m "Update Playnite installer for $tag"
}
git push origin "HEAD:refs/heads/$branch"
