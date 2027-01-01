# Publishes OpenCleaner with .NET included and packs it into artifacts\OpenCleaner-Setup-<version>.exe.
# Needs Inno Setup 6.3 or later: winget install JRSoftware.InnoSetup
$ErrorActionPreference = 'Stop'

$root = Split-Path $PSScriptRoot
$project = Join-Path $root 'OpenCleaner\OpenCleaner\OpenCleaner.csproj'
$publish = Join-Path $root 'artifacts\publish'

$iscc = @(
    "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe"
    "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe"
    "$env:ProgramFiles\Inno Setup 6\ISCC.exe"
    "$env:LOCALAPPDATA\Programs\Inno Setup 7\ISCC.exe"
    "${env:ProgramFiles(x86)}\Inno Setup 7\ISCC.exe"
    "$env:ProgramFiles\Inno Setup 7\ISCC.exe"
) | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) { throw 'Inno Setup was not found. Install it with: winget install JRSoftware.InnoSetup' }

$version = ([xml](Get-Content $project)).Project.PropertyGroup.Version
if (Test-Path $publish) { Remove-Item $publish -Recurse -Force }

dotnet publish $project -c Release -r win-x64 --self-contained -p:DebugType=none -o $publish
if ($LASTEXITCODE -ne 0) { throw 'Publishing the app failed.' }

# .NET is redistributed with the app, so its licence and notices have to go along
$packages = (dotnet nuget locals global-packages --list) -replace '^global-packages:\s*', ''
$runtime = (Get-Content (Join-Path $publish 'OpenCleaner.runtimeconfig.json') -Raw | ConvertFrom-Json).runtimeOptions.includedFrameworks |
    Where-Object name -eq 'Microsoft.NETCore.App'
$notices = Join-Path $packages "microsoft.netcore.app.runtime.win-x64\$($runtime.version)"
Copy-Item (Join-Path $notices 'LICENSE.TXT') (Join-Path $publish 'dotnet-LICENSE.txt')
Copy-Item (Join-Path $notices 'THIRD-PARTY-NOTICES.TXT') (Join-Path $publish 'dotnet-THIRD-PARTY-NOTICES.txt')

& $iscc /Qp "/DAppVersion=$version" (Join-Path $PSScriptRoot 'OpenCleaner.iss')
if ($LASTEXITCODE -ne 0) { throw 'Building the installer failed.' }

Write-Host "Created artifacts\OpenCleaner-Setup-$version.exe"
