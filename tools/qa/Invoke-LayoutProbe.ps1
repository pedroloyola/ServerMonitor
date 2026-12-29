<#
.SYNOPSIS
    SVA-21 PR 0, SVA-73 (informational). Runs the Debug --qa-layout-probe harness at text scale 100/150/200/225 % in en-US,
    pt-PT and pt-BR over every screen it knows (Standard at the app's minimum, Narrow and Wide), and summarises what got
    trimmed, clipped (by its own height or by a fixed-size parent), cramped, overlapped or past the visible width or height.

.DESCRIPTION
    The system text scale is HKCU\Software\Microsoft\Accessibility\TextScaleFactor, a setting of the whole Windows
    session. This script changes it, so it REFUSES to run anywhere but a disposable GitHub-hosted Actions runner:
    GITHUB_ACTIONS=true, CI=true, RUNNER_ENVIRONMENT=github-hosted, on Windows, and only with -OnDisposableRunner.
    A developer machine or a self-hosted runner fails every one of these on purpose; there is no override.
    The original value is restored in a finally block anyway (deleted again when it was absent).

    Every launch goes through tools/qa/Start-QaApp.ps1 (the isolated overview harness with the backup doubles, synthetic
    data only). Each report stays on the runner; the summary carries element paths and counts, never text content.

    The scale belongs to the session, so scales run one after the other; the launches of one scale run side by side. A launch
    that does not fit the time budget is listed as not measured, never dropped.

    What a screen already shows at 100 % (a designed ellipsis, say) is not a large-text problem: findings are compared with
    the 100 % run of the same language, screen and width, and only the new ones are listed.

    Each report records the UISettings.TextScaleFactor the app saw, and the summary says when it did not match.

    A hosted runner's display is smaller than the Wide window (1024x768), and Windows cuts a window down to its display. The
    display is set to a mode that holds the window for the run only (a dynamic change, nothing saved, reset in finally), and
    the app checks every screen's real size: one measured at another size is an error, never a result.

    A launch that crashes (any exit but 0 or 3, or no report) is listed as a crash with its exit code in hex, the app's own
    crash record (type, HRESULT, stack frames, the screen it was on; no text) and the Windows Error Reporting event. It gets
    one more try, but a crash is never shown as a clean pass, and the summary opens with INCOMPLETE whenever anything was
    not measured.

    SVA-83: a launch that does not exit in time still counts as not measured, and its line says the probe's last stage
    (layout-probe-stage.json: the probe's own screen and width names, the step and how long it had been there; never a
    text, a server name or a path) and whether its report was already written. A Narrow width the app skipped because the
    screen reaches the minimum's state there is listed per screen, and the expected captures leave it out.

    -GuardOnly runs the guard and prints ALLOWED without touching the registry or launching anything (used by the tests).
#>
param(
    [string]$Exe,
    [switch]$OnDisposableRunner,
    [switch]$GuardOnly,
    [int[]]$Scales = @(100, 150, 200, 225),
    [string[]]$Languages = @('en-US', 'pt-PT', 'pt-BR'),
    [int]$LaunchTimeoutSeconds = 60,
    [int]$ParallelLaunches = 6,
    [int]$BudgetSeconds = 165
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

function Get-LayoutProbeGuardRefusal {
    if (-not $OnDisposableRunner) { return 'needs -OnDisposableRunner: this script changes the session text scale' }
    if ($env:GITHUB_ACTIONS -cne 'true') { return 'GITHUB_ACTIONS is not true: not an Actions runner' }
    if ($env:CI -cne 'true') { return 'CI is not true' }
    if ($env:RUNNER_ENVIRONMENT -cne 'github-hosted') { return "RUNNER_ENVIRONMENT is '$($env:RUNNER_ENVIRONMENT)', not github-hosted: a self-hosted runner or a developer machine keeps its text scale" }
    if (-not $IsWindows) { return 'not Windows' }
    $null
}

$refusal = Get-LayoutProbeGuardRefusal
if ($refusal) { throw "Layout probe refused: $refusal" }
if ($GuardOnly) { 'ALLOWED'; return }
if (-not $Exe) { throw 'Layout probe: -Exe is required.' }
if (@($Scales | Where-Object { $_ -lt 100 -or $_ -gt 225 }).Count -gt 0) { throw 'Layout probe: each scale must be within 100..225 (the range Windows offers).' }
# SVA-73: the budget counts from here, before the type compilations and the display change, so it is the whole step's
# time (the CI step's limit is well above it) and not only the launches'.
$watch = [Diagnostics.Stopwatch]::StartNew()

Add-Type -Namespace LayoutProbe -Name Native -MemberDefinition @'
[System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
public static extern System.IntPtr SendMessageTimeout(System.IntPtr hWnd, uint msg, System.UIntPtr wParam, string lParam, uint flags, uint timeout, out System.UIntPtr result);
'@
function Send-SettingChange {
    $ignored = [UIntPtr]::Zero
    # HWND_BROADCAST, WM_SETTINGCHANGE, SMTO_ABORTIFHUNG: what Settings sends; a no-op when nothing listens.
    [void][LayoutProbe.Native]::SendMessageTimeout([IntPtr]0xffff, 0x1A, [UIntPtr]::Zero, 'Accessibility', 0x2, 2000, [ref]$ignored)
}

Add-Type -Namespace LayoutProbe -Name Display -MemberDefinition @'
[System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential, CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
public struct DEVMODE
{
    [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.ByValTStr, SizeConst = 32)] public string dmDeviceName;
    public short dmSpecVersion; public short dmDriverVersion; public short dmSize; public short dmDriverExtra; public int dmFields;
    public int dmPositionX; public int dmPositionY; public int dmDisplayOrientation; public int dmDisplayFixedOutput;
    public short dmColor; public short dmDuplex; public short dmYResolution; public short dmTTOption; public short dmCollate;
    [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.ByValTStr, SizeConst = 32)] public string dmFormName;
    public short dmLogPixels; public int dmBitsPerPel; public int dmPelsWidth; public int dmPelsHeight; public int dmDisplayFlags; public int dmDisplayFrequency;
    public int dmICMMethod; public int dmICMIntent; public int dmMediaType; public int dmDitherType; public int dmReserved1; public int dmReserved2;
    public int dmPanningWidth; public int dmPanningHeight;
}
[System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
public static extern bool EnumDisplaySettings(string deviceName, int modeNum, ref DEVMODE devMode);
[System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
public static extern int ChangeDisplaySettings(ref DEVMODE devMode, int flags);
[System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, EntryPoint = "ChangeDisplaySettingsW")]
public static extern int ResetDisplaySettings(System.IntPtr devMode, int flags);
public static DEVMODE NewMode() { var mode = new DEVMODE(); mode.dmSize = (short)System.Runtime.InteropServices.Marshal.SizeOf(typeof(DEVMODE)); return mode; }
'@
# The display must hold the Wide window (1280x900 DIPs of content at 96 DPI, plus its frame). Flags 0: a dynamic change of
# this session only, never written to the registry; ResetDisplaySettings(0, 0) goes back to the saved mode.
$neededWidth = 1360
$neededHeight = 1000
# PowerShell passes $null to a string parameter as "", which names no device: [NullString]::Value is the real null (the
# primary display).
function Set-ProbeDisplay {
    $current = [LayoutProbe.Display]::NewMode()
    if (-not [LayoutProbe.Display]::EnumDisplaySettings([NullString]::Value, -1, [ref]$current)) { return [pscustomobject]@{ Changed = $false; Note = 'display mode unknown' } }
    $was = "$($current.dmPelsWidth)x$($current.dmPelsHeight)"
    if ($current.dmPelsWidth -ge $neededWidth -and $current.dmPelsHeight -ge $neededHeight) { return [pscustomobject]@{ Changed = $false; Note = "$was, large enough" } }
    $best = $null
    for ($i = 0; $i -lt 500; $i++) {
        $mode = [LayoutProbe.Display]::NewMode()
        if (-not [LayoutProbe.Display]::EnumDisplaySettings([NullString]::Value, $i, [ref]$mode)) { break }
        if ($mode.dmPelsWidth -lt $neededWidth -or $mode.dmPelsHeight -lt $neededHeight) { continue }
        if (-not $best -or ($mode.dmPelsWidth * $mode.dmPelsHeight) -lt ($best.dmPelsWidth * $best.dmPelsHeight)) { $best = $mode }
    }
    if (-not $best) { return [pscustomobject]@{ Changed = $false; Note = "$was, and no mode of at least ${neededWidth}x${neededHeight}: the Wide captures will report the size they got" } }
    $target = [LayoutProbe.Display]::NewMode()
    $target.dmPelsWidth = $best.dmPelsWidth
    $target.dmPelsHeight = $best.dmPelsHeight
    $target.dmFields = 0x80000 -bor 0x100000 # DM_PELSWIDTH | DM_PELSHEIGHT
    $result = [LayoutProbe.Display]::ChangeDisplaySettings([ref]$target, 0)
    if ($result -ne 0) { return [pscustomobject]@{ Changed = $false; Note = "$was, change to $($best.dmPelsWidth)x$($best.dmPelsHeight) refused ($result)" } }
    [pscustomobject]@{ Changed = $true; Note = "$was changed to $($best.dmPelsWidth)x$($best.dmPelsHeight) for this run" }
}

$key = 'HKCU:\Software\Microsoft\Accessibility'
$name = 'TextScaleFactor'
if (-not (Test-Path $key)) { New-Item -Path $key -Force | Out-Null }
# A fresh runner has no TextScaleFactor value: read it through PSObject, since StrictMode throws on a missing property.
$existing = Get-ItemProperty -Path $key -ErrorAction SilentlyContinue
$original = if ($existing -and $existing.PSObject.Properties[$name]) { $existing.$name } else { $null }
$launcher = Join-Path $PSScriptRoot 'Start-QaApp.ps1'
# Start-QaApp.ps1 is written for the default (non-strict) mode: it reads missing hashtable keys as $null. StrictMode
# would leak into it from this scope and throw there, so each launch runs in a scope of its own with StrictMode off.
function Invoke-QaLaunch([string]$launcherPath, [string]$exePath, [string[]]$launchArguments) {
    Set-StrictMode -Off
    & $launcherPath -Exe $exePath -Arguments $launchArguments
}
# One launch per harness (and per editor start): the app walks that harness's screens by itself. Each launch line below
# spells its whole combination, so QaLaunchRefusalTests checks every one of them; only the language is added after it.
$tours = @('overview', 'first-run', 'editor-add', 'editor-import', 'editor-edit', 'history', 'workloads', 'compact', 'compact-long-names')
function Confirm-QaLaunch([string]$launcherPath, [string]$exePath) {
    Set-StrictMode -Off
    & $launcherPath -Exe $exePath -Arguments '--qa-history' -ValidateOnly
}
$qaRoot = Join-Path ([IO.Path]::GetTempPath()) 'ServerMonitor-QA\isolated'
$runs = [System.Collections.Generic.List[object]]::new()
$launchFunction = ${function:Invoke-QaLaunch}.ToString()
# What a crashed launch left: its exit code in hex, the app's crash record and the Windows Error Reporting event. No text.
function Get-CrashNote([int]$attempt, [int]$code, [bool]$hasReport, [string]$directory, [int]$processId, [datetime]$since) {
    $parts = [System.Collections.Generic.List[string]]::new()
    $parts.Add(('attempt {0}: exit 0x{1:X8}{2}' -f $attempt, $code, $(if ($hasReport) { '' } else { ', no report' })))
    $crashFile = Join-Path $directory 'layout-probe-crash.json'
    if (Test-Path -LiteralPath $crashFile -PathType Leaf) {
        try {
            $crash = Get-Content -LiteralPath $crashFile -Raw | ConvertFrom-Json
            $chain = @($crash.Exceptions | ForEach-Object { "$($_.Type) $($_.HResult)" }) -join ' <- '
            $parts.Add("app ($($crash.Source)) at '$($crash.Stage)': $chain")
            $top = @($crash.Exceptions) | Select-Object -First 1
            if ($top -and @($top.Frames).Count -gt 0) { $parts.Add('stack: ' + (@($top.Frames | Select-Object -First 8) -join ' | ')) }
        }
        catch { $parts.Add('the crash record could not be read') }
    }
    else { $parts.Add('no crash record from the app') }
    $pidHex = '0x{0:x}' -f $processId
    $event = $null
    for ($try = 0; $try -lt 3 -and -not $event; $try++) {
        if ($try -gt 0) { Start-Sleep -Milliseconds 700 }
        try {
            $event = Get-WinEvent -FilterHashtable @{ LogName = 'Application'; ProviderName = 'Application Error'; Id = 1000; StartTime = $since } -ErrorAction Stop |
                Where-Object { $_.Properties.Count -gt 8 -and ([string]$_.Properties[8].Value) -ieq $pidHex } | Select-Object -First 1
        }
        catch { $event = $null }
    }
    if ($event) { $parts.Add("WER: module $($event.Properties[3].Value), code 0x$($event.Properties[6].Value), offset 0x$($event.Properties[7].Value)") }
    else { $parts.Add('no Windows Error Reporting event') }
    $parts -join '; '
}
$crashFunction = ${function:Get-CrashNote}.ToString()
# SVA-83: where a launch that had to be killed was, from the probe's stage record. Only names made of letters, digits, '.',
# '-' and '_' are printed (the summary is public); anything else shows as '?'.
function Get-StageNote([string]$directory, [datetime]$killedAtUtc) {
    $written = if (Test-Path -LiteralPath (Join-Path $directory 'layout-probe.json') -PathType Leaf) { 'report written' } else { 'no report' }
    $file = Join-Path $directory 'layout-probe-stage.json'
    if (-not (Test-Path -LiteralPath $file -PathType Leaf)) { return "no stage record; $written" }
    try {
        $stage = Get-Content -LiteralPath $file -Raw | ConvertFrom-Json
        $values = @{}
        foreach ($name in @('Screen', 'Width', 'WidthDips', 'Step', 'StartedAtUtc')) { $values[$name] = if ($stage.PSObject.Properties[$name]) { $stage.$name } else { $null } }
        $names = foreach ($part in @($values.Screen, $values.Width, $values.Step)) {
            $text = [string]$part
            if ($text -cmatch '^[A-Za-z0-9._-]{0,64}$') { $text } else { '?' }
        }
        $label = @($names | Where-Object { $_ }) -join ' '
        $dips = 0
        [void][int]::TryParse([string]$values.WidthDips, [Globalization.NumberStyles]::Integer, [Globalization.CultureInfo]::InvariantCulture, [ref]$dips)
        # ConvertFrom-Json already turns an ISO 8601 time into a DateTime; a string is parsed the same way.
        $started = [datetime]::MinValue
        $known = if ($values.StartedAtUtc -is [datetime]) { $started = $values.StartedAtUtc; $true }
            else { [datetime]::TryParse([string]$values.StartedAtUtc, [Globalization.CultureInfo]::InvariantCulture, [Globalization.DateTimeStyles]::RoundtripKind, [ref]$started) }
        $since = if ($known -and $started.Kind -ne [DateTimeKind]::Unspecified) {
            ([math]::Round(($killedAtUtc.ToUniversalTime() - $started.ToUniversalTime()).TotalSeconds, 1)).ToString([Globalization.CultureInfo]::InvariantCulture) + ' s there'
        } else { 'for an unknown time' }
        $at = if ($dips -gt 0) { " at $dips DIPs" } else { '' }
        "last stage '$label'$at, $since; $written"
    }
    catch { "the stage record could not be read; $written" }
}
$stageFunction = ${function:Get-StageNote}.ToString()
$display = [pscustomobject]@{ Changed = $false; Note = 'not set' }
try {
    $display = Set-ProbeDisplay
    # Compiles the launcher's native type once, before the parallel launches would race to do it.
    Confirm-QaLaunch $launcher $Exe | Out-Null

    foreach ($scale in $Scales) {
        Set-ItemProperty -Path $key -Name $name -Value $scale -Type DWord
        Send-SettingChange
        # Tour by tour, so the longest tour starts first in every language instead of last in the third one.
        $launches = foreach ($tour in $tours) { foreach ($language in $Languages) { [pscustomobject]@{ Language = $language; Tour = $tour } } }
        # The scale changes only after every launch of this one has ended.
        $results = $launches | ForEach-Object -ThrottleLimit $ParallelLaunches -Parallel {
            $launch = $_
            $scale = $using:scale
            $launcher = $using:launcher
            $Exe = $using:Exe
            $watch = $using:watch
            ${function:Invoke-QaLaunch} = $using:launchFunction
            ${function:Get-CrashNote} = $using:crashFunction
            ${function:Get-StageNote} = $using:stageFunction
            $run = [ordered]@{ Scale = $scale; Language = $launch.Language; Tour = $launch.Tour; SeenScale = $null; Seconds = 0; Captures = @(); Findings = @(); Error = $null; Crashes = @(); MeasuredOn = 0; Skipped = @(); WidthsPerScreen = 0 }
            $began = $watch.Elapsed.TotalSeconds
            try {
                $left = [int][math]::Floor($using:BudgetSeconds - $began)
                if ($left -lt 5) { throw 'NOT MEASURED: the time budget ran out' }
                switch ($launch.Tour) {
                    'overview'      { $arguments = @('--qa-overview', '--qa-backup=ok', '--qa-overview-scenario=detail', '--qa-start=settings', '--qa-layout-probe', '--qa-reduced-motion') }
                    'first-run'     { $arguments = @('--qa-overview', '--qa-backup=ok', '--qa-overview-scenario=first-run', '--qa-layout-probe', '--qa-reduced-motion') }
                    'editor-add'    { $arguments = @('--qa-editor', '--qa-backup=ok', '--qa-start=editor-add', '--qa-layout-probe', '--qa-reduced-motion') }
                    'editor-import' { $arguments = @('--qa-editor', '--qa-backup=ok', '--qa-start=editor-import', '--qa-layout-probe', '--qa-reduced-motion') }
                    'editor-edit'   { $arguments = @('--qa-editor', '--qa-backup=ok', '--qa-editor-seed=direct', '--qa-start=editor-edit:1', '--qa-layout-probe', '--qa-reduced-motion') }
                    'history'       { $arguments = @('--qa-history', '--qa-layout-probe', '--qa-reduced-motion') }
                    'workloads'     { $arguments = @('--qa-workloads', '--qa-layout-probe', '--qa-reduced-motion') }
                    'compact'       { $arguments = @('--qa-compact', '--qa-layout-probe', '--qa-reduced-motion') }
                    # SVA-73: the long names and the 100 % row (CPU, RAM and DISCO at 100), reported as Compact.long-names.
                    'compact-long-names' { $arguments = @('--qa-compact', '--qa-compact-scenario=long-names', '--qa-layout-probe', '--qa-reduced-motion') }
                    default         { throw "NOT MEASURED: unknown tour $($launch.Tour)" }
                }
                $arguments += "--qa-ui-language=$($launch.Language)"
                # A crash (any exit but 0 with a report or 3 with a harness error, or no report at all) is recorded with what
                # it left and listed as a crash in the summary even when the second try measures: never a clean pass.
                $file = $null
                for ($attempt = 1; $attempt -le 2 -and -not $file; $attempt++) {
                    if ($attempt -gt 1) {
                        $left = [int][math]::Floor($using:BudgetSeconds - $watch.Elapsed.TotalSeconds)
                        if ($left -lt 5) { throw 'NOT MEASURED: crashed, no time left to try again' }
                    }
                    $app = Invoke-QaLaunch $launcher $Exe $arguments
                    $timeout = [math]::Min($using:LaunchTimeoutSeconds, $left)
                    if (-not $app.Process.WaitForExit($timeout * 1000)) {
                        $killedAt = [datetime]::UtcNow
                        $current = Get-Process -Id $app.Pid -ErrorAction SilentlyContinue
                        if ($current -and $current.StartTime -eq $app.StartTime) { Stop-Process -Id $app.Pid -Force }
                        # SVA-83: still not measured (so INCOMPLETE stays), but the line says where the probe was.
                        $stageNote = Get-StageNote (Join-Path $using:qaRoot "$($app.Pid)") $killedAt
                        throw "NOT MEASURED: no exit within $timeout s; $stageNote"
                    }
                    $code = $app.Process.ExitCode
                    $directory = Join-Path $using:qaRoot "$($app.Pid)"
                    $candidate = Join-Path $directory 'layout-probe.json'
                    $hasReport = Test-Path -LiteralPath $candidate -PathType Leaf
                    if (-not $hasReport -or ($code -ne 0 -and $code -ne 3)) {
                        $run.Crashes += Get-CrashNote $attempt $code $hasReport $directory $app.Pid $app.StartTime
                    }
                    if ($hasReport) { $file = $candidate; $run.MeasuredOn = $attempt }
                    elseif ($attempt -eq 2) { throw 'NOT MEASURED: crashed twice, no report' }
                }
                $report = Get-Content -LiteralPath $file -Raw | ConvertFrom-Json
                $run.SeenScale = [double]$report.SystemTextScale
                $run.Findings = @($report.Findings)
                $run.Captures = @(foreach ($capture in $report.Captures) {
                    # A whole number comes back from JSON as an integer and a NaN as the string "NaN".
                    $clientWidth = [double]::NaN
                    $clientHeight = [double]::NaN
                    $width = if ($capture.PSObject.Properties['ClientWidthDips'] -and [double]::TryParse([string]$capture.ClientWidthDips, [Globalization.NumberStyles]::Float, [Globalization.CultureInfo]::InvariantCulture, [ref]$clientWidth) -and [double]::IsFinite($clientWidth)) { [math]::Round($clientWidth) } else { '?' }
                    $height = if ($capture.PSObject.Properties['ClientHeightDips'] -and [double]::TryParse([string]$capture.ClientHeightDips, [Globalization.NumberStyles]::Float, [Globalization.CultureInfo]::InvariantCulture, [ref]$clientHeight) -and [double]::IsFinite($clientHeight)) { [math]::Round($clientHeight) } else { '?' }
                    $client = "${width}x${height}"
                    [pscustomobject]@{ Screen = $capture.Screen; Width = $capture.Width; Client = $client; State = $capture.WidthState; Texts = @($capture.Texts).Count }
                })
                # SVA-83: schema 5 lists the Narrow widths skipped for reaching the minimum's state.
                if ($report.PSObject.Properties['WidthsPerScreen']) { $run.WidthsPerScreen = [int]$report.WidthsPerScreen }
                if ($report.PSObject.Properties['Skipped'] -and $report.Skipped) {
                    $run.Skipped = @(foreach ($skip in $report.Skipped) { [pscustomobject]@{ Screen = $skip.Screen; Width = $skip.Width; State = $skip.WidthState; SameAs = $skip.SameAs } })
                }
                if ($report.Error) { $run.Error = (@($report.Error -split "`n" | Where-Object { $_ -notmatch '^\s+at ' }) -join '; ') }
            }
            catch { $run.Error = $_.Exception.Message }
            $run.Seconds = [math]::Round($watch.Elapsed.TotalSeconds - $began, 1)
            [pscustomobject]$run
        }
        foreach ($run in $results) { $runs.Add($run) }
    }
}
finally {
    if ($display.Changed) { [void][LayoutProbe.Display]::ResetDisplaySettings([IntPtr]::Zero, 0) }
    if ($null -eq $original) { Remove-ItemProperty -Path $key -Name $name -ErrorAction SilentlyContinue }
    else { Set-ItemProperty -Path $key -Name $name -Value $original -Type DWord }
    Send-SettingChange
}
$watch.Stop()

# A finding is the same one at another scale when language, screen, width, kind and path match (and the partner, for an overlap).
function Get-FindingKey($run, $finding) {
    $partner = if ($finding.Kind -ceq 'overlap') { $finding.Detail } else { '' }
    "$($run.Language)|$($finding.Screen)|$($finding.Width)|$($finding.Kind)|$($finding.Path)|$partner"
}
$baseline = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
$baselineScreens = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
foreach ($run in $runs | Where-Object { $_.Scale -eq 100 }) {
    foreach ($capture in $run.Captures) { [void]$baselineScreens.Add("$($run.Language)|$($capture.Screen)|$($capture.Width)") }
    foreach ($finding in $run.Findings) { [void]$baseline.Add((Get-FindingKey $run $finding)) }
}

$kinds = @('trimmed', 'clipped-vertically', 'clipped-by-parent', 'cramped-line', 'overlap', 'past-page', 'past-bottom')
$rows = [ordered]@{}
$groups = [ordered]@{}
function Get-Row([string]$screen, [int]$scale) {
    $id = "$screen|$scale"
    if (-not $rows.Contains($id)) { $rows[$id] = @{ Screen = $screen; Scale = $scale; Measured = 0; Expected = 0; Texts = 0; States = [System.Collections.Generic.SortedSet[string]]::new(); Skipped = [System.Collections.Generic.SortedDictionary[string, int]]::new(); Counts = @{}; Old = 0 } }
    $rows[$id]
}
foreach ($run in $runs) {
    foreach ($capture in $run.Captures) {
        $row = Get-Row $capture.Screen $run.Scale
        $row.Measured++
        $row.Texts += $capture.Texts
        [void]$row.States.Add("$($capture.Width) $($capture.Client)=$(if ($capture.State) { $capture.State } else { '-' })")
    }
    foreach ($skip in $run.Skipped) {
        $row = Get-Row $skip.Screen $run.Scale
        $label = "$($skip.Width)=$($skip.State) (same as $($skip.SameAs))"
        $row.Skipped[$label] = 1 + $(if ($row.Skipped.ContainsKey($label)) { $row.Skipped[$label] } else { 0 })
    }
    # SVA-83: what each screen of this launch should have measured: every width, less the ones it skipped.
    foreach ($screen in @(@($run.Captures | ForEach-Object { $_.Screen }) + @($run.Skipped | ForEach-Object { $_.Screen }) | Sort-Object -Unique)) {
        $measured = @($run.Captures | Where-Object { $_.Screen -ceq $screen }).Count
        $skips = @($run.Skipped | Where-Object { $_.Screen -ceq $screen }).Count
        (Get-Row $screen $run.Scale).Expected += $(if ($run.WidthsPerScreen -gt 0) { $run.WidthsPerScreen - $skips } else { $measured })
    }
    foreach ($finding in $run.Findings) {
        $row = $rows["$($finding.Screen)|$($run.Scale)"]
        if ($run.Scale -ne 100 -and $baseline.Contains((Get-FindingKey $run $finding))) { $row.Old++; continue }
        $row.Counts[$finding.Kind] = 1 + [int]$row.Counts[$finding.Kind]
        $partner = if ($finding.Kind -ceq 'overlap') { $finding.Detail } else { '' }
        $group = "$($finding.Screen)|$($finding.Kind)|$($finding.Path)|$partner"
        if (-not $groups.Contains($group)) { $groups[$group] = @{ Screen = $finding.Screen; Kind = $finding.Kind; Path = $finding.Path; Baseline = $true; Where = [System.Collections.Generic.List[string]]::new(); Detail = $finding.Detail } }
        if ($run.Scale -ne 100) { $groups[$group].Baseline = $false }
        $checked = if ($run.Scale -eq 100 -or $baselineScreens.Contains("$($run.Language)|$($finding.Screen)|$($finding.Width)")) { '' } else { ' (no 100 % run to compare)' }
        $groups[$group].Where.Add("$($run.Scale) $($run.Language) $($finding.Width)$checked")
        $groups[$group].Detail = $finding.Detail
    }
}

$lines = [System.Collections.Generic.List[string]]::new()
$lines.Add('## Layout probe (informational)')
$lines.Add('')
$failed = @($runs | Where-Object { $_.Error })
$crashed = @($runs | Where-Object { @($_.Crashes).Count -gt 0 })
$expected = $Scales.Count * $Languages.Count * $tours.Count
$missing = $expected - $runs.Count
if ($failed.Count -eq 0 -and $crashed.Count -eq 0 -and $missing -eq 0) {
    $lines.Add("Complete: all $expected launches measured every screen at the size asked for, with no crash.")
}
else {
    $headline = "INCOMPLETE: $($failed.Count) of $expected launches with an error or not measured, $($crashed.Count) crashed at least once, $missing never started. A crash is listed below even when its second try measured."
    $lines.Add("**$headline**")
    Write-Output "::warning title=Layout probe incomplete::$headline"
}
$lines.Add('')
$lines.Add("Display: $($display.Note). Sizes in the States column are the content sizes really measured (width x height), in DIPs.")
$lines.Add("Wall clock: $([math]::Round($watch.Elapsed.TotalSeconds)) s for $($runs.Count) launches ($ParallelLaunches at a time, longest $(($runs | Measure-Object -Property Seconds -Maximum).Maximum) s); $($failed.Count) with an error.")
$wrongScale = @($runs | Where-Object { $null -ne $_.SeenScale -and [math]::Abs($_.SeenScale - $_.Scale / 100) -ge 0.005 })
$lines.Add("Launches that saw another text scale than the one set: $($wrongScale.Count).")
foreach ($run in $failed) { $lines.Add("- $($run.Scale) % $($run.Language) $($run.Tour): $($run.Error)") }
foreach ($run in $crashed) {
    $outcome = if ($run.MeasuredOn -gt 0) { "measured on attempt $($run.MeasuredOn)" } else { 'not measured' }
    $lines.Add("- CRASH $($run.Scale) % $($run.Language) $($run.Tour) ($outcome): $(@($run.Crashes) -join ' / ')")
}
$lines.Add('')
$lines.Add('Counts above 100 % are only what the 100 % run of the same language, screen and width does not show; "also at 100 %" is the rest. Measured = captures taken of those expected (languages x widths, less the skipped ones). Skipped = a Narrow width not measured because the screen reaches there the same state as at the minimum, with how many launches skipped it.')
$lines.Add('')
$lines.Add("| Screen | Scale | Measured | Texts | States | Skipped | $($kinds -join ' | ') | also at 100 % |")
$lines.Add("|---|---|---|---|---|---|$('---|' * $kinds.Count)---|")
foreach ($row in $rows.Values | Sort-Object { $_.Screen }, { $_.Scale }) {
    $skippedText = if ($row.Skipped.Count -gt 0) { @($row.Skipped.GetEnumerator() | ForEach-Object { "$($_.Key) x$($_.Value)" }) -join ', ' } else { '-' }
    $lines.Add("| $($row.Screen) | $($row.Scale) % | $($row.Measured) of $($row.Expected) | $($row.Texts) | $($row.States -join ', ') | $skippedText | $(($kinds | ForEach-Object { [int]$row.Counts[$_] }) -join ' | ') | $($row.Old) |")
}

foreach ($part in @(@{ Title = 'Findings of large text'; Baseline = $false }, @{ Title = 'Already there at 100 % (not caused by large text)'; Baseline = $true })) {
    $selected = @($groups.Values | Where-Object { $_.Baseline -eq $part.Baseline } | Sort-Object { $_.Screen }, { $_.Kind }, { $_.Path })
    $lines.Add('')
    $lines.Add("<details><summary>$($part.Title): $($selected.Count) (element paths, no text)</summary>")
    $lines.Add('')
    foreach ($group in $selected | Select-Object -First 400) {
        $lines.Add("- $($group.Screen) **$($group.Kind)** ``$($group.Path)`` last: $($group.Detail) - $($group.Where -join '; ')")
    }
    if ($selected.Count -gt 400) { $lines.Add("- ... and $($selected.Count - 400) more") }
    $lines.Add('')
    $lines.Add('</details>')
}

$lines | Write-Output
if ($env:GITHUB_STEP_SUMMARY) { $lines | Out-File -FilePath $env:GITHUB_STEP_SUMMARY -Append -Encoding utf8 }
