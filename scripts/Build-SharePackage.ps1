$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path $PSScriptRoot -Parent
Set-Location $projectRoot
[xml]$project = Get-Content '.\desktop\PhoneCameraBridge\PhoneCameraBridge.csproj' -Raw
$version = [string]$project.Project.PropertyGroup.Version
if (-not $version) { throw 'Project version is missing.' }
$publishDir = Join-Path $projectRoot "dist\$version"
& (Join-Path $PSScriptRoot 'Build-Desktop.ps1') -OutputDir $publishDir
if ($LASTEXITCODE -ne 0) { throw 'Desktop build failed.' }
$stageDir = Join-Path $projectRoot "dist\share\$version"
New-Item -ItemType Directory -Path $stageDir -Force | Out-Null
$exe = Join-Path $stageDir 'PhoneCameraBridge.exe'
$instructions = Join-Path $stageDir 'Readme.txt'
Copy-Item -LiteralPath (Join-Path $publishDir 'PhoneCameraBridge.exe') -Destination $exe -Force
Copy-Item -LiteralPath (Join-Path $projectRoot 'docs\Share-Readme.txt') -Destination $instructions -Force
$zip = Join-Path $projectRoot "dist\PhoneCameraBridge-$version-win-x64.zip"
Compress-Archive -LiteralPath @($exe, $instructions) -DestinationPath $zip -Force
Write-Host "Share package: $zip"
