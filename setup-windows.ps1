# Lets Playnite listen on the LAN without administrator rights, and encrypts the connection.
# Creates a certificate for this PC, binds it to the port, reserves the HTTPS listener URL for one
# account, and allows inbound traffic (the API, and UDP discovery) from the local subnet on private
# networks. Running it again keeps the certificate, so paired Steam Decks stay paired.
# Use -Remove to undo it all. The extension's settings in Playnite can run this too.
param(
    [ValidateRange(1, 65535)][int]$Port = 19821,
    [string]$User = "$env:USERDOMAIN\$env:USERNAME",
    [switch]$Remove,
    # Ends with an exit code for the extension: 0 done, 1 failed, 2 done but a network is public.
    [switch]$FromPlaynite
)
$ErrorActionPreference = 'Stop'

trap {
    if ($FromPlaynite) {
        # The window would close before anyone could read this.
        Write-Host "The setup failed: $_" -ForegroundColor Red
        Read-Host 'Press Enter to close this window'
        exit 1
    }
    break
}

$identity = [Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()
if (-not $identity.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    if ($FromPlaynite) { throw 'This needs administrator rights.' }
    # -User keeps the reservation on this account if another account approves the prompt.
    $arguments = "-NoProfile -NoExit -ExecutionPolicy Bypass -File `"$PSCommandPath`" -Port $Port -User `"$User`""
    if ($Remove) { $arguments += ' -Remove' }
    Start-Process powershell.exe -Verb RunAs -ArgumentList $arguments
    return
}

$url = "https://*:$Port/"
$oldUrl = "http://*:$Port/"
$addresses = "0.0.0.0:$Port", "[::]:$Port"
$rule = "Playnite Decky API (TCP $Port)"
# Discovery uses a fixed port, whatever port the API is on.
$discoveryRule = 'Playnite Decky discovery (UDP 19821)'
$certificateName = 'Playnite Decky'
# Marks the bindings that this script made.
$appId = '{8e2f1c6e-6a6a-4f0d-9b5c-7a0d1f8b2c44}'

# netsh translates its labels, so only the values are looked at.
function Get-Binding([string]$Address) {
    $text = netsh http show sslcert ipport=$Address | Out-String
    if ($text -notmatch '\b[0-9a-f]{40}\b') { return }
    [pscustomobject]@{ Thumbprint = $Matches[0]; IsOurs = $text -match [regex]::Escape($appId) }
}

# Who may listen on the URL: 'none' for nobody, 'us' for only the account that this is for, otherwise 'other'.
function Get-Reservation([string]$Url) {
    $text = netsh http show urlacl url=$Url | Out-String
    if ($text -notmatch 'D:\S*\(\S+') { return 'none' }
    # Parsed, because Windows writes some accounts as two letters.
    $entries = @((New-Object Security.AccessControl.RawSecurityDescriptor $Matches[0]).DiscretionaryAcl)
    if ($entries.Count -gt 0 -and -not ($entries | Where-Object { $_.SecurityIdentifier.Value -ne $sid })) { 'us' } else { 'other' }
}

function Get-OurCertificates {
    Get-ChildItem Cert:\LocalMachine\My |
        Where-Object { $_.Subject -eq "CN=$certificateName" -and $_.FriendlyName -eq $certificateName }
}

$sid = ([Security.Principal.NTAccount]$User).Translate([Security.Principal.SecurityIdentifier]).Value

if ($Remove) {
    foreach ($address in $addresses) {
        $binding = Get-Binding $address
        if ($binding -and $binding.IsOurs) { netsh http delete sslcert ipport=$address | Out-Null }
    }
    foreach ($reserved in $url, $oldUrl) {
        switch (Get-Reservation $reserved) {
            'us' { netsh http delete urlacl url=$reserved | Out-Null }
            'other' { Write-Warning "Kept the reservation of $reserved, because it is not for $User." }
        }
    }
    Get-NetFirewallRule -DisplayName $rule, $discoveryRule -ErrorAction SilentlyContinue | Remove-NetFirewallRule
    # Another port may still use the certificate.
    $bindings = netsh http show sslcert | Out-String
    foreach ($certificate in @(Get-OurCertificates)) {
        if ($bindings -match $certificate.Thumbprint) {
            Write-Host 'Kept the certificate, because another port uses it.'
        }
        else { Remove-Item -Path "Cert:\LocalMachine\My\$($certificate.Thumbprint)" -DeleteKey }
    }
    Write-Host 'Removed the certificate binding, URL reservations and firewall rules.'
    Write-Host 'If Playnite is running, restart it. Paired Steam Decks have to pair again.'
    return
}

# Checked before anything is changed.
foreach ($reserved in $url, $oldUrl) {
    if ((Get-Reservation $reserved) -eq 'other') {
        throw "$reserved is reserved for another account or program. Choose another port, or remove that with 'netsh http delete urlacl url=$reserved'."
    }
}
$bound = @{}
foreach ($address in $addresses) {
    $binding = Get-Binding $address
    if (-not $binding) { continue }
    # Without the private key it is only a copy, for example among the trusted ones.
    $found = Get-ChildItem Cert:\LocalMachine -Recurse -ErrorAction SilentlyContinue | 
        Where-Object { $_.Thumbprint -eq $binding.Thumbprint -and $_.HasPrivateKey } | Select-Object -First 1
    $exists = [bool]$found
    if (-not $binding.IsOurs -and -not $exists) {
        throw "$address is set to a certificate that is missing, and not by this script. Remove that with 'netsh http delete sslcert ipport=$address', or choose another port."
    }
    $binding | Add-Member Exists $exists
    if ($found) { $binding | Add-Member Store (Split-Path $found.PSParentPath -Leaf) }
    $bound[$address] = $binding
}
# The Deck may reach either address, and must find the same certificate at both.
$foreign = @($bound.Values | Where-Object { -not $_.IsOurs })
if (@($foreign | Select-Object -ExpandProperty Thumbprint -Unique).Count -gt 1) {
    throw "Port $Port has different certificates for IPv4 and IPv6, and not by this script. Choose another port."
}

# One port cannot hold both schemes.
$hadHttps = (Get-Reservation $url) -eq 'us'
$hadHttp = (Get-Reservation $oldUrl) -eq 'us'
$addedHttps = $false
$changed = @()
$newRules = @()
try {
    if ($hadHttp) { netsh http delete urlacl url=$oldUrl | Out-Null }
    if (-not $hadHttps) {
        netsh http add urlacl url=$url user=$User
        if ($LASTEXITCODE -ne 0) {
            throw "Could not reserve $url for $User. If Playnite is running, close it and run this again, or use Set up Windows in the extension's settings."
        }
        $addedHttps = $true
    }

    # Pins on the Deck are for this certificate, so an existing one is kept.
    if ($foreign) {
        Write-Warning "Port $Port already has a certificate of its own, so that one is used."
        $thumbprint, $store = $foreign[0].Thumbprint, $foreign[0].Store
    }
    else {
        $certificate = Get-OurCertificates | Where-Object HasPrivateKey | Sort-Object NotAfter -Descending | Select-Object -First 1
        if (-not $certificate) {
            $certificate = New-SelfSignedCertificate -Type SSLServerAuthentication -Subject "CN=$certificateName" `
                -FriendlyName $certificateName -KeyExportPolicy NonExportable -NotAfter (Get-Date).AddYears(20) `
                -CertStoreLocation Cert:\LocalMachine\My
        }
        $thumbprint, $store = $certificate.Thumbprint, 'MY'
    }
    foreach ($address in $addresses) {
        $binding = $bound[$address]
        if ($binding -and $binding.Exists -and $binding.Thumbprint -eq $thumbprint) { continue }
        $changed += $address
        if ($binding) { netsh http delete sslcert ipport=$address | Out-Null }
        netsh http add sslcert ipport=$address "certhash=$thumbprint" "appid=$appId" certstorename=$store
        if ($LASTEXITCODE -ne 0) { throw "Could not bind the certificate to $address." }
    }

    # The old rules go once the new ones are there.
    $oldRules = @(Get-NetFirewallRule -DisplayName $rule, $discoveryRule -ErrorAction SilentlyContinue)
    $newRules += New-NetFirewallRule -DisplayName $rule -Direction Inbound -Action Allow -Protocol TCP `
        -LocalPort $Port -RemoteAddress LocalSubnet -Profile Private
    $newRules += New-NetFirewallRule -DisplayName $discoveryRule -Direction Inbound -Action Allow -Protocol UDP `
        -LocalPort 19821 -RemoteAddress LocalSubnet -Profile Private
    $oldRules | Remove-NetFirewallRule
}
catch {
    # As it was, so that Playnite can still start its server. With a certificate it would insist on HTTPS.
    $problem = $_
    $isRestored = $true
    $newRules | Remove-NetFirewallRule -ErrorAction SilentlyContinue
    foreach ($address in $changed) {
        netsh http delete sslcert ipport=$address | Out-Null
        $old = $bound[$address]
        # Only bindings of this script are ever replaced.
        if ($old -and $old.Exists) {
            netsh http add sslcert ipport=$address "certhash=$($old.Thumbprint)" "appid=$appId" "certstorename=$($old.Store)" | Out-Null
            $isRestored = $isRestored -and $LASTEXITCODE -eq 0
        }
    }
    if ($addedHttps) { netsh http delete urlacl url=$url | Out-Null }
    if ($hadHttp) {
        netsh http add urlacl url=$oldUrl user=$User | Out-Null
        $isRestored = $isRestored -and $LASTEXITCODE -eq 0
    }
    if (-not $isRestored) { Write-Warning 'Not everything could be put back as it was. Run this again.' }
    throw $problem
}

Write-Host "Ready: $User can listen on $url and the local subnet can reach it."
if (-not $FromPlaynite) {
    Write-Host "If Playnite is running, select Restart server in the extension's settings, or restart Playnite."
}
$public = @(Get-NetConnectionProfile | Where-Object NetworkCategory -eq 'Public')
foreach ($network in $public) {
    Write-Warning "$($network.InterfaceAlias) is a Public network, so the firewall rule does not apply to it."
}
if ($FromPlaynite) {
    if ($public.Count -gt 0) { exit 2 }
    exit 0
}
