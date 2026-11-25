<#
  RAM benchmark: the same 10 pages in a fresh, throwaway profile, measured as the sum over the whole
  process tree (the app + every msedgewebview2 / browser child process).

  Znatch:   .\tools\bench-ram.ps1
  Brave:    .\tools\bench-ram.ps1 -Browser "C:\...\brave.exe"
  Both:     .\tools\bench-ram.ps1 -Browser "C:\...\brave.exe" -Both

  Reported per run:
    private  = private working set (Task Manager's "Memory" column), the headline number
    ws       = working set (includes shared pages, so a sum over-counts)
    commit   = private bytes committed
  -Idle also measures again after 6 minutes, when Znatch has put background tabs to sleep.
#>
param(
    [string]$Exe = (Join-Path $PSScriptRoot '..\bin\publish\Znatch.exe'),
    [string]$Browser = '',
    [switch]$Both,
    [int]$Settle = 60,
    [switch]$Idle,
    [switch]$RamSaver,
    [string]$UrlFile = (Join-Path $PSScriptRoot 'bench-urls.txt')
)
$ErrorActionPreference = 'Stop'
$urls = @(Get-Content $UrlFile | Where-Object { $_ -match '^https?://' })

function Get-Tree([int]$root) {
    $all = @(Get-CimInstance Win32_Process -Property ProcessId, ParentProcessId, Name)
    $ids = [System.Collections.Generic.HashSet[int]]::new(); [void]$ids.Add($root)
    do {
        $added = $false
        foreach ($p in $all) { if ($ids.Contains([int]$p.ParentProcessId) -and $ids.Add([int]$p.ProcessId)) { $added = $true } }
    } while ($added)
    , $ids # the comma keeps a one-process set a set (PowerShell would unroll it)
}

function Measure-Tree([int]$root, [string]$label) {
    $ids = Get-Tree $root
    $perf = @(Get-CimInstance Win32_PerfFormattedData_PerfProc_Process -Property IDProcess, WorkingSetPrivate, WorkingSet) |
        Where-Object { $ids.Contains([int]$_.IDProcess) }
    $procs = @(Get-CimInstance Win32_Process -Property ProcessId, PrivatePageCount, Name) | Where-Object { $ids.Contains([int]$_.ProcessId) }
    [pscustomobject]@{
        run       = $label
        processes = $procs.Count
        privateMB = [math]::Round(($perf | Measure-Object WorkingSetPrivate -Sum).Sum / 1MB)
        wsMB      = [math]::Round(($perf | Measure-Object WorkingSet -Sum).Sum / 1MB)
        commitMB  = [math]::Round(($procs | Measure-Object PrivatePageCount -Sum).Sum / 1MB)
    }
}

function Stop-Tree([int]$root) {
    $ids = Get-Tree $root
    foreach ($id in $ids) { try { Stop-Process -Id $id -Force -ErrorAction Stop } catch { } }
}

function Run-One([string]$name, [string]$exe, [string[]]$argv, [hashtable]$envs) {
    foreach ($k in $envs.Keys) { Set-Item "env:$k" $envs[$k] }
    $p = Start-Process -FilePath $exe -ArgumentList $argv -PassThru
    foreach ($k in $envs.Keys) { Remove-Item "env:$k" }
    Start-Sleep -Seconds $Settle
    $rows = @(Measure-Tree $p.Id "$name, $($urls.Count) tabs, after ${Settle}s")
    if ($Idle) { Start-Sleep -Seconds (360 - $Settle); $rows += Measure-Tree $p.Id "$name, after 6 min (idle)" }
    Stop-Tree $p.Id
    Start-Sleep -Seconds 2
    $rows
}

$results = @()
$tmp = Join-Path $env:TEMP ("znatch-bench-" + [guid]::NewGuid().ToString('N').Substring(0, 8))

if (-not $Browser -or $Both) {
    $data = "$tmp-znatch"; New-Item -ItemType Directory -Force $data | Out-Null
    $settings = if ($RamSaver) { '{"Onboarded":true,"RamSaver":true}' } else { '{"Onboarded":true}' } # no welcome card
    $settings | Set-Content (Join-Path $data 'settings.json') -Encoding utf8
    $quoted = $urls | ForEach-Object { '"' + $_ + '"' }
    $results += Run-One ($(if ($RamSaver) { 'Znatch (RAM saver)' } else { 'Znatch' })) (Resolve-Path $Exe) $quoted @{ ZNATCH_DATA = $data }
    Remove-Item $data -Recurse -Force -ErrorAction SilentlyContinue
}
if ($Browser) {
    $data = "$tmp-browser"; New-Item -ItemType Directory -Force $data | Out-Null
    $argv = @("--user-data-dir=`"$data`"", '--no-first-run', '--no-default-browser-check') + ($urls | ForEach-Object { '"' + $_ + '"' })
    $results += Run-One ([IO.Path]::GetFileNameWithoutExtension($Browser)) $Browser $argv @{}
    Remove-Item $data -Recurse -Force -ErrorAction SilentlyContinue
}
$results | Format-Table -AutoSize
$results
