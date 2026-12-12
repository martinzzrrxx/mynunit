param([Parameter(Mandatory)][string]$PublishDirectory)

$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$package = (Resolve-Path -LiteralPath $PublishDirectory).Path
$lab = Join-Path $repo 'tests/MyNUnit.DesktopSmoke/bin/Debug/net10.0'
$smoke = Join-Path $lab 'MyNUnit.DesktopSmoke.dll'
$sample = Join-Path $repo 'tests/MyNUnit.SampleTests/bin/Debug/net6.0/MyNUnit.SampleTests.dll'
$arguments = @($sample)

if (!(Test-Path -LiteralPath $smoke)) { throw 'Build tests/MyNUnit.DesktopSmoke before running the desktop checks.' }
Copy-Item -LiteralPath (Join-Path $package 'Runner') -Destination $lab -Recurse -Force
if ($IsWindows) {
    Copy-Item -LiteralPath (Join-Path $package 'LegacyRunner') -Destination $lab -Recurse -Force
    $arguments += Join-Path $repo 'tests/MyNUnit.LegacySampleTests/bin/Debug/net48/MyNUnit.LegacySampleTests.dll'
} elseif (Test-Path -LiteralPath (Join-Path $package 'LegacyRunner')) {
    throw 'The macOS package should contain only the modern Runner.'
}

& dotnet $smoke @arguments
exit $LASTEXITCODE
