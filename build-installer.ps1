# Builds dist\Znatch-Setup-<version>.exe
# Needs: .NET 10 SDK, Inno Setup 6 (winget install JRSoftware.InnoSetup)
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
[xml]$proj = Get-Content "$root\Znatch.csproj"
$env:ZNATCH_VERSION = $proj.Project.PropertyGroup.Version | Select-Object -First 1

$dotnet = (Get-Command dotnet -ErrorAction SilentlyContinue).Source
if (-not $dotnet) { $dotnet = "$env:ProgramFiles\dotnet\dotnet.exe" }

if ($env:ZNATCH_SKIP_PUBLISH -ne '1') { # (testing only the installer: keep the Znatch built last)
Remove-Item "$root\bin\publish" -Recurse -Force -ErrorAction SilentlyContinue
# self-contained: works without installing .NET on the user's machine
& $dotnet publish "$root\Znatch.csproj" -c Release -r win-x64 --self-contained -o "$root\bin\publish" -p:DebugType=None -nologo
if ($LASTEXITCODE) { throw "publish failed" }
}

$iscc = @("$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe",
          "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
          "$env:ProgramFiles\Inno Setup 6\ISCC.exe") | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) { throw "Inno Setup 6 not found: winget install JRSoftware.InnoSetup" }
# 1. the uninstaller's window (goes in among the files), 2. the silent installer, 3. the window around it
$ui = "$root\installer\ui\ZnatchSetup.csproj"; $out = "$root\bin\setup"
$test = if ($env:ZNATCH_INSTALLER_TEST -eq '1') { '-p:TestInstall=1' } else { '-p:TestInstall=0' }
Remove-Item $out -Recurse -Force -ErrorAction SilentlyContinue
& $dotnet build $ui -c Release -o $out -nologo -v q "-p:Version=$env:ZNATCH_VERSION" $test
if ($LASTEXITCODE) { throw "uninstaller window failed" }
& $iscc /Q "$root\installer\Znatch.iss"
if ($LASTEXITCODE) { throw "installer build failed" }
& $dotnet build $ui -c Release -o "$out\final" -nologo -v q "-p:Version=$env:ZNATCH_VERSION" $test "-p:Payload=$out\Znatch-core.exe"
if ($LASTEXITCODE) { throw "installer window failed" }
$name = if ($env:ZNATCH_INSTALLER_TEST -eq '1') { "$out\ZnatchTest-Setup-$env:ZNATCH_VERSION.exe" } else { "$root\dist\Znatch-Setup-$env:ZNATCH_VERSION.exe" }
New-Item -ItemType Directory -Force (Split-Path $name) | Out-Null
Copy-Item "$out\final\ZnatchSetup.exe" $name -Force
Get-Item $name
