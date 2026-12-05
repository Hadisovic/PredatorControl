param(
    [string]$BaselineRoot = "c:\Users\youse\Desktop\goodluck\PredatorControl-Baseline\PredatorControl-Source-1.4.4\PredatorControl-Source-1.4.4",
    [string]$DevRoot = "c:\Users\youse\Desktop\goodluck\PredatorControl-Development",
    [string]$TestBuildsDir = "c:\Users\youse\Desktop\goodluck\Test-Builds",
    [string]$OutputJson = "c:\Users\youse\Desktop\goodluck\Reports\perf-baseline-wave3.json"
)
$ErrorActionPreference = 'Stop'

function Measure-HeadlessProcess([string]$FilePath, [string]$Arguments, [int]$Runs = 3) {
    $latencies = @()
    $peakMemMb = @()
    $lastExit = -1
    for ($i = 0; $i -lt $Runs; $i++) {
        $psi = New-Object System.Diagnostics.ProcessStartInfo
        $psi.FileName = $FilePath
        $psi.Arguments = $Arguments
        $psi.UseShellExecute = $false
        $psi.CreateNoWindow = $true
        $sw = [System.Diagnostics.Stopwatch]::StartNew()
        $proc = [System.Diagnostics.Process]::Start($psi)
        $peak = 0L
        while (-not $proc.HasExited) {
            if ($sw.Elapsed.TotalSeconds -gt 30) {
                try { $proc.Kill() } catch {}
                throw "Timed out after 30s: $FilePath $Arguments"
            }
            try {
                $proc.Refresh()
                if ($proc.WorkingSet64 -gt $peak) { $peak = $proc.WorkingSet64 }
            } catch {}
            Start-Sleep -Milliseconds 15
        }
        $proc.WaitForExit()
        $sw.Stop()
        $lastExit = $proc.ExitCode
        $latencies += [math]::Round($sw.Elapsed.TotalMilliseconds, 2)
        $peakMemMb += [math]::Round($peak / 1MB, 2)
    }
    $sortedLat = $latencies | Sort-Object
    $sortedMem = $peakMemMb | Sort-Object
    $mid = [int][math]::Floor($Runs / 2)
    return [ordered]@{
        exitCode = $lastExit
        runs = $Runs
        medianMs = $sortedLat[$mid]
        avgMs = [math]::Round(($latencies | Measure-Object -Average).Average, 2)
        medianPeakWorkingSetMB = $sortedMem[$mid]
        maxPeakWorkingSetMB = ($peakMemMb | Measure-Object -Maximum).Maximum
    }
}

function Measure-Target([string]$Name, [string]$Root) {
    $releaseDll = Join-Path $Root "src\bin\Release\net10.0-windows\PredatorControlApp.dll"
    $debugDll = Join-Path $Root "src\bin\Debug\net10.0-windows\PredatorControlApp.dll"
    $debugExe = Join-Path $Root "src\bin\Debug\net10.0-windows\PredatorControlApp.exe"
    $compatDll = Join-Path $Root "tests\Compatibility.Tests\bin\Release\net10.0-windows\PredatorControl.Compatibility.Tests.dll"

    $selfCheck = if (Test-Path $debugDll) {
        Measure-HeadlessProcess -FilePath "dotnet" -Arguments "`"$debugDll`" --self-check" -Runs 3
    } else { $null }

    $compat = if (Test-Path $compatDll) {
        Measure-HeadlessProcess -FilePath "dotnet" -Arguments "`"$compatDll`"" -Runs 1
    } else { $null }

    return [ordered]@{
        name = $Name
        root = $Root
        releaseDllBytes = if (Test-Path $releaseDll) { (Get-Item $releaseDll).Length } else { $null }
        debugExeBytes = if (Test-Path $debugExe) { (Get-Item $debugExe).Length } else { $null }
        selfCheck = $selfCheck
        compatibilityTests = $compat
    }
}

$diagExe = Join-Path $TestBuildsDir "PredatorControl-Diag-1.4.5-dev.exe"
$diagMetrics = $null
if (Test-Path $diagExe) {
    $tmpDiag = Join-Path ([IO.Path]::GetTempPath()) ("pc-perf-diag-" + [Guid]::NewGuid().ToString("N"))
    New-Item -ItemType Directory -Force -Path $tmpDiag | Out-Null
    try {
        $procStat = Measure-HeadlessProcess -FilePath $diagExe -Arguments "--read-only --out-dir `"$tmpDiag`"" -Runs 1
        $jsonReport = Get-ChildItem $tmpDiag -Filter "diag-report-*.json" | Select-Object -First 1
        $wmiCount = 0
        $svcCount = 0
        if ($jsonReport) {
            $parsed = Get-Content $jsonReport.FullName -Raw | ConvertFrom-Json
            if ($parsed.WmiClasses) { $wmiCount = $parsed.WmiClasses.Count }
            if ($parsed.AcerServices) { $svcCount = $parsed.AcerServices.Count }
        }
        $diagMetrics = [ordered]@{
            exeBytes = (Get-Item $diagExe).Length
            readOnlyRun = $procStat
            wmiClassesProbed = $wmiCount
            acerServicesProbed = $svcCount
        }
    } finally {
        Remove-Item -Recurse -Force $tmpDiag -ErrorAction SilentlyContinue
    }
}

$portableExe = Join-Path $TestBuildsDir "PredatorControl-Portable-1.4.5-dev.exe"
$setupExe = Join-Path $TestBuildsDir "PredatorControl-Setup-1.4.5-dev.exe"

$result = [ordered]@{
    timestampUtc = (Get-Date).ToUniversalTime().ToString("O")
    gitBranch = (git -C $DevRoot rev-parse --abbrev-ref HEAD).Trim()
    gitCommit = (git -C $DevRoot rev-parse --short HEAD).Trim()
    baseline = Measure-Target -Name "PredatorControl-Baseline-v1.4.4" -Root $BaselineRoot
    development = Measure-Target -Name "PredatorControl-Development-1.4.5-dev" -Root $DevRoot
    diagnosticsCli = $diagMetrics
    packagedArtifacts = [ordered]@{
        portableExeBytes = if (Test-Path $portableExe) { (Get-Item $portableExe).Length } else { $null }
        setupExeBytes = if (Test-Path $setupExe) { (Get-Item $setupExe).Length } else { $null }
    }
}

$outParent = Split-Path -Parent $OutputJson
if ($outParent) { New-Item -ItemType Directory -Force -Path $outParent | Out-Null }
$result | ConvertTo-Json -Depth 6 | Set-Content -Path $OutputJson -Encoding utf8
Write-Output "Saved performance baseline to $OutputJson"
Get-Content $OutputJson
