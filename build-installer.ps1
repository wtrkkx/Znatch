# Builds dist\Znatch-Setup-<version>.exe
# Needs: .NET 10 SDK, Inno Setup 6 (winget install JRSoftware.InnoSetup)
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
[xml]$proj = Get-Content "$root\Znatch.csproj"
$env:ZNATCH_VERSION = $proj.Project.PropertyGroup.Version | Select-Object -First 1

$dotnet = (Get-Command dotnet -ErrorAction SilentlyContinue).Source
if (-not $dotnet) { $dotnet = "$env:ProgramFiles\dotnet\dotnet.exe" }

Remove-Item "$root\bin\publish" -Recurse -Force -ErrorAction SilentlyContinue
# self-contained: works without installing .NET on the user's machine
& $dotnet publish "$root\Znatch.csproj" -c Release -r win-x64 --self-contained -o "$root\bin\publish" -p:DebugType=None -nologo
if ($LASTEXITCODE) { throw "publish failed" }

$iscc = @("$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe",
          "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
          "$env:ProgramFiles\Inno Setup 6\ISCC.exe") | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) { throw "Inno Setup 6 not found: winget install JRSoftware.InnoSetup" }
& $iscc /Q "$root\installer\Znatch.iss"
if ($LASTEXITCODE) { throw "installer build failed" }
Get-Item "$root\dist\Znatch-Setup-$env:ZNATCH_VERSION.exe"
