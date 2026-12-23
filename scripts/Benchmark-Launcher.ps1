[CmdletBinding()]
param(
    [Parameter(Mandatory = $false)]
    [string] $LauncherPath = (Join-Path $PSScriptRoot '..\artifacts\publish\win-x64\PotatoLauncher.exe'),

    [ValidateRange(5, 600)]
    [int] $IdleSampleSeconds = 30,

    [ValidateRange(250, 5000)]
    [int] $SampleIntervalMilliseconds = 1000,

    [string] $OutputDirectory = (Join-Path (Get-Location) 'performance-results'),

    [string] $BaselineSummaryPath = ''
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$LauncherPath = [IO.Path]::GetFullPath($LauncherPath)
if (!(Test-Path -LiteralPath $LauncherPath -PathType Leaf)) {
    throw "Launcher executable not found: $LauncherPath. Publish the app first or pass -LauncherPath."
}

$OutputDirectory = [IO.Path]::GetFullPath($OutputDirectory)
New-Item -ItemType Directory -Path $OutputDirectory -Force | Out-Null
$stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
$startupReportPath = Join-Path $OutputDirectory "startup-$stamp.json"
$samplesPath = Join-Path $OutputDirectory "idle-samples-$stamp.csv"
$summaryPath = Join-Path $OutputDirectory "summary-$stamp.json"

$argument = '--performance-output="' + $startupReportPath + '"'
$process = Start-Process -FilePath $LauncherPath -ArgumentList $argument -PassThru
$windowHandleReadyMilliseconds = $null
$startedAt = [DateTimeOffset]::UtcNow
$startupDeadline = [DateTimeOffset]::UtcNow.AddMinutes(5)

try {
    while ([DateTimeOffset]::UtcNow -lt $startupDeadline) {
        $process.Refresh()
        if ($process.HasExited) {
            throw "Potato Launcher exited with code $($process.ExitCode) before startup completed."
        }

        if ($windowHandleReadyMilliseconds -eq $null -and $process.MainWindowHandle -ne [IntPtr]::Zero) {
            $windowHandleReadyMilliseconds = ([DateTimeOffset]::UtcNow - $startedAt).TotalMilliseconds
        }

        if (Test-Path -LiteralPath $startupReportPath -PathType Leaf) {
            break
        }

        # Compatibility with a baseline build that does not understand
        # --performance-output: start the idle sampling once its WPF window exists.
        if ($windowHandleReadyMilliseconds -ne $null -and
            ([DateTimeOffset]::UtcNow - $startedAt).TotalSeconds -ge 45) {
            break
        }
        Start-Sleep -Milliseconds 200
    }

    $startupReport = $null
    if (Test-Path -LiteralPath $startupReportPath -PathType Leaf) {
        $startupReport = Get-Content -LiteralPath $startupReportPath -Raw | ConvertFrom-Json
    } elseif ($windowHandleReadyMilliseconds -eq $null) {
        throw 'No startup report or visible WPF window was detected within five minutes.'
    }

    # Let the just-started launcher settle before sampling idle CPU and memory.
    Start-Sleep -Seconds 10
    $samples = [Collections.Generic.List[object]]::new()
    $previousCpuMs = $null
    $previousSampleAt = $null
    $sampleDeadline = [DateTimeOffset]::UtcNow.AddSeconds($IdleSampleSeconds)

    while ([DateTimeOffset]::UtcNow -lt $sampleDeadline) {
        $process.Refresh()
        if ($process.HasExited) {
            break
        }

        $now = [DateTimeOffset]::UtcNow
        $cpuMs = $process.TotalProcessorTime.TotalMilliseconds
        $cpuPercent = $null
        if ($previousCpuMs -ne $null -and $previousSampleAt -ne $null) {
            $wallMs = ($now - $previousSampleAt).TotalMilliseconds
            if ($wallMs -gt 0) {
                $cpuPercent = 100.0 * ($cpuMs - $previousCpuMs) /
                    ($wallMs * [Math]::Max(1, [Environment]::ProcessorCount))
            }
        }

        $samples.Add([pscustomobject]@{
            TimestampUtc = $now.ToString('o')
            PrivateBytes = [long]$process.PrivateMemorySize64
            WorkingSetBytes = [long]$process.WorkingSet64
            CpuPercentOfMachine = if ($cpuPercent -eq $null) { 0.0 } else { [Math]::Round($cpuPercent, 3) }
        })

        $previousCpuMs = $cpuMs
        $previousSampleAt = $now
        Start-Sleep -Milliseconds $SampleIntervalMilliseconds
    }

    if ($samples.Count -eq 0) {
        throw 'The launcher exited before any idle samples could be collected.'
    }

    $privateValues = @($samples | ForEach-Object { [double]$_.PrivateBytes } | Sort-Object)
    $workingValues = @($samples | ForEach-Object { [double]$_.WorkingSetBytes } | Sort-Object)
    $cpuValues = @($samples | ForEach-Object { [double]$_.CpuPercentOfMachine } | Sort-Object)
    $middle = [int][Math]::Floor($samples.Count / 2)

    $summary = [ordered]@{
        CapturedAtUtc = [DateTimeOffset]::UtcNow.ToString('o')
        LauncherPath = $LauncherPath
        LauncherVersion = if ($startupReport) { $startupReport.ApplicationVersion } else { $null }
        OperatingSystem = if ($startupReport) { $startupReport.OperatingSystem } else { [Environment]::OSVersion.VersionString }
        LogicalProcessorCount = [Environment]::ProcessorCount
        StartupReportAvailable = ($startupReport -ne $null)
        FirstFrameMilliseconds = if ($startupReport) { $startupReport.FirstFrameMilliseconds } else { $null }
        CachedContentReadyMilliseconds = if ($startupReport) { $startupReport.CachedContentReadyMilliseconds } else { $null }
        TotalStartupMilliseconds = if ($startupReport) { $startupReport.TotalStartupMilliseconds } else { $null }
        WindowHandleReadyMilliseconds = $windowHandleReadyMilliseconds
        LowResourceMode = if ($startupReport) { $startupReport.LowResourceMode } else { $null }
        PhysicalMemoryTotalBytes = if ($startupReport) { $startupReport.PhysicalMemoryTotalBytes } else { $null }
        PhysicalMemoryAvailableAtStartupBytes = if ($startupReport) { $startupReport.PhysicalMemoryAvailableAtStartupBytes } else { $null }
        PrivateBytesAtStartup = if ($startupReport) { $startupReport.PrivateBytes } else { $null }
        WorkingSetBytesAtStartup = if ($startupReport) { $startupReport.WorkingSetBytes } else { $null }
        ManagedHeapBytesAtStartup = if ($startupReport) { $startupReport.ManagedHeapBytes } else { $null }
        SampleCount = $samples.Count
        SampleIntervalMilliseconds = $SampleIntervalMilliseconds
        IdlePrivateBytesAverage = [long][Math]::Round(($privateValues | Measure-Object -Average).Average)
        IdlePrivateBytesMedian = [long]$privateValues[$middle]
        IdleWorkingSetBytesAverage = [long][Math]::Round(($workingValues | Measure-Object -Average).Average)
        IdleWorkingSetBytesMedian = [long]$workingValues[$middle]
        IdleCpuPercentAverage = [Math]::Round(($cpuValues | Measure-Object -Average).Average, 3)
        SamplesCsv = $samplesPath
    }

    $samples | Export-Csv -LiteralPath $samplesPath -NoTypeInformation -Encoding utf8
    $summary | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath $summaryPath -Encoding utf8

    if (![string]::IsNullOrWhiteSpace($BaselineSummaryPath)) {
        $baselinePath = [IO.Path]::GetFullPath($BaselineSummaryPath)
        if (!(Test-Path -LiteralPath $baselinePath -PathType Leaf)) {
            throw "Baseline summary not found: $baselinePath"
        }
        $baseline = Get-Content -LiteralPath $baselinePath -Raw | ConvertFrom-Json
        $comparison = [ordered]@{}
        foreach ($metric in @(
            'TotalStartupMilliseconds',
            'IdlePrivateBytesAverage',
            'IdleWorkingSetBytesAverage',
            'IdleCpuPercentAverage'
        )) {
            $before = $baseline.$metric
            $after = $summary[$metric]
            if ($null -ne $before -and $null -ne $after -and [double]$before -gt 0) {
                $comparison[$metric] = [Math]::Round(100.0 * ([double]$after - [double]$before) / [double]$before, 2)
            }
        }
        $comparisonPath = Join-Path $OutputDirectory "comparison-$stamp.json"
        $comparison | ConvertTo-Json -Depth 3 | Set-Content -LiteralPath $comparisonPath -Encoding utf8
        Write-Host "Comparison (negative values indicate lower resource use):"
        $comparison.GetEnumerator() | Format-Table -AutoSize | Out-String | Write-Host
    }

    Write-Host "Performance summary: $summaryPath" -ForegroundColor Green
    Write-Host "Idle samples:       $samplesPath"
    Write-Host "Window ready:       $($summary.WindowHandleReadyMilliseconds) ms"
    Write-Host "Cache ready:        $($summary.CachedContentReadyMilliseconds) ms"
    Write-Host "Idle private bytes: $([Math]::Round($summary.IdlePrivateBytesAverage / 1MB, 1)) MiB average"
    Write-Host "Idle working set:   $([Math]::Round($summary.IdleWorkingSetBytesAverage / 1MB, 1)) MiB average"
    Write-Host "Idle CPU:           $($summary.IdleCpuPercentAverage)% of machine"
}
finally {
    if (!$process.HasExited) {
        $null = $process.CloseMainWindow()
        if (!$process.WaitForExit(5000)) {
            Stop-Process -Id $process.Id -Force -ErrorAction SilentlyContinue
        }
    }
    $process.Dispose()
}
