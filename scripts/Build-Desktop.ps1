param([string]$OutputDir = '.\dist')

$ErrorActionPreference = 'Stop'
Set-Location (Split-Path $PSScriptRoot -Parent)
$candidateOutputDir = if ([System.IO.Path]::IsPathRooted($OutputDir)) { $OutputDir } else { Join-Path (Get-Location).Path $OutputDir }
$resolvedOutputDir = [System.IO.Path]::GetFullPath($candidateOutputDir)
$outputPath = Join-Path $resolvedOutputDir 'PhoneCameraBridge.exe'
$running = Get-CimInstance Win32_Process | Where-Object { $_.ExecutablePath -eq $outputPath }
if ($running) { throw 'Close PhoneCameraBridge.exe before publishing.' }
dotnet publish '.\desktop\PhoneCameraBridge\PhoneCameraBridge.csproj' `
    -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:DebugType=none -o $resolvedOutputDir
if ($LASTEXITCODE -ne 0) { throw 'Desktop publish failed.' }
Write-Host "Done: $outputPath"
