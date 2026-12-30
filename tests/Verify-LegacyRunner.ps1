param([string]$RunnerPath)

$ErrorActionPreference = 'Stop'

if (!$IsWindows) { throw 'The legacy Runner check requires Windows.' }
$repo = Split-Path -Parent $PSScriptRoot
$runner = if ($RunnerPath) { (Resolve-Path -LiteralPath $RunnerPath).Path }
    else { Join-Path $repo 'src/MyNUnit.LegacyRunner/bin/Debug/net48/MyNUnit.LegacyRunner.exe' }
$sample = Join-Path $repo 'tests/MyNUnit.LegacySampleTests/bin/Debug/net48/MyNUnit.LegacySampleTests.dll'
$outputDir = Join-Path $repo ('artifacts/verify-legacy-' + [guid]::NewGuid())
New-Item -ItemType Directory -Path $outputDir | Out-Null

function Invoke-LegacyRun($name, $expectedExitCode, [string[]]$arguments) {
    $outputFile = Join-Path $outputDir "$name.jsonl"
    & $runner run $sample --events $outputFile @arguments
    if ($LASTEXITCODE -ne $expectedExitCode) {
        throw "$name returned $LASTEXITCODE. Expected $expectedExitCode. See $outputFile."
    }
    Get-Content -LiteralPath $outputFile | ConvertFrom-Json
}

function Get-Cases($events, $kind) {
    $record = $events | Where-Object kind -eq $kind | Select-Object -Last 1
    if (!$record) { throw "Missing $kind record." }
    ([xml]$record.xml).SelectNodes('//test-case')
}

$domain = Invoke-LegacyRun domain 0 @('--test', 'MyNUnit.LegacySampleTests.RunnerSamples.UsesTestAssemblyDomain')
if ((Get-Cases $domain result).result -ne 'Passed') {
    throw 'The legacy test did not run in its own configured AppDomain.'
}

$logs = Invoke-LegacyRun output 0 @('--include', 'Legacy', '--include', 'Network',
    '--exclude', 'Quarantined', '--match-all')
$preview = @(Get-Cases $logs discovery)
$results = @(Get-Cases $logs result)
if ($preview.Count -ne 2 -or $results.Count -ne 2 -or (Compare-Object $preview.fullname $results.fullname)) {
    throw 'Expected the two selected parameterized tests in both discovery and results.'
}

foreach ($value in 1, 2) {
    $case = $results | Where-Object { $_.name -eq "WritesOutput($value)" }
    if (!$case -or $case.result -ne 'Passed') { throw "Case $value did not pass." }
    foreach ($stream in 'stdout', 'stderr', 'trace') {
        $records = @($logs | Where-Object testId -eq $case.id)
        if (-not ($records.text -match "legacy-$stream-$value")) {
            throw "Missing or misattributed $stream for case $value."
        }
    }
}

$failed = Invoke-LegacyRun errors 1 @('--include', 'ErrorCodes')
$failures = @(Get-Cases $failed result)
$reported = @($failed | Where-Object kind -eq failure-code)
$realError = $failures | Where-Object name -eq ThrowsNativeError
if ($failures.Count -ne 2 -or $reported.Count -ne 1 -or $reported[0].testId -ne $realError.id -or
    $reported[0].error.code -ne 12345 -or
    $realError.failure.message.InnerText -notmatch 'legacy native error' -or
    $realError.failure.'stack-trace'.InnerText -notmatch 'RunnerSamples\.cs:line \d+') {
    throw 'Expected one structured error code, with failure text and source location.'
}

$cancelPath = Join-Path $outputDir 'cancelled.jsonl'
$startInfo = [Diagnostics.ProcessStartInfo]::new($runner)
$startInfo.UseShellExecute = $false
foreach ($argument in @('run', $sample, '--include', 'LongRunning', '--events', $cancelPath)) {
    $startInfo.ArgumentList.Add($argument)
}
$process = [Diagnostics.Process]::Start($startInfo)
try {
    $deadline = [DateTime]::UtcNow.AddSeconds(10)
    $visible = $false
    while (!$process.HasExited -and [DateTime]::UtcNow -lt $deadline) {
        if (Test-Path -LiteralPath $cancelPath) {
            $file = [IO.File]::Open($cancelPath, 'Open', 'Read', 'ReadWrite')
            $reader = [IO.StreamReader]::new($file)
            try { $visible = $reader.ReadToEnd() -match 'legacy cancellation marker' }
            finally { $reader.Dispose() }
            if ($visible) { break }
        }
        Start-Sleep -Milliseconds 50
    }
    if (!$visible -or $process.HasExited) { throw 'Trace was not visible during the legacy test.' }
    $process.Kill($true)
    $process.WaitForExit()
    $retained = Get-Content -LiteralPath $cancelPath | ConvertFrom-Json
    if (!($retained | Where-Object { $_.kind -eq 'trace' -and $_.text -match 'legacy cancellation marker' }) -or
        ($retained | Where-Object kind -eq 'result')) {
        throw 'Termination should preserve the emitted trace without a final result.'
    }
}
finally {
    if (!$process.HasExited) { $process.Kill($true) }
    $process.Dispose()
}

Write-Output "Legacy Runner checks passed. Events are in $outputDir."
