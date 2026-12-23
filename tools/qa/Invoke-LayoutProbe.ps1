<#
.SYNOPSIS
    SVA-21 PR 0, SVA-73 (informational). Runs the Debug --qa-layout-probe harness at text scale 100/150/200/225 % in en-US,
    pt-PT and pt-BR over every screen it knows (Narrow and Wide), and summarises what got trimmed, clipped (by its own height
    or by a fixed-size parent), cramped, overlapped or past the visible width or height.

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

Add-Type -Namespace LayoutProbe -Name Native -MemberDefinition @'
[System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
public static extern System.IntPtr SendMessageTimeout(System.IntPtr hWnd, uint msg, System.UIntPtr wParam, string lParam, uint flags, uint timeout, out System.UIntPtr result);
'@
function Send-SettingChange {
    $ignored = [UIntPtr]::Zero
    # HWND_BROADCAST, WM_SETTINGCHANGE, SMTO_ABORTIFHUNG: what Settings sends; a no-op when nothing listens.
    [void][LayoutProbe.Native]::SendMessageTimeout([IntPtr]0xffff, 0x1A, [UIntPtr]::Zero, 'Accessibility', 0x2, 2000, [ref]$ignored)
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
$tours = @('overview', 'first-run', 'editor-add', 'editor-import', 'editor-edit', 'history', 'workloads', 'compact')
function Confirm-QaLaunch([string]$launcherPath, [string]$exePath) {
    Set-StrictMode -Off
    & $launcherPath -Exe $exePath -Arguments '--qa-history' -ValidateOnly
}
$qaRoot = Join-Path ([IO.Path]::GetTempPath()) 'ServerMonitor-QA\isolated'
$runs = [System.Collections.Generic.List[object]]::new()
$watch = [Diagnostics.Stopwatch]::StartNew()
$launchFunction = ${function:Invoke-QaLaunch}.ToString()
try {
    # Compiles the launcher's native type once, before the parallel launches would race to do it.
    Confirm-QaLaunch $launcher $Exe | Out-Null

    foreach ($scale in $Scales) {
        Set-ItemProperty -Path $key -Name $name -Value $scale -Type DWord
        Send-SettingChange
        $launches = foreach ($language in $Languages) { foreach ($tour in $tours) { [pscustomobject]@{ Language = $language; Tour = $tour } } }
        # The scale changes only after every launch of this one has ended.
        $results = $launches | ForEach-Object -ThrottleLimit $ParallelLaunches -Parallel {
            $launch = $_
            $scale = $using:scale
            $launcher = $using:launcher
            $Exe = $using:Exe
            $watch = $using:watch
            ${function:Invoke-QaLaunch} = $using:launchFunction
            $run = [ordered]@{ Scale = $scale; Language = $launch.Language; Tour = $launch.Tour; SeenScale = $null; Seconds = 0; Captures = @(); Findings = @(); Error = $null; Retried = $null }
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
                    default         { throw "NOT MEASURED: unknown tour $($launch.Tour)" }
                }
                $arguments += "--qa-ui-language=$($launch.Language)"
                # A launch that dies without a report (a crash of the host, not a finding) gets one more try inside the
                # budget; the summary names it, so a retried launch is never mistaken for a clean one.
                $file = $null
                for ($attempt = 1; $attempt -le 2 -and -not $file; $attempt++) {
                    if ($attempt -gt 1) {
                        $left = [int][math]::Floor($using:BudgetSeconds - $watch.Elapsed.TotalSeconds)
                        if ($left -lt 5) { throw "NOT MEASURED: $($run.Retried), no time left to try again" }
                    }
                    $app = Invoke-QaLaunch $launcher $Exe $arguments
                    $timeout = [math]::Min($using:LaunchTimeoutSeconds, $left)
                    if (-not $app.Process.WaitForExit($timeout * 1000)) {
                        $current = Get-Process -Id $app.Pid -ErrorAction SilentlyContinue
                        if ($current -and $current.StartTime -eq $app.StartTime) { Stop-Process -Id $app.Pid -Force }
                        throw "NOT MEASURED: no exit within $timeout s"
                    }
                    $candidate = Join-Path $using:qaRoot "$($app.Pid)\layout-probe.json"
                    if (Test-Path -LiteralPath $candidate -PathType Leaf) { $file = $candidate }
                    elseif ($attempt -eq 1) { $run.Retried = "exit $($app.Process.ExitCode) and no report" }
                    else { throw "NOT MEASURED: exit $($app.Process.ExitCode) and no report, twice" }
                }
                $report = Get-Content -LiteralPath $file -Raw | ConvertFrom-Json
                $run.SeenScale = [double]$report.SystemTextScale
                $run.Findings = @($report.Findings)
                $run.Captures = @(foreach ($capture in $report.Captures) {
                    [pscustomobject]@{ Screen = $capture.Screen; Width = $capture.Width; State = $capture.WidthState; Texts = @($capture.Texts).Count }
                })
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
foreach ($run in $runs) {
    foreach ($capture in $run.Captures) {
        $id = "$($capture.Screen)|$($run.Scale)"
        if (-not $rows.Contains($id)) { $rows[$id] = @{ Screen = $capture.Screen; Scale = $run.Scale; Measured = 0; Texts = 0; States = [System.Collections.Generic.SortedSet[string]]::new(); Counts = @{}; Old = 0 } }
        $rows[$id].Measured++
        $rows[$id].Texts += $capture.Texts
        [void]$rows[$id].States.Add("$($capture.Width)=$(if ($capture.State) { $capture.State } else { '-' })")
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
$lines.Add("Wall clock: $([math]::Round($watch.Elapsed.TotalSeconds)) s for $($runs.Count) launches ($ParallelLaunches at a time, longest $(($runs | Measure-Object -Property Seconds -Maximum).Maximum) s); $($failed.Count) with an error.")
$wrongScale = @($runs | Where-Object { $null -ne $_.SeenScale -and [math]::Abs($_.SeenScale - $_.Scale / 100) -ge 0.005 })
$lines.Add("Launches that saw another text scale than the one set: $($wrongScale.Count).")
foreach ($run in $failed) { $lines.Add("- $($run.Scale) % $($run.Language) $($run.Tour): $($run.Error)") }
foreach ($run in @($runs | Where-Object { $_.Retried })) { $lines.Add("- $($run.Scale) % $($run.Language) $($run.Tour): tried again after $($run.Retried)") }
$lines.Add('')
$lines.Add('Counts above 100 % are only what the 100 % run of the same language, screen and width does not show; "also at 100 %" is the rest. Measured = languages x widths.')
$lines.Add('')
$lines.Add("| Screen | Scale | Measured | Texts | States | $($kinds -join ' | ') | also at 100 % |")
$lines.Add("|---|---|---|---|---|$('---|' * $kinds.Count)---|")
foreach ($row in $rows.Values | Sort-Object { $_.Screen }, { $_.Scale }) {
    $lines.Add("| $($row.Screen) | $($row.Scale) % | $($row.Measured) | $($row.Texts) | $($row.States -join ', ') | $(($kinds | ForEach-Object { [int]$row.Counts[$_] }) -join ' | ') | $($row.Old) |")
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
