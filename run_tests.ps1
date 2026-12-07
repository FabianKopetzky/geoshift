<#
.SYNOPSIS
    Runs the Low Poly Worldbuilder test suites (EditMode, PlayMode) in Unity batch mode.

.DESCRIPTION
    Finds the Unity project that contains this folder, picks the editor version from ProjectVersion.txt
    (override with -UnityPath or $env:UNITY_EDITOR), runs the requested suites, prints a summary and
    fails on test failures and on compiler warnings or errors in the tool's code.
    The Unity editor must not have the project open.

.EXAMPLE
    ./run_tests.ps1                      # both suites
    ./run_tests.ps1 -Platform EditMode -Filter "ArchitectureTests"
    ./run_tests.ps1 -CompileOnly         # compile and report warnings only
#>
param(
    [ValidateSet('All', 'EditMode', 'PlayMode')]
    [string]$Platform = 'All',
    [string]$Filter = '',
    [string]$UnityPath = $env:UNITY_EDITOR,
    [switch]$CompileOnly,
    [switch]$AllowWarnings
)

$ErrorActionPreference = 'Stop'
$toolRoot = $PSScriptRoot

# Find the project root (folder with ProjectSettings/ProjectVersion.txt).
$project = $toolRoot
while ($project -and -not (Test-Path (Join-Path $project 'ProjectSettings/ProjectVersion.txt'))) {
    $project = Split-Path $project -Parent
}
if (-not $project) { throw 'No Unity project found above ' + $toolRoot }

$toolRel = $toolRoot.Substring($project.Length).TrimStart('\', '/').Replace('\', '/')

if (-not $UnityPath) {
    $version = (Select-String -Path (Join-Path $project 'ProjectSettings/ProjectVersion.txt') -Pattern '^m_EditorVersion:\s*(.+)$').Matches[0].Groups[1].Value.Trim()
    if ($IsMacOS) { $UnityPath = "/Applications/Unity/Hub/Editor/$version/Unity.app/Contents/MacOS/Unity" }
    elseif ($IsLinux) { $UnityPath = "$HOME/Unity/Hub/Editor/$version/Editor/Unity" }
    else { $UnityPath = "C:\Program Files\Unity\Hub\Editor\$version\Editor\Unity.exe" }
}
if (-not (Test-Path $UnityPath)) { throw "Unity editor not found at '$UnityPath'. Set -UnityPath or `$env:UNITY_EDITOR." }
if (Test-Path (Join-Path $project 'Temp/UnityLockfile')) {
    try { [IO.File]::Open((Join-Path $project 'Temp/UnityLockfile'), 'Open', 'ReadWrite', 'None').Close() }
    catch { throw 'The project is open in the Unity editor. Close it first.' }
}

$out = Join-Path $project 'Logs/LPW'
New-Item -ItemType Directory -Force $out | Out-Null

function Get-CompilerIssues([string]$log) {
    if (-not (Test-Path $log)) { return @() }
    $pattern = [regex]::Escape($toolRel).Replace('/', '[\\/]') + '.*(warning|error) CS\d+'
    Select-String -Path $log -Pattern $pattern | ForEach-Object { $_.Line.Trim() } | Sort-Object -Unique
}

function Invoke-Unity([string[]]$arguments) {
    $p = Start-Process -FilePath $UnityPath -ArgumentList $arguments -Wait -PassThru -NoNewWindow
    return $p.ExitCode
}

$failed = $false
$issues = @()

if ($CompileOnly) {
    $log = Join-Path $out 'compile.log'
    $code = Invoke-Unity @('-batchmode', '-quit', '-projectPath', "`"$project`"", '-logFile', "`"$log`"")
    $issues += Get-CompilerIssues $log
    if ($code -ne 0) { Write-Host "Unity exited with code $code (see $log)" -ForegroundColor Red; $failed = $true }
}
else {
    $platforms = if ($Platform -eq 'All') { @('EditMode', 'PlayMode') } else { @($Platform) }
    foreach ($p in $platforms) {
        $xml = Join-Path $out "results-$p.xml"
        $log = Join-Path $out "log-$p.log"
        Remove-Item $xml -ErrorAction SilentlyContinue
        $unityArgs = @('-batchmode', '-projectPath', "`"$project`"", '-runTests', '-testPlatform', $p,
            '-testResults', "`"$xml`"", '-logFile', "`"$log`"")
        if ($Filter) { $unityArgs += @('-testFilter', "`"$Filter`"") }
        $code = Invoke-Unity $unityArgs
        $issues += Get-CompilerIssues $log

        if (-not (Test-Path $xml)) {
            Write-Host "[$p] no results (exit code $code). See $log" -ForegroundColor Red
            $failed = $true
            continue
        }
        [xml]$doc = Get-Content $xml
        $run = $doc.'test-run'
        $color = if ([int]$run.failed -gt 0) { 'Red' } else { 'Green' }
        Write-Host ("[{0}] total {1}, passed {2}, failed {3}, skipped {4}, {5:N1}s" -f $p, $run.total, $run.passed, $run.failed, $run.skipped, [double]::Parse(([string]$run.duration).Replace(",", "."), [cultureinfo]::InvariantCulture)) -ForegroundColor $color
        foreach ($case in $doc.SelectNodes("//test-case[@result='Failed']")) {
            Write-Host ("  FAIL {0}" -f $case.fullname) -ForegroundColor Red
            $msg = $case.failure.message.'#cdata-section'
            if ($msg) { Write-Host ('       ' + ($msg.Trim() -replace "`n", "`n       ")) }
        }
        if ([int]$run.failed -gt 0 -or $code -ne 0) { $failed = $true }
    }
}

$issues = $issues | Sort-Object -Unique
if ($issues.Count -gt 0) {
    Write-Host "Compiler issues in $toolRel ($($issues.Count)):" -ForegroundColor Yellow
    $issues | ForEach-Object { Write-Host "  $_" }
    if (-not $AllowWarnings -or ($issues -match 'error CS')) { $failed = $true }
}
else {
    Write-Host "No compiler warnings or errors in $toolRel." -ForegroundColor Green
}

if ($failed) { exit 1 }
exit 0
