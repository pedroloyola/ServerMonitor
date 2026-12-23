<#
.SYNOPSIS
    SVA-21 PR 0 (spike, informational). Runs the Debug --qa-layout-probe harness at text scale 100/150/200/225 % in en-US,
    pt-PT and pt-BR, and summarises what got trimmed, clipped (by its own height or by a fixed-size parent), cramped, overlapped or past the page's visible width in Settings (Narrow and Wide).

.DESCRIPTION
    The system text scale is HKCU\Software\Microsoft\Accessibility\TextScaleFactor, a setting of the whole Windows
    session. This script changes it, so it REFUSES to run anywhere but a disposable GitHub-hosted Actions runner:
    GITHUB_ACTIONS=true, CI=true, RUNNER_ENVIRONMENT=github-hosted, on Windows, and only with -OnDisposableRunner.
    A developer machine or a self-hosted runner fails every one of these on purpose; there is no override.
    The original value is restored in a finally block anyway (deleted again when it was absent).

    Every launch goes through tools/qa/Start-QaApp.ps1 (the isolated overview harness with the backup doubles, synthetic
    data only). Each report stays on the runner; the summary carries element paths and counts, never text content.

    The spike's question is whether the host honours the registry value at all: each report records the
    UISettings.TextScaleFactor the app saw, and the summary says per scale whether it matched.

    -GuardOnly runs the guard and prints ALLOWED without touching the registry or launching anything (used by the tests).
#>
param(
    [string]$Exe,
    [switch]$OnDisposableRunner,
    [switch]$GuardOnly,
    [int[]]$Scales = @(100, 150, 200, 225),
    [string[]]$Languages = @('en-US', 'pt-PT', 'pt-BR'),
    [int]$LaunchTimeoutSeconds = 30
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
$qaRoot = Join-Path ([IO.Path]::GetTempPath()) 'ServerMonitor-QA\isolated'
$runs = [System.Collections.Generic.List[object]]::new()
$watch = [Diagnostics.Stopwatch]::StartNew()
try {
    foreach ($scale in $Scales) {
        Set-ItemProperty -Path $key -Name $name -Value $scale -Type DWord
        Send-SettingChange
        foreach ($language in $Languages) {
            $arguments = @('--qa-overview', '--qa-backup=ok', '--qa-start=settings', '--qa-layout-probe')
            $arguments += "--qa-ui-language=$language"
            $run = [ordered]@{ Scale = $scale; Language = $language; ExitCode = $null; SeenScale = $null; Report = $null; Error = $null }
            try {
                $app = Invoke-QaLaunch $launcher $Exe $arguments
                if (-not $app.Process.WaitForExit($LaunchTimeoutSeconds * 1000)) {
                    $current = Get-Process -Id $app.Pid -ErrorAction SilentlyContinue
                    if ($current -and $current.StartTime -eq $app.StartTime) { Stop-Process -Id $app.Pid -Force }
                    throw "no exit within $LaunchTimeoutSeconds s"
                }
                $run.ExitCode = $app.Process.ExitCode
                $file = Join-Path $qaRoot "$($app.Pid)\layout-probe.json"
                if (-not (Test-Path -LiteralPath $file -PathType Leaf)) { throw "exit $($run.ExitCode) and no report at $file" }
                $run.Report = Get-Content -LiteralPath $file -Raw | ConvertFrom-Json
                $run.SeenScale = [double]$run.Report.SystemTextScale
                if ($run.Report.Error) { $run.Error = ($run.Report.Error -split "`n")[0] }
            }
            catch { $run.Error = $_.Exception.Message }
            $runs.Add([pscustomobject]$run)
        }
    }
}
finally {
    if ($null -eq $original) { Remove-ItemProperty -Path $key -Name $name -ErrorAction SilentlyContinue }
    else { Set-ItemProperty -Path $key -Name $name -Value $original -Type DWord }
    Send-SettingChange
}
$watch.Stop()

$lines = [System.Collections.Generic.List[string]]::new()
$lines.Add('## SVA-21 layout probe (informational)')
$lines.Add('')
$lines.Add("Wall clock: $([math]::Round($watch.Elapsed.TotalSeconds)) s for $($runs.Count) launches.")
$lines.Add('')
$lines.Add('Rounding = texts that wrap only when measured at their exact layout-rounded width: not findings, counted to show the width allowance at work.')
$lines.Add('')
$lines.Add('| Scale | Language | Host honoured it | States (narrow / wide) | trimmed | clipped | by parent | cramped | overlap | past page | rounding | Error |')
$lines.Add('|---|---|---|---|---|---|---|---|---|---|---|---|')
foreach ($run in $runs) {
    $honoured = if ($null -eq $run.SeenScale) { '?' } elseif ([math]::Abs($run.SeenScale - $run.Scale / 100) -lt 0.005) { "yes ($($run.SeenScale))" } else { "NO (saw $($run.SeenScale))" }
    $states = '-'
    $counts = @{ 'trimmed' = 0; 'clipped-vertically' = 0; 'clipped-by-parent' = 0; 'cramped-line' = 0; 'overlap' = 0; 'past-page' = 0 }
    $rounding = 0
    if ($run.Report) {
        $states = (@($run.Report.Captures | ForEach-Object { if ($_.WidthState) { $_.WidthState } else { '?' } }) -join ' / ')
        foreach ($finding in @($run.Report.Findings)) { if ($counts.ContainsKey($finding.Kind)) { $counts[$finding.Kind]++ } }
        # Same rule as QaLayoutProbeAnalysis.WrapsOnlyAtTightWidth (tolerance 1 DIP).
        foreach ($capture in @($run.Report.Captures)) {
            foreach ($text in @($capture.Texts)) {
                if ($text.RequiredHeightAtTightWidth -gt $text.Height + 1 -and $text.RequiredHeight -le $text.Height + 1) { $rounding++ }
            }
        }
    }
    $lines.Add("| $($run.Scale) % | $($run.Language) | $honoured | $states | $($counts['trimmed']) | $($counts['clipped-vertically']) | $($counts['clipped-by-parent']) | $($counts['cramped-line']) | $($counts['overlap']) | $($counts['past-page']) | $rounding | $($run.Error) |")
}

$lines.Add('')
$lines.Add('<details><summary>Findings (element paths, no text)</summary>')
$lines.Add('')
$listed = 0
$total = @($runs | Where-Object { $_.Report } | ForEach-Object { @($_.Report.Findings) }).Count
foreach ($run in $runs | Where-Object { $_.Report }) {
    foreach ($finding in @($run.Report.Findings)) {
        if ($listed -ge 300) { break }
        $lines.Add("- $($run.Scale) % $($run.Language) $($finding.Width) **$($finding.Kind)** ``$($finding.Path)`` $($finding.Detail)")
        $listed++
    }
}
if ($total -gt $listed) { $lines.Add("- ... and $($total - $listed) more") }
$lines.Add('')
$lines.Add('</details>')

$lines | Write-Output
if ($env:GITHUB_STEP_SUMMARY) { $lines | Out-File -FilePath $env:GITHUB_STEP_SUMMARY -Append -Encoding utf8 }
