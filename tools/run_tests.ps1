# Builds Game Guards and its offline checks, runs every check mode in its own process, and totals the results.
#   powershell -NoProfile -ExecutionPolicy Bypass -File tools\run_tests.ps1 [-Detailed]
# Exit code 0 only when every mode ran to its RESULT line with no FAIL. SKIP lines are checks on a real DLL that wasn't
# found (a mod that isn't installed, or is disabled); they don't fail the run, but compare the count with the last run.
param([switch]$Detailed)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$harnessProj = Join-Path $root 'tests\ggtest\ggtest.csproj'
$exe = Join-Path $root 'tests\ggtest\bin\Release\net472\ggtest.exe'

function Invoke-Build([string]$project) {
    $out = @(& dotnet build $project -c Release -nologo 2>&1)
    if ($LASTEXITCODE -ne 0) {
        $out | Where-Object { $_ -match ' error ' } | Select-Object -Unique | ForEach-Object { Write-Host $_ }
        throw "Build failed: $project"
    }
}

Write-Host 'Building the patcher and the checks...'
# The stepaside and loadpath modes read the built CompatShield.dll, so build it from this checkout's CompatShield.cs first.
# When there's no CompatShield checkout next to this one (or at $env:COMPATSHIELD_REPO), those checks are skipped.
$compatShield = if ($env:COMPATSHIELD_REPO) { $env:COMPATSHIELD_REPO } else { Join-Path (Split-Path -Parent $root) 'CompatShield' }
$env:GGTEST_COMPATSHIELD_REPO = $compatShield
if (Test-Path -LiteralPath (Join-Path $compatShield 'CompatShield.csproj')) { Invoke-Build (Join-Path $compatShield 'CompatShield.csproj') }
else { Write-Host "No CompatShield checkout at $compatShield; the checks that compare with it will be skipped." }
Invoke-Build (Join-Path $root 'GameGuards.csproj')
Invoke-Build $harnessProj

$modeList = @(& $exe modes)
if ($LASTEXITCODE -ne 0 -or $modeList.Count -eq 0) { throw 'ggtest.exe could not list its modes' }
$modes = $modeList[0].Split(' ', [System.StringSplitOptions]::RemoveEmptyEntries)

$pass = 0; $fail = 0; $skip = 0; $broken = @()
foreach ($mode in $modes) {
    $lines = @(& $exe $mode 2>&1 | ForEach-Object { "$_" })
    $code = $LASTEXITCODE
    $p = @($lines | Where-Object { $_ -like 'PASS *' }).Count
    $f = @($lines | Where-Object { $_ -like 'FAIL *' }).Count
    $s = @($lines | Where-Object { $_ -like 'SKIP *' }).Count
    $finished = @($lines | Where-Object { $_ -like "RESULT ${mode}:*" }).Count -gt 0
    $pass += $p; $fail += $f; $skip += $s
    if (-not $finished -or ($code -ne 0 -and $f -eq 0)) { $broken += $mode; $fail++ }
    Write-Host ('{0,-17} {1,3} pass  {2,2} fail  {3,2} skip{4}' -f $mode, $p, $f, $s, $(if (-not $finished) { '  (crashed before its RESULT line)' } else { '' }))
    foreach ($line in $lines) {
        if ($Detailed -or $line -like 'FAIL *' -or $line -like 'SKIP *' -or -not $finished) { Write-Host "    $line" }
    }
}

Write-Host ''
Write-Host ("TOTAL: {0} pass, {1} fail, {2} skip" -f $pass, $fail, $skip)
if ($broken.Count -gt 0) { Write-Host ('Modes that crashed: ' + ($broken -join ', ')) }
if ($fail -gt 0) { exit 1 }
exit 0
