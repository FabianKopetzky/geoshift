<#
.SYNOPSIS
    Builds, checks and publishes a new version of the Geoshift package from the committed state of this repository.

.DESCRIPTION
    1. Assembles the release from HEAD, without development files (tests, benchmarks, demo scenes, developer notes).
    2. Compares it with the previous release: asset GUIDs, public API, serialized fields, enum values, shader properties.
       Anything that could break a project using the package stops the release, unless -AllowBreaking is given.
    3. Installs it in a separate Unity project (%LOCALAPPDATA%\Geoshift\Check): updates worlds made with the previous
       release, adds the development files there to run the tests, builds and runs a player. Then replaces the package
       by the classic asset (.unitypackage, installs to Assets/Geoshift) and opens the same worlds with it.
    4. Publishes to the release repository (default: geoshift-releases next to the Unity project) as a commit and tag, as
       a .tgz and as a .unitypackage, then commits version and changelog here ("Release x.y.z") with a tag.
    Nothing is published if a step fails. Nothing is pushed to a server.
    This project may stay open in Unity; only committed files are released.

.EXAMPLE
    ./release.ps1                  # next patch version
    ./release.ps1 -CheckOnly       # everything except publishing
    ./release.ps1 -RestoreOnly     # restores the last release if the release repository is missing
    ./release.ps1 -Il2Cpp          # also builds and runs an IL2CPP player
    ./release.ps1 -AllowBreaking   # breaking release: next minor version (major from 1.0.0 on)
#>
#Requires -Version 7
param(
    [ValidatePattern('^\d+\.\d+\.\d+$')][string]$Version,
    [ValidateSet('Patch', 'Minor', 'Major')][string]$Bump = 'Patch',
    [switch]$AllowBreaking,
    [switch]$CheckOnly,
    [switch]$RestoreOnly,
    [switch]$SkipTests,
    [switch]$SkipPlayer,
    [switch]$Il2Cpp,
    [switch]$FreshProject,
    [string]$ReleaseRoot,
    [string]$UnityPath = $env:UNITY_EDITOR
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
$tool = $PSScriptRoot
$clock = [Diagnostics.Stopwatch]::StartNew()

function Say([string]$text, [string]$color = 'Cyan') { Write-Host ('[{0:hh\:mm\:ss}] {1}' -f $clock.Elapsed, $text) -ForegroundColor $color }

# Invoke-Git <folder> <git arguments>: output lines, or an exception. Uses $args so that options like -m reach git.
function Invoke-Git {
    $dir, $rest = $args
    $output = & git.exe -C $dir @rest 2>&1
    if ($LASTEXITCODE -ne 0) { throw "git $($rest -join ' ') failed in ${dir}:`n$($output -join "`n")" }
    $output | Where-Object { $_ -is [string] }
}

# --- Locations -------------------------------------------------------------------------------------------------------
$project = $tool
while ($project -and -not (Test-Path (Join-Path $project 'ProjectSettings/ProjectVersion.txt'))) { $project = Split-Path $project -Parent }
if (-not $project) { throw "No Unity project found above $tool" }
$unityVersion = (Select-String -Path (Join-Path $project 'ProjectSettings/ProjectVersion.txt') -Pattern '^m_EditorVersion:\s*(.+)$').Matches[0].Groups[1].Value.Trim()
if (-not $UnityPath) { $UnityPath = "C:\Program Files\Unity\Hub\Editor\$unityVersion\Editor\Unity.exe" }
if (-not (Test-Path $UnityPath)) { throw "Unity editor not found at '$UnityPath'. Set -UnityPath or `$env:UNITY_EDITOR." }
if (-not $ReleaseRoot) { $ReleaseRoot = Join-Path (Split-Path $project -Parent) 'geoshift-releases' }
$releaseRepo = Join-Path $ReleaseRoot 'geoshift.git'

# Development files in the shipped folders. They never ship; the check project gets them back to run the tests.
$developmentFolder = 'Editor/Benchmarks'
$developmentScripts = 'Runtime/Debugging/*Recorder.cs'
$developmentApi = '\|LowPolyWorldbuilder\.(Editor\.Benchmarks\.|Debugging\.\w+Recorder\b)'
$cache = Join-Path $env:LOCALAPPDATA 'Geoshift'
$work = Join-Path $cache 'Work'
$check = Join-Path $cache 'Check'
$logs = Join-Path $cache 'Logs'
$surfaceSource = Join-Path $tool 'Release~/api-surface.txt'

# --- Source state ----------------------------------------------------------------------------------------------------
$changed = @(Invoke-Git $tool status --porcelain --untracked-files=no)
$forgotten = @(Invoke-Git $tool status --porcelain --untracked-files=all '--' Runtime Editor Shaders Resources Tests Documentation | Where-Object { $_.StartsWith('??') })
if ($changed.Count + $forgotten.Count -gt 0) {
    throw "Commit these changes first; a release contains only committed files:`n$(($changed + $forgotten) -join "`n")"
}
$head = Invoke-Git $tool rev-parse --short HEAD
$sourceManifest = Get-Content (Join-Path $tool 'package.json') -Raw | ConvertFrom-Json
$packageName = $sourceManifest.name

# --- Release content -------------------------------------------------------------------------------------------------
$export = Join-Path $cache 'Export'

# Fills the empty working copy with the release of a source revision, without development files.
function Copy-Release([string]$revision) {
    if (Test-Path $export) { Remove-Item $export -Recurse -Force }
    $zip = Join-Path $cache 'export.zip'
    Invoke-Git $tool -c core.autocrlf=false archive --format=zip -o $zip $revision
    Expand-Archive $zip $export
    Remove-Item $zip

    foreach ($folder in 'Runtime', 'Editor', 'Shaders', 'Resources') {
        Copy-Item (Join-Path $export $folder) $work -Recurse
        Copy-Item (Join-Path $export "$folder.meta") $work
    }
    foreach ($file in 'package.json', 'CHANGELOG.md', 'LICENSE.md') {
        Copy-Item (Join-Path $export $file), (Join-Path $export "$file.meta") $work
    }
    Remove-Item (Join-Path $work $developmentFolder), (Join-Path $work "$developmentFolder.meta") -Recurse -Force
    Remove-Item (Join-Path $work $developmentScripts), (Join-Path $work "$developmentScripts.meta") -Force
    $samples = Join-Path $work 'Samples~'
    New-Item -ItemType Directory $samples | Out-Null
    Copy-Item (Join-Path $export 'Samples/BakeProcessors') (Join-Path $samples 'BakeProcessor') -Recurse
    Copy-Item (Join-Path $export 'Documentation') (Join-Path $work 'Documentation~') -Recurse
    Get-ChildItem (Join-Path $work 'Documentation~') -Recurse -File -Filter '*.meta' | Remove-Item
    $leaks = @(Get-ChildItem $work -Recurse -File -Include '*.cs', '*.asmdef', '*.asmref' | Select-String -Pattern 'Geoshift/Development', 'LowPolyWorldbuilder\.Tests"', 'nunit' -SimpleMatch:$false |
            Where-Object { $_.Path -notmatch 'AssemblyInfo\.cs$' })
    if ($leaks) { throw "Development code in the release:`n$(($leaks | ForEach-Object { "$($_.Path):$($_.LineNumber) $($_.Line.Trim())" }) -join "`n")" }
    [IO.File]::WriteAllText((Join-Path $work '.gitattributes'), "* -text`n")
}

# The classic asset: a .unitypackage (gzipped tar, one folder per GUID) that installs to Assets/Geoshift.
function New-UnityPackage([string]$file) {
    $stage = Join-Path $cache 'UnityPackage'
    $content = Join-Path $cache 'Asset'
    foreach ($old in $stage, $content, $file) { if (Test-Path $old) { Remove-Item $old -Recurse -Force } }
    New-Item -ItemType Directory $stage, $content | Out-Null
    foreach ($item in 'Runtime', 'Editor', 'Shaders', 'Resources', 'package.json') { Copy-Item (Join-Path $work $item), (Join-Path $work "$item.meta") $content -Recurse }
    Copy-Item (Join-Path $export 'Documentation'), (Join-Path $export 'Documentation.meta') $content -Recurse
    Remove-Item (Join-Path $content 'Editor/Core/PackageUpdater.cs*') # only for the package form
    [IO.File]::WriteAllText("$content.meta", "fileFormatVersion: 2`nguid: 6c1f0f3f6c0b4d0e9a5e2b7d41c8a9f3`nfolderAsset: yes`nDefaultImporter:`n  externalObjects: {}`n  userData: `n  assetBundleName: `n  assetBundleVariant: `n")
    $guids = [Collections.Generic.HashSet[string]]::new()
    foreach ($meta in @(Get-Item "$content.meta") + @(Get-ChildItem $content -Recurse -File -Filter '*.meta')) {
        $source = $meta.FullName.Substring(0, $meta.FullName.Length - 5)
        $guid = [regex]::Match([IO.File]::ReadAllText($meta.FullName), '(?m)^guid: ([0-9a-f]{32})').Groups[1].Value
        if (-not $guid -or -not $guids.Add($guid)) { throw "Missing or duplicate GUID: $($meta.FullName)" }
        $entry = New-Item -ItemType Directory (Join-Path $stage $guid)
        Copy-Item $meta.FullName (Join-Path $entry 'asset.meta')
        if (Test-Path $source -PathType Leaf) { Copy-Item $source (Join-Path $entry 'asset') }
        [IO.File]::WriteAllText((Join-Path $entry 'pathname'), ('Assets/Geoshift' + $source.Substring($content.Length).Replace('\', '/')))
    }
    $list = Join-Path $cache 'UnityPackage.txt'
    [IO.File]::WriteAllText($list, ($guids -join "`n") + "`n")
    & "$env:SystemRoot\System32\tar.exe" -czf $file -C $stage -T $list
    if ($LASTEXITCODE -ne 0) { throw 'Creating the .unitypackage failed.' }
    Remove-Item $stage, $content, "$content.meta", $list -Recurse -Force
}

# The release repository is not backed up: if it is missing, the last release is made again from its tag in this repository.
# The API list comes from Release~/api-surface.txt, which every release updates.
function Restore-LastRelease {
    $last = Invoke-Git $tool tag --list 'v*' | ForEach-Object { [version]$_.Substring(1) } | Sort-Object | Select-Object -Last 1
    if (-not $last) {
        if (Test-Path $surfaceSource) { throw 'The release repository is missing, and so are the version tags to restore it from. Run: git fetch --tags' }
        return
    }
    Say "Restore release $last from its tag"
    Invoke-Git $work init --quiet -b main
    Invoke-Git $work config core.autocrlf false
    Copy-Release "v$last"
    New-Item -ItemType Directory (Join-Path $work '.release') | Out-Null
    Copy-Item $surfaceSource (Join-Path $work '.release/api-surface.txt')
    Invoke-Git $work add -A
    Invoke-Git $work commit --quiet -m "Geoshift $last" -m "Restored from source tag v$last"
    Invoke-Git $work tag -a "v$last" -m "Geoshift $last"
    New-Item -ItemType Directory -Force $ReleaseRoot | Out-Null
    Invoke-Git $work archive --format=tar.gz --prefix=package/ -o (Join-Path $ReleaseRoot "$packageName-$last.tgz") HEAD
    New-UnityPackage (Join-Path $ReleaseRoot "Geoshift-$last.unitypackage")
    Invoke-Git $cache clone --quiet --bare $work $releaseRepo
    Remove-Item $work -Recurse -Force
    New-Item -ItemType Directory $work | Out-Null
}

# --- Previous release and new version --------------------------------------------------------------------------------
New-Item -ItemType Directory -Force $cache, $logs | Out-Null
if (Test-Path $work) { Remove-Item $work -Recurse -Force }
New-Item -ItemType Directory $work | Out-Null
$previous = $null
if (-not (Test-Path $releaseRepo)) { Restore-LastRelease }
if ($RestoreOnly) { Say "The last release is in $ReleaseRoot" 'Green'; exit 0 }
if (Test-Path $releaseRepo) {
    Invoke-Git $cache clone --quiet -c core.autocrlf=false $releaseRepo $work
    $previous = Invoke-Git $work tag --list 'v*' | ForEach-Object { [version]$_.Substring(1) } | Sort-Object | Select-Object -Last 1
}
else {
    Invoke-Git $work init --quiet -b main
    Invoke-Git $work config core.autocrlf false
}
if (-not $Version) {
    if (-not $previous) { $Version = $sourceManifest.version }
    else {
        if ($AllowBreaking -and $Bump -eq 'Patch') { $Bump = if ($previous.Major -eq 0) { 'Minor' } else { 'Major' } }
        $Version = switch ($Bump) {
            'Major' { "$($previous.Major + 1).0.0" }
            'Minor' { "$($previous.Major).$($previous.Minor + 1).0" }
            'Patch' { "$($previous.Major).$($previous.Minor).$($previous.Build + 1)" }
        }
    }
}
if ($previous) {
    $next = [version]$Version
    if ($next -le $previous) { throw "Version $Version is not newer than the last release $previous." }
    $sameLine = $next.Major -eq $previous.Major -and ($previous.Major -gt 0 -or $next.Minor -eq $previous.Minor)
    if ($AllowBreaking -and $sameLine) { throw "A breaking release needs a higher $($previous.Major -gt 0 ? 'major' : 'minor') version than $previous, not $Version." }
}
Say "Geoshift $Version from commit $head (previous release: $($previous ? $previous : 'none'))"

# --- Assemble --------------------------------------------------------------------------------------------------------
function Get-Guids([string]$root) {
    $map = @{}
    foreach ($meta in Get-ChildItem $root -Recurse -File -Filter '*.meta') {
        $rel = [IO.Path]::GetRelativePath($root, $meta.FullName).Replace('\', '/')
        if ($rel.StartsWith('Samples~/')) { continue }
        $guid = [regex]::Match([IO.File]::ReadAllText($meta.FullName), '(?m)^guid: ([0-9a-f]{32})').Groups[1].Value
        if (-not $guid) { throw "No GUID in $rel" }
        if ($map.ContainsKey($guid)) { throw "GUID $guid is used by both $($map[$guid]) and $rel" }
        $map[$guid] = $rel.Substring(0, $rel.Length - 5)
    }
    return $map
}

function Get-ShaderNames([string]$root) {
    foreach ($file in Get-ChildItem (Join-Path $root 'Shaders') -Recurse -File -Filter '*.shader') {
        $text = [IO.File]::ReadAllText($file.FullName)
        $shader = [regex]::Match($text, '(?m)^\s*Shader\s+"([^"]+)"').Groups[1].Value
        if ($shader.StartsWith('Hidden/')) { continue }
        "shader $shader"
        $block = [regex]::Match($text, '(?s)\bProperties\s*\{(.*?)\n\s*SubShader').Groups[1].Value
        foreach ($m in [regex]::Matches($block, '(?m)^\s*(?:\[[^\]]*\]\s*)*(_\w+)\s*\("')) { "property $($m.Groups[1].Value) of shader $shader" }
    }
}

$oldGuids = @{}; $oldShaders = @(); $oldSurface = @()
if ($previous) {
    $oldGuids = Get-Guids $work
    $oldShaders = @(Get-ShaderNames $work)
    $oldSurface = [IO.File]::ReadAllLines((Join-Path $work '.release/api-surface.txt'))
}
Get-ChildItem $work -Force | Where-Object Name -ne '.git' | Remove-Item -Recurse -Force
Copy-Release 'HEAD'

$today = Get-Date -Format 'yyyy-MM-dd'
function Set-Version([string]$root) {
    $manifest = Join-Path $root 'package.json'
    [IO.File]::WriteAllText($manifest, ([regex]'"version": "[^"]*"').Replace([IO.File]::ReadAllText($manifest), "`"version`": `"$Version`"", 1))
    $log = Join-Path $root 'CHANGELOG.md'
    $text = [IO.File]::ReadAllText($log)
    if ($text -notmatch '(?m)^## \[Unreleased\]') { throw 'CHANGELOG.md has no [Unreleased] section.' }
    if ($text -notmatch "(?m)^## \[$([regex]::Escape($Version))\]") {
        $nl = $text.Contains("`r`n") ? "`r`n" : "`n"
        [IO.File]::WriteAllText($log, ([regex]'## \[Unreleased\]').Replace($text, "## [Unreleased]$nl$nl## [$Version] - $today", 1))
    }
}
Set-Version $work

# Every asset of a read-only package needs its .meta file, or Unity ignores it.
$missing = @(Get-ChildItem $work -Recurse | Where-Object {
        $rel = [IO.Path]::GetRelativePath($work, $_.FullName).Replace('\', '/')
        $_.Extension -ne '.meta' -and $rel -notmatch '(^|/)\.' -and $rel -notmatch '^[^/]*~(/[^/]+)?$' -and
        $rel -notmatch '^Documentation~/' -and -not (Test-Path -LiteralPath "$($_.FullName).meta")
    })
if ($missing) { throw "Files without a .meta file (open the project in Unity once and commit them):`n$(($missing.FullName) -join "`n")" }

# --- Compatibility: assets and shaders -------------------------------------------------------------------------------
$breaking = [Collections.Generic.List[string]]::new()
$notes = [Collections.Generic.List[string]]::new()

function Assert-Compatible {
    if ($notes.Count) { Say "Editor API changes (matter only for projects with their own editor code):`n  $($notes -join "`n  ")" 'DarkYellow' }
    if (-not $breaking.Count) { return }
    $list = '  ' + ($breaking -join "`n  ")
    if (-not $AllowBreaking) { throw "This version could break projects that use ${previous}:`n$list`nKeep the old names (for fields: [FormerlySerializedAs]), or release with -AllowBreaking." }
    Say "Breaking changes (allowed):`n$list" 'Yellow'
}

$newGuids = Get-Guids $work
foreach ($guid in $oldGuids.Keys) {
    if (-not $newGuids.ContainsKey($guid) -and $oldGuids[$guid] -notmatch '^Tests(/|$)') { $breaking.Add("asset removed or its GUID changed: $($oldGuids[$guid])") }
}
$newShaders = @(Get-ShaderNames $work)
$oldShaders | Where-Object { $_ -notin $newShaders } | ForEach-Object { $breaking.Add("removed: $_") }
Assert-Compatible

# --- Check project ---------------------------------------------------------------------------------------------------
if ($FreshProject -and (Test-Path $check)) { Remove-Item $check -Recurse -Force }
New-Item -ItemType Directory -Force "$check/Assets/Editor", "$check/Packages", "$check/ProjectSettings", "$check/Logs" | Out-Null
function Remove-FromCheck([string[]]$folders) {
    foreach ($folder in $folders) {
        foreach ($path in "$check/Assets/$folder", "$check/Assets/$folder.meta") { if (Test-Path $path) { Remove-Item $path -Recurse -Force } }
    }
}
$developmentInCheck = 'GeoshiftDevelopment', 'Samples'
Remove-FromCheck ($developmentInCheck + 'Geoshift' + '_WorldData')
Remove-Item "$check/Assets/Editor/*" -Recurse -Force -ErrorAction SilentlyContinue
[IO.File]::WriteAllText("$check/ProjectSettings/ProjectVersion.txt", "m_EditorVersion: $unityVersion`n")
Copy-Item (Join-Path $tool 'Release~/PackageCheck.cs') "$check/Assets/Editor/PackageCheck.cs" -Force
$pack = Join-Path $project 'Assets/PolyG' # test foliage
if ((Test-Path $pack) -and -not (Test-Path "$check/Assets/PolyG")) { Copy-Item $pack "$check/Assets/PolyG" -Recurse }

function Install([string]$revision) {
    $url = 'file:///' + $work.Replace('\', '/') + '/.git#' + $revision
    $manifest = [ordered]@{ dependencies = [ordered]@{ $packageName = $url } }
    [IO.File]::WriteAllText("$check/Packages/manifest.json", ($manifest | ConvertTo-Json -Depth 5))
    Remove-Item "$check/Packages/packages-lock.json" -ErrorAction SilentlyContinue
}

# Puts benchmarks, recorders (into the package's own assemblies, by .asmref), tests and demo scenes into the check project.
function Add-Development {
    $dev = "$check/Assets/GeoshiftDevelopment"
    New-Item -ItemType Directory -Force "$dev/Runtime", "$check/Assets/Samples/Geoshift" | Out-Null
    Copy-Item (Join-Path $export $developmentFolder) "$dev/Editor" -Recurse
    Copy-Item (Join-Path $export $developmentScripts), (Join-Path $export "$developmentScripts.meta") "$dev/Runtime"
    [IO.File]::WriteAllText("$dev/Editor/Development.asmref", '{ "reference": "LowPolyWorldbuilder.Editor" }')
    [IO.File]::WriteAllText("$dev/Runtime/Development.asmref", '{ "reference": "LowPolyWorldbuilder.Runtime" }')
    Copy-Item (Join-Path $export 'Tests') "$dev/Tests" -Recurse
    Copy-Item (Join-Path $tool 'Release~/PlayerCheck.cs') "$check/Assets/Editor/PlayerCheck.cs" -Force
    Copy-Item (Join-Path $export 'Samples/Tickets') "$check/Assets/Samples/Geoshift/DemoScenes" -Recurse
    Get-ChildItem "$check/Assets/Samples/Geoshift/DemoScenes" -Recurse | Where-Object { $_.Name -match '^(Editor|Editor\.meta|Screenshots~)$|\.bak(\.meta)?$' } |
        ForEach-Object { if (Test-Path $_.FullName) { Remove-Item $_.FullName -Recurse -Force } }
}

function Remove-Development {
    Remove-FromCheck $developmentInCheck
    Remove-Item "$check/Assets/Editor/PlayerCheck.cs*" -Force
}

function Invoke-Unity([string]$id, [string[]]$arguments) {
    $log = Join-Path $logs "$id.log"
    $p = Start-Process -FilePath $UnityPath -ArgumentList (@('-batchmode', '-projectPath', "`"$check`"", '-logFile', "`"$log`"") + $arguments) -PassThru
    $null = $p.Handle # keeps the exit code available
    # Not Start-Process -Wait: it also waits for helper processes Unity leaves running, and can hang forever.
    if (-not $p.WaitForExit(60 * 60 * 1000)) { $p.Kill($true); throw "Unity did not finish within an hour, see $log" }
    $name = [regex]::Escape($packageName)
    $problems = @(Select-String -Path $log -Pattern "$name.*warning CS\d+", 'error CS\d+', '^Shader (error|warning) in .*Geoshift', "$name.*immutable folder", '^PACKAGECHECK FAILED', 'An error occurred while resolving packages' |
            ForEach-Object { $_.Line.Trim() } | Sort-Object -Unique)
    if ($problems) { throw "Problems in $log`:`n$($problems -join "`n")" }
    return $p.ExitCode
}

function Invoke-Check([string]$title, [string]$method) {
    Say $title
    $id = $method + ($method -eq 'BuildPlayer' ? "-$env:GEOSHIFT_CHECK_BACKEND" : "-$env:GEOSHIFT_CHECK_FORM")
    $code = Invoke-Unity $id @('-executeMethod', "$($method -eq 'BuildPlayer' ? 'PlayerCheck' : 'PackageCheck').$method")
    if ($code -ne 0) { throw "$title failed (exit code $code), see $(Join-Path $logs "$id.log")" }
}

function Invoke-Tests([string]$platform, [string]$filter) {
    $id = "Tests-$platform$($filter ? "-$filter" : '')"
    $xml = Join-Path $logs "$id.xml"
    Remove-Item $xml -ErrorAction SilentlyContinue
    $arguments = @('-runTests', '-testPlatform', $platform, '-testResults', "`"$xml`"")
    if ($filter) { $arguments += @('-testFilter', "`"$filter`"") }
    $code = Invoke-Unity $id $arguments
    if (-not (Test-Path $xml)) { throw "No $platform test results (exit code $code), see $(Join-Path $logs "$id.log")" }
    [xml]$doc = Get-Content $xml -Raw
    $run = $doc.'test-run'
    $bad = [int]$run.failed -gt 0 -or [int]$run.total -eq 0
    Say "$id`: $($run.passed) passed, $($run.failed) failed, $($run.skipped) skipped" ($bad ? 'Red' : 'Green')
    if ($bad) {
        $names = $doc.SelectNodes("//test-case[@result='Failed']") | ForEach-Object {
            $message = "$($_.failure.message.'#cdata-section')".Trim()
            "  $($_.fullname): $($message.Length -gt 600 ? $message.Substring(0, 600) + ' ...' : $message)"
        }
        throw "$platform tests failed (see $xml):`n$($names -join "`n")"
    }
}

Invoke-Git $work add -A
Invoke-Git $work commit --quiet -m "Geoshift $Version" -m "Source commit $head"
$candidate = Invoke-Git $work rev-parse HEAD

$env:GEOSHIFT_CHECK_FORM = 'package'
if ($previous) {
    Install "v$previous"
    Invoke-Check "Install $previous" 'Prepare'
    Invoke-Check "Create worlds with $previous" 'CreateWorlds'
    Install $candidate
    Invoke-Check "Update to $Version and open the worlds" 'VerifyWorlds'
}
else {
    Install $candidate
    Invoke-Check "Install $Version in an empty project" 'Prepare'
    Invoke-Check 'Create worlds' 'CreateWorlds'
    Invoke-Check 'Open the worlds again' 'VerifyWorlds'
}
Invoke-Check 'No development files in the package' 'VerifyRelease'
if (-not $SkipTests) { Invoke-Check 'Import the samples' 'ImportSamples' }
Remove-FromCheck 'Samples'

# --- Compatibility: API and serialized data --------------------------------------------------------------------------
Say 'List the API and serialized data'
Add-Development
$surfaceFile = Join-Path $cache 'api-surface.txt'
Remove-Item $surfaceFile -ErrorAction SilentlyContinue
$env:LPW_API_SURFACE = $surfaceFile
Invoke-Tests 'EditMode' 'PackageTests'
$surface = @([IO.File]::ReadAllLines($surfaceFile) | Where-Object { $_ -notmatch $developmentApi })
if ($previous) {
    $kinds = @{ T = 'type'; M = 'method'; F = 'field'; I = 'interface member'; E = 'enum value'; S = 'serialized field' }
    $new = [Collections.Generic.HashSet[string]]::new([string[]]$surface)
    $old = [Collections.Generic.HashSet[string]]::new([string[]]$oldSurface)
    foreach ($line in $oldSurface) {
        if ($new.Contains($line)) { continue }
        $assembly, $kind, $signature = $line.Split('|', 3)
        $text = "removed or changed $($kinds[$kind]): $signature"
        if ($assembly.EndsWith('.Editor') -and $kind -notin 'S', 'E', 'I') { $notes.Add($text) } else { $breaking.Add($text) }
    }
    foreach ($line in $surface) {
        $assembly, $kind, $signature = $line.Split('|', 3)
        if ($kind -ne 'I' -or $old.Contains($line)) { continue }
        $name = $signature.Substring(0, $signature.IndexOf('('))
        if ($old.Contains("$assembly|T|$($name.Substring(0, $name.LastIndexOf('.')))")) { $breaking.Add("new member that implementers must add: $signature") }
    }
}
Assert-Compatible
New-Item -ItemType Directory -Force (Join-Path $work '.release') | Out-Null
[IO.File]::WriteAllText((Join-Path $work '.release/api-surface.txt'), ($surface -join "`n") + "`n")

# --- Tests, players --------------------------------------------------------------------------------------------------
if (-not $SkipTests) {
    Say 'Run all tests against the installed package'
    Invoke-Tests 'EditMode'
    Invoke-Tests 'PlayMode'
}
if (-not $SkipPlayer) {
    foreach ($backend in @('Mono2x') + @($Il2Cpp ? 'IL2CPP' : @())) {
        $env:GEOSHIFT_CHECK_BACKEND = $backend
        Invoke-Check "Build and run a $backend player" 'BuildPlayer'
    }
}

# --- Classic asset ---------------------------------------------------------------------------------------------------
# Switches the check project from the package to the asset, as a project would, and opens the same worlds.
Say 'Replace the package by the classic asset'
Remove-Development
$assetPackage = Join-Path $cache "Geoshift-$Version.unitypackage"
New-UnityPackage $assetPackage
$dependencies = (Get-Content (Join-Path $work 'package.json') -Raw | ConvertFrom-Json).dependencies
[IO.File]::WriteAllText("$check/Packages/manifest.json", (@{ dependencies = $dependencies } | ConvertTo-Json -Depth 5))
Remove-Item "$check/Packages/packages-lock.json" -ErrorAction SilentlyContinue
Remove-Item "$check/Assets/Editor/PackageCheck.cs*" -Force # does not compile while the tool is not installed
if ((Invoke-Unity 'ImportAsset' @('-importPackage', "`"$assetPackage`"", '-quit')) -ne 0) { throw "Importing the asset failed, see $(Join-Path $logs 'ImportAsset.log')" }
Copy-Item (Join-Path $tool 'Release~/PackageCheck.cs') "$check/Assets/Editor/PackageCheck.cs"
$env:GEOSHIFT_CHECK_FORM = 'asset'
Invoke-Check 'No development files in the asset' 'VerifyRelease'
Invoke-Check 'Open the worlds with the asset' 'VerifyWorlds'

if ($CheckOnly) { Say 'All checks passed. Nothing was published (-CheckOnly).' 'Green'; exit 0 }

# --- Publish ---------------------------------------------------------------------------------------------------------
if ((Invoke-Git $tool rev-parse --short HEAD) -ne $head -or @(Invoke-Git $tool status --porcelain --untracked-files=no).Count) {
    throw 'The source repository changed during the release, so nothing was published. Commit and run the release again.'
}
Invoke-Git $work add -A
Invoke-Git $work commit --quiet --amend --no-edit
Invoke-Git $work tag -a "v$Version" -m "Geoshift $Version"
if (-not (Test-Path $releaseRepo)) {
    New-Item -ItemType Directory -Force $releaseRepo | Out-Null
    Invoke-Git $releaseRepo init --quiet --bare -b main
}
$tgz = Join-Path $ReleaseRoot "$packageName-$Version.tgz"
Invoke-Git $work archive --format=tar.gz --prefix=package/ -o $tgz HEAD
$published = Join-Path $ReleaseRoot (Split-Path $assetPackage -Leaf)
Copy-Item $assetPackage $published
Invoke-Git $work push --quiet --atomic $releaseRepo HEAD:main "v$Version"

Set-Version $tool
Copy-Item (Join-Path $work '.release/api-surface.txt') $surfaceSource -Force
Invoke-Git $tool add '--' $surfaceSource
Invoke-Git $tool commit --quiet -m "Release $Version" '--' package.json CHANGELOG.md 'Release~/api-surface.txt'
Invoke-Git $tool tag -a "v$Version" -m "Geoshift $Version"

Say "Released Geoshift $Version" 'Green'
Write-Host "  New project:      Package Manager > + > Install package from git URL > file:///$($releaseRepo.Replace('\', '/'))"
Write-Host '  Existing project: Tools > Geoshift > Update Package'
Write-Host "  Classic asset:    $published (installs to Assets/Geoshift; also for the Asset Store upload)"
Write-Host "  Archive:          $tgz"
