#!/usr/bin/env pwsh
# The Gauge check (Sagaro app standard, section 12). Run from anywhere; exits non-zero on any failure.
#
#   ./scripts/gauge-check.ps1            drift, contrast, literal colours, unknown tokens, old names
#   ./scripts/gauge-check.ps1 -Online    also compares the vendored kit with GitHub at the pinned commit
#
# Updating Gauge: copy the new kit files into tools/gauge/kit/, write the commit to GAUGE_COMMIT, rewrite
# gauge.sha256 (sha256sum of the vendored files), run `python tools/gauge/generate_tokens.py`, then this script.
[CmdletBinding()]
param(
    [switch] $Online
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$root = Resolve-Path (Join-Path $PSScriptRoot '..')
$kit = Join-Path $root 'tools/gauge/kit'
$app = Join-Path $root 'src/Lumen.App'
$failures = [System.Collections.Generic.List[string]]::new()
$reports = [System.Collections.Generic.List[string]]::new()

# Steps that report without failing while an app is brought into line; empty once it is.
$reportOnly = @()

function Add-Failure([string] $step, [string] $message) {
    if ($reportOnly -contains $step) { $reports.Add("[$step] $message") } else { $failures.Add("[$step] $message") }
}

function Get-RelativePath([string] $path) {
    return [System.IO.Path]::GetRelativePath($root, $path).Replace('\', '/')
}

# 1. Drift: the vendored kit is byte for byte the pinned commit, and the generated files are current.
$commit = (Get-Content (Join-Path $kit 'GAUGE_COMMIT') -Raw).Trim()
foreach ($line in Get-Content (Join-Path $kit 'gauge.sha256')) {
    if ($line -notmatch '^([0-9a-f]{64}) \*?(.+)$') { continue }
    $expected = $Matches[1]
    $name = $Matches[2]
    $file = Join-Path $kit $name
    if (-not (Test-Path $file)) {
        Add-Failure 'drift' "tools/gauge/kit/$name is missing"
        continue
    }
    $actual = (Get-FileHash $file -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($actual -ne $expected) {
        Add-Failure 'drift' "tools/gauge/kit/$name differs from gauge-design-kit $($commit.Substring(0, 7))"
    }
    if ($Online) {
        $url = "https://raw.githubusercontent.com/KhaiStimpson/gauge-design-kit/$commit/$name"
        $bytes = (Invoke-WebRequest -Uri $url -UseBasicParsing).RawContentStream.ToArray()
        $remote = [System.Convert]::ToHexString([System.Security.Cryptography.SHA256]::HashData($bytes)).ToLowerInvariant()
        if ($remote -ne $expected) {
            Add-Failure 'drift' "tools/gauge/kit/$name does not match $url"
        }
    }
}

& python (Join-Path $root 'tools/gauge/generate_tokens.py') --check
if ($LASTEXITCODE -ne 0) { Add-Failure 'drift' 'generated Gauge files are out of date' }

# 2. Contrast.
& python (Join-Path $kit 'check-contrast.py')
if ($LASTEXITCODE -ne 0) { Add-Failure 'contrast' 'check-contrast.py failed' }

$generated = @(
    (Join-Path $app 'Theme/GaugeTokens.g.axaml'),
    (Join-Path $app 'Theme/GaugeFluent.g.axaml'),
    (Join-Path $app 'Motion/GaugeMotion.g.cs')
)
$markup = Get-ChildItem $app -Recurse -Filter *.axaml | Where-Object { $generated -notcontains $_.FullName -and $_.FullName -notmatch '[\\/](bin|obj)[\\/]' }
$code = foreach ($folder in 'Views', 'Theme', 'Diff', 'Markdown', 'Controls', 'ViewModels', 'Services') {
    $path = Join-Path $app $folder
    if (Test-Path $path) { Get-ChildItem $path -Recurse -Filter *.cs | Where-Object { $generated -notcontains $_.FullName } }
}

# 3. Literal colours: app styles and markup use Gauge resources only. The platform close-button red and its
#    white glyphs (the caption buttons) and Transparent are the only literals allowed.
$allowedHex = @('#C42B1C', '#FFFFFF')
foreach ($file in @($markup) + @($code)) {
    $relative = Get-RelativePath $file.FullName
    $isChrome = $relative -eq 'src/Lumen.App/Theme/WindowChrome.axaml'
    # Windows contrast themes: the colours are the user's system colours, read at run time, not literals.
    if ($relative -eq 'src/Lumen.App/Services/HighContrast.cs') { continue }
    $number = 0
    foreach ($text in Get-Content $file.FullName) {
        $number++
        if ($text -match '^\s*(//|<!--)') { continue }
        foreach ($match in [regex]::Matches($text, '(?<![\w/&])#[0-9A-Fa-f]{3,8}\b')) {
            if ($isChrome -and $allowedHex -contains $match.Value.ToUpperInvariant()) { continue }
            Add-Failure 'literal' "${relative}:$number $($match.Value)"
        }
        if ($file.Extension -eq '.cs') {
            foreach ($match in [regex]::Matches($text, '\b(Color\.(FromRgb|FromArgb|FromUInt32|Parse)|Colors\.\w+|Brushes\.\w+)')) {
                if ($match.Value -match '\.Transparent$') { continue }
                Add-Failure 'literal' "${relative}:$number $($match.Value)"
            }
        }
        else {
            foreach ($match in [regex]::Matches($text, '(?:Background|Foreground|BorderBrush|Fill|Stroke|Color)="([A-Za-z]+)"')) {
                if ($match.Groups[1].Value -eq 'Transparent') { continue }
                Add-Failure 'literal' "${relative}:$number $($match.Value)"
            }
        }
    }
}

# 4. Unknown tokens: every Gauge.* resource the app names is one the generated dictionary defines.
$defined = [System.Collections.Generic.HashSet[string]]::new()
foreach ($match in [regex]::Matches((Get-Content (Join-Path $app 'Theme/GaugeTokens.g.axaml') -Raw), 'x:Key="(Gauge\.[\w.]+)"')) {
    [void] $defined.Add($match.Groups[1].Value)
}
foreach ($file in @($markup) + @(Get-ChildItem $app -Recurse -Filter *.cs | Where-Object { $_.FullName -notmatch '[\\/](bin|obj)[\\/]' })) {
    $relative = Get-RelativePath $file.FullName
    $pattern = if ($file.Extension -eq '.cs') { '"(Gauge\.[A-Z][\w.]*)"' } else { '(?:Dynamic|Static)Resource (Gauge\.[\w.]+)' }
    foreach ($match in [regex]::Matches((Get-Content $file.FullName -Raw), $pattern)) {
        if (-not $defined.Contains($match.Groups[1].Value)) {
            Add-Failure 'token' "$relative $($match.Groups[1].Value) is not a Gauge token"
        }
    }
}

# 5. Web surfaces: Sagaro Review has none.
Write-Output 'Web surfaces: none (no axe run).'

# 6. Old names in what a user can read.
$oldNames = 'Lumen|Kelpie|Swamee|SqlLense|Dump Debugger|SQL Plan Visualizer'
$allowedOld = @(
    'github.com/KhaiStimpson/lumen',
    'LUMEN_REDUCED_MOTION',
    'avares://Lumen',
    '%LOCALAPPDATA%\Lumen',
    '%LOCALAPPDATA%\\Lumen'
)
function Test-OldName([string] $text) {
    $clean = $text
    foreach ($allowed in $allowedOld) { $clean = $clean.Replace($allowed, '') }
    $clean = [regex]::Replace($clean, '\bLumen(\.[A-Z]\w*)+', '')
    return $clean -match $oldNames
}
foreach ($file in $markup) {
    $relative = Get-RelativePath $file.FullName
    $number = 0
    foreach ($text in Get-Content $file.FullName) {
        $number++
        foreach ($match in [regex]::Matches($text, '\b(Text|Content|ToolTip\.Tip|PlaceholderText|Title|Watermark|AutomationProperties\.Name|Header)="([^"]*)"')) {
            if (Test-OldName $match.Groups[2].Value) { Add-Failure 'name' "${relative}:$number $($match.Value)" }
        }
    }
}
$stringFolders = @('src/Lumen.App/Views', 'src/Lumen.App/ViewModels', 'src/Lumen.Code/Slicing/Report')
foreach ($folder in $stringFolders) {
    foreach ($file in Get-ChildItem (Join-Path $root $folder) -Recurse -Filter *.cs) {
        $relative = Get-RelativePath $file.FullName
        $number = 0
        foreach ($text in Get-Content $file.FullName) {
            $number++
            if ($text -match '^\s*(//|///|using |namespace )') { continue }
            foreach ($match in [regex]::Matches($text, '"(?:[^"\\]|\\.)*"')) {
                if (Test-OldName $match.Value) { Add-Failure 'name' "${relative}:$number $($match.Value)" }
            }
        }
    }
}
$number = 0
$fenced = $false
foreach ($text in Get-Content (Join-Path $root 'README.md')) {
    $number++
    if ($text -match '^\s*```') { $fenced = -not $fenced; continue }
    if ($fenced) { continue }
    if ($text -match '%LOCALAPPDATA%\\Lumen' -and $text -match 'delete') { continue }
    if ($text -match 'LUMEN_REDUCED_MOTION') { continue }
    # Code names (the solution, projects and paths) keep Lumen; they are what a developer types, not product names.
    $prose = [regex]::Replace($text, '`[^`]*`', '')
    $prose = [regex]::Replace($prose, '\]\([^)]*\)', ']')
    if (Test-OldName $prose) { Add-Failure 'name' "README.md:$number $($text.Trim())" }
}

if ($reports.Count -gt 0) {
    Write-Output ''
    Write-Output "Reported, not yet failing ($($reports.Count)):"
    $reports | ForEach-Object { Write-Output "  $_" }
}

if ($failures.Count -gt 0) {
    Write-Output ''
    Write-Output "Gauge check failed ($($failures.Count)):"
    $failures | ForEach-Object { Write-Output "  $_" }
    exit 1
}

Write-Output "Gauge check passed (gauge-design-kit $($commit.Substring(0, 7)))."
