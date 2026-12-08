param(
    [string]$IpAddress,
    [int]$PhonePort = 8443,
    [int]$ObsPort = 8765
)

$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot

if (-not (Get-Command node -ErrorAction SilentlyContinue)) {
    throw 'Node.js 20 or newer is required: https://nodejs.org/'
}

if (-not $IpAddress) {
    $IpAddress = node -e "const os=require('os');const xs=Object.values(os.networkInterfaces()).flat().filter(x=>x.family==='IPv4'&&!x.internal);console.log((xs.find(x=>/^(10\.|192\.168\.|172\.(1[6-9]|2\d|3[01])\.)/.test(x.address))||xs[0]||{}).address||'')"
}
if (-not $IpAddress -or $IpAddress -notmatch '^\d{1,3}(\.\d{1,3}){3}$') {
    throw 'No IPv4 address found. Connect the PC to the same network as the phone or pass -IpAddress explicitly.'
}

$localDir = Join-Path $PSScriptRoot '.local'
$metaFile = Join-Path $localDir 'cert-info.json'
$pfxFile = Join-Path $localDir 'phone-camera.pfx'
$createCert = -not (Test-Path $metaFile) -or -not (Test-Path $pfxFile)
if (-not $createCert) {
    $meta = Get-Content $metaFile -Raw | ConvertFrom-Json
    $createCert = $meta.ip -ne $IpAddress -or -not $meta.created -or ([datetime]$meta.created).AddMonths(11) -lt (Get-Date)
}
if ($createCert) {
    & (Join-Path $PSScriptRoot 'scripts\New-LocalCertificate.ps1') -IpAddress $IpAddress
}

$env:PHONE_CAMERA_IP = $IpAddress
$env:PHONE_CAMERA_PORT = [string]$PhonePort
$env:PHONE_CAMERA_OBS_PORT = [string]$ObsPort
node (Join-Path $PSScriptRoot 'server.js')
