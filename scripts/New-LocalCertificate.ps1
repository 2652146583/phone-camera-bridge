param([Parameter(Mandatory = $true)][string]$IpAddress)

$ErrorActionPreference = 'Stop'
$localDir = Join-Path (Split-Path $PSScriptRoot -Parent) '.local'
New-Item -ItemType Directory -Path $localDir -Force | Out-Null
$pfxFile = Join-Path $localDir 'phone-camera.pfx'
$metaFile = Join-Path $localDir 'cert-info.json'
$password = [Guid]::NewGuid().ToString('N')
$securePassword = ConvertTo-SecureString $password -AsPlainText -Force
$cert = New-SelfSignedCertificate `
    -Subject 'CN=Phone Camera Bridge' `
    -TextExtension "2.5.29.17={text}DNS=localhost&IPAddress=$IpAddress" `
    -CertStoreLocation 'Cert:\CurrentUser\My' `
    -KeyAlgorithm RSA -KeyLength 2048 -KeyExportPolicy Exportable `
    -NotAfter (Get-Date).AddYears(1)
try {
    Export-PfxCertificate -Cert $cert -FilePath $pfxFile -Password $securePassword -Force | Out-Null
    @{ ip = $IpAddress; password = $password; created = (Get-Date).ToString('o') } |
        ConvertTo-Json | Set-Content -Path $metaFile -Encoding utf8
} finally {
    Remove-Item -LiteralPath "Cert:\CurrentUser\My\$($cert.Thumbprint)" -ErrorAction SilentlyContinue
}
Write-Host "Created local HTTPS certificate for $IpAddress."
