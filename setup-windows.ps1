# Lets Playnite listen on the LAN without administrator rights.
# Reserves the HTTP listener URL for one account and allows inbound traffic
# (the API, and UDP discovery) from the local subnet on private networks.
# Use -Remove to undo it all.
param(
    [ValidateRange(1, 65535)][int]$Port = 19821,
    [string]$User = "$env:USERDOMAIN\$env:USERNAME",
    [switch]$Remove
)
$ErrorActionPreference = 'Stop'

$identity = [Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()
if (-not $identity.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    # -User keeps the reservation on this account if another account approves the prompt.
    $arguments = "-NoProfile -NoExit -ExecutionPolicy Bypass -File `"$PSCommandPath`" -Port $Port -User `"$User`""
    if ($Remove) { $arguments += ' -Remove' }
    Start-Process powershell.exe -Verb RunAs -ArgumentList $arguments
    return
}

$url = "http://*:$Port/"
$rule = "Playnite Decky API (TCP $Port)"
# Discovery uses a fixed port, whatever port the API is on.
$discoveryRule = 'Playnite Decky discovery (UDP 19821)'

# Clear earlier entries so the script can be run again.
netsh http delete urlacl url=$url | Out-Null
Get-NetFirewallRule -DisplayName $rule, $discoveryRule -ErrorAction SilentlyContinue | Remove-NetFirewallRule
if ($Remove) {
    Write-Host "Removed the URL reservation and firewall rules."
    return
}

netsh http add urlacl url=$url user=$User
if ($LASTEXITCODE -ne 0) { throw "Could not reserve $url for $User." }
New-NetFirewallRule -DisplayName $rule -Direction Inbound -Action Allow -Protocol TCP `
    -LocalPort $Port -RemoteAddress LocalSubnet -Profile Private | Out-Null
New-NetFirewallRule -DisplayName $discoveryRule -Direction Inbound -Action Allow -Protocol UDP `
    -LocalPort 19821 -RemoteAddress LocalSubnet -Profile Private | Out-Null

Write-Host "Ready: $User can listen on $url and the local subnet can reach it."
Get-NetConnectionProfile | Where-Object NetworkCategory -eq 'Public' | ForEach-Object {
    Write-Warning "$($_.InterfaceAlias) is a Public network, so the firewall rule does not apply to it."
}
