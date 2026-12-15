param([string]$RunnerPath)

$ErrorActionPreference = 'Stop'

$repo = Split-Path -Parent $PSScriptRoot
$runner = if ($RunnerPath) { (Resolve-Path -LiteralPath $RunnerPath).Path }
    else { Join-Path $repo 'src/MyNUnit.Runner/bin/Debug/net6.0/MyNUnit.Runner.dll' }
$sample = Join-Path $repo 'tests/MyNUnit.SampleTests/bin/Debug/net6.0/MyNUnit.SampleTests.dll'
$outputDir = Join-Path $repo ('artifacts/verify-' + [guid]::NewGuid())
New-Item -ItemType Directory -Path $outputDir | Out-Null

function Invoke-Runner($command, $name, $expectedExitCode, [string[]]$arguments) {
    $outputFile = Join-Path $outputDir "$name.jsonl"
    & dotnet $runner $command $sample --events $outputFile @arguments
    if ($LASTEXITCODE -ne $expectedExitCode) {
        throw "$name returned $LASTEXITCODE. Expected $expectedExitCode. See $outputFile."
    }
    Get-Content -LiteralPath $outputFile | ConvertFrom-Json
}

function Get-ResultCases($events, $kind) {
    $result = $events | Where-Object kind -eq $kind | Select-Object -Last 1
    if (!$result) { throw "Missing $kind event." }
    ([xml]$result.xml).SelectNodes('//test-case')
}

$filtered = Invoke-Runner run categories 0 @('--include', 'Smoke', '--include', 'Network',
    '--exclude', 'Quarantined', '--match-all')
$preview = @(Get-ResultCases $filtered discovery)
$executed = @(Get-ResultCases $filtered result)
if ($preview.Count -ne 2 -or $executed.Count -ne 2 -or
    (Compare-Object $preview.fullname $executed.fullname)) {
    throw 'Category preview and execution should contain exactly the same two parameterized cases.'
}
foreach ($value in 1, 2) {
    $case = $executed | Where-Object { $_.name -eq "WritesAllOutput($value)" }
    if (!$case -or $case.result -ne 'Passed' -or $case.output.InnerText -notmatch "console-$value" -or
        $case.output.InnerText -notmatch "context-out-$value") {
        throw "Missing buffered output for case $value."
    }
    $trace = $filtered | Where-Object { $_.kind -eq 'trace' -and $_.testId -eq $case.id }
    if (-not ($trace.text -match "trace-$value") -or -not ($trace.text -match "trace-info-$value")) {
        throw "Trace is missing or misattributed for case $value."
    }
    $immediate = foreach ($event in $filtered) {
        if ($event.kind -ne 'nunit-event') { continue }
        $node = ([xml]$event.xml).DocumentElement
        if ($node.Name -eq 'test-output' -and $node.GetAttribute('testid') -eq $case.id) {
            $node.InnerText
        }
    }
    if (-not ($immediate -match "error-$value") -or -not ($immediate -match "progress-$value")) {
        throw "Error or progress output is missing or misattributed for case $value."
    }
}

$failures = Invoke-Runner run failures 1 @('--include', 'Quarantined', '--include', 'Skip')
$cases = @(Get-ResultCases $failures result)
$failed = $cases | Where-Object result -eq Failed
if ($cases.Count -ne 2 -or -not ($cases | Where-Object result -eq Skipped) -or
    $failed.failure.message.InnerText -notmatch 'Expected: 42' -or
    $failed.failure.'stack-trace'.InnerText -notmatch 'RunnerSamples\.cs:line \d+') {
    throw 'Expected a skipped test and a failure with assertion text and source line.'
}

$parameterized = Invoke-Runner run one-case 0 @('--test', $executed[0].fullname)
if (@(Get-ResultCases $parameterized result).Count -ne 1) {
    throw 'Selecting a parameterized case should execute exactly one test.'
}

$noTests = Invoke-Runner run no-match 3 @('--include', 'NoSuchCategory')
if (-not ($noTests | Where-Object kind -eq 'no-tests')) {
    throw 'An empty selection should produce a no-tests event.'
}

$coded = Invoke-Runner run error-codes 1 @('--include', 'ErrorCodes')
$codedCases = @(Get-ResultCases $coded result)
$codingEvents = @($coded | Where-Object kind -eq failure-code)
$nativeCase = $codedCases | Where-Object name -eq ReportsThrownCode
if ($codingEvents.Count -ne 1 -or $codingEvents[0].testId -ne $nativeCase.id -or
    $codingEvents[0].error.code -ne 12345) {
    throw 'Expected exactly one code for the exception that failed its test.'
}

$custom = Invoke-Runner run custom-code 1 @('--include', 'CustomCode')
$customCodes = @($custom | Where-Object kind -eq failure-code)
if ($customCodes.Count -ne 1 -or $customCodes[0].error.code -ne 4567) {
    throw 'Expected the public integer Code from the custom exception.'
}

$cancelPath = Join-Path $outputDir 'cancelled.jsonl'
$startInfo = [System.Diagnostics.ProcessStartInfo]::new('dotnet')
$startInfo.UseShellExecute = $false
foreach ($argument in @($runner, 'run', $sample, '--include', 'LongRunning', '--events', $cancelPath)) {
    $startInfo.ArgumentList.Add($argument)
}
$process = [System.Diagnostics.Process]::Start($startInfo)
try {
    $deadline = [DateTime]::UtcNow.AddSeconds(10)
    $started = $false
    while (!$process.HasExited -and [DateTime]::UtcNow -lt $deadline) {
        if (Test-Path -LiteralPath $cancelPath) {
            # Request shared access so progress can be read while the Runner is writing.
            $file = [IO.File]::Open($cancelPath, 'Open', 'Read', 'ReadWrite')
            $reader = [IO.StreamReader]::new($file)
            try { $started = $reader.ReadToEnd() -match 'sample running' }
            finally { $reader.Dispose() }
            if ($started) { break }
        }
        Start-Sleep -Milliseconds 50
    }
    if (!$started -or $process.HasExited) { throw 'Trace was not visible during the running test.' }
    $process.Kill($true)
    $process.WaitForExit()
    $cancelEvents = Get-Content -LiteralPath $cancelPath | ConvertFrom-Json
    if (-not ($cancelEvents | Where-Object kind -eq trace) -or
        ($cancelEvents | Where-Object kind -eq result)) {
        throw 'Termination should preserve emitted Trace and leave the unfinished run without a final result.'
    }
}
finally {
    if (!$process.HasExited) { $process.Kill($true) }
    $process.Dispose()
}

Write-Output "Runner checks passed. Events are in $outputDir."
