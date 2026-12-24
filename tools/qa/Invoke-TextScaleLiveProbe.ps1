<#
.SYNOPSIS
    SVA-21 follow-up (diagnostic). Changes the Windows text size WHILE the Debug QA overview harness runs, in the cases
    seen to crash 1.1.26 in the VM QA, and reports per case whether the app survived, its exit code, whether the window
    took the new size (a text's height through UI Automation) and, on a crash, the managed exception and stack.

.DESCRIPTION
    Same guard as Invoke-LayoutProbe.ps1: it changes HKCU\Software\Microsoft\Accessibility\TextScaleFactor, a setting of
    the whole session, so it runs only on a disposable GitHub-hosted runner with -OnDisposableRunner. The original value
    is restored in a finally block. Every launch goes through Start-QaApp.ps1 (synthetic data only).

    The scale at launch is the registry value, which the app reads when it starts. Each live change goes through
    Windows' own Settings page (ms-settings:easeofaccess-display): its slider's RangeValue pattern, then the Apply button,
    both found by control type, never by a displayed name. A change counts only once UISettings.TextScaleFactor reports
    it. "took it" compares the UI Automation height of one text of the page before and after: a host that never tells
    the running app shows the same height, and the case is then inconclusive, not a pass. Each case prints as it ends.

    With -ProcDump, ProcDump watches each launch for first-chance .NET exceptions and the 0xC000027B fail-fast, and its
    log names every exception seen; with -DotnetDump, the first dump's exception and stack are printed. Dumps stay on
    the runner (they hold only the harness's synthetic data).
#>
param(
    [Parameter(Mandatory)] [string]$Exe,
    [Parameter(Mandatory)] [string]$Label,
    [switch]$OnDisposableRunner,
    [string]$ProcDump,
    [string]$DotnetDump,
    [string]$DumpRoot = (Join-Path ([IO.Path]::GetTempPath()) 'ServerMonitor-QA\text-scale-dumps'),
    [int]$WindowTimeoutSeconds = 60,
    [int]$SettleSeconds = 5
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

if (-not $OnDisposableRunner) { throw 'Text scale probe refused: needs -OnDisposableRunner (it changes the session text scale).' }
if ($env:GITHUB_ACTIONS -cne 'true' -or $env:CI -cne 'true' -or $env:RUNNER_ENVIRONMENT -cne 'github-hosted' -or -not $IsWindows) {
    throw 'Text scale probe refused: only on a disposable GitHub-hosted Windows runner.'
}

Add-Type -Namespace TextScaleProbe -Name Native -MemberDefinition @'
[System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
public static extern System.IntPtr SendMessageTimeout(System.IntPtr hWnd, uint msg, System.UIntPtr wParam, string lParam, uint flags, uint timeout, out System.UIntPtr result);
'@
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes

$key = 'HKCU:\Software\Microsoft\Accessibility'
$name = 'TextScaleFactor'

# The text scale Windows reports to apps. PowerShell 7 has no WinRT projection, so Windows PowerShell reads it.
function Get-SystemTextScale {
    $read = '$null = [Windows.UI.ViewManagement.UISettings, Windows.UI.ViewManagement, ContentType = WindowsRuntime]; [int][math]::Round(([Windows.UI.ViewManagement.UISettings]::new()).TextScaleFactor * 100)'
    $value = & "$env:SystemRoot\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -NonInteractive -Command $read 2>$null
    if ($LASTEXITCODE -ne 0 -or -not $value) { $global:LASTEXITCODE = 0; return $null }
    [int]($value | Select-Object -Last 1)
}

function Find-SettingsElement([int]$settingsPid, [Windows.Automation.ControlType]$type, [switch]$All) {
    $condition = [Windows.Automation.AndCondition]::new(
        [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ProcessIdProperty, $settingsPid),
        [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ControlTypeProperty, $type))
    $root = [Windows.Automation.AutomationElement]::RootElement
    if ($All) { @($root.FindAll([Windows.Automation.TreeScope]::Descendants, $condition)) }
    else { $root.FindFirst([Windows.Automation.TreeScope]::Descendants, $condition) }
}

# Before launch: the registry value, which the app reads when it starts. While it runs: Windows' own Settings page
# (Accessibility > Text size), driven through UI Automation by control type, never by a displayed name: the slider's
# RangeValue pattern, then the Apply button, found as the button the slider change enables. Returns what it did.
function Set-TextScale([int]$percent, [switch]$Live) {
    if (-not $Live) {
        Set-ItemProperty -Path $key -Name $name -Value $percent -Type DWord
        $ignored = [UIntPtr]::Zero
        [void][TextScaleProbe.Native]::SendMessageTimeout([IntPtr]0xffff, 0x1A, [UIntPtr]::Zero, 'Accessibility', 0x2, 2000, [ref]$ignored)
        return
    }

    Start-Process 'ms-settings:easeofaccess-display'
    $slider = $null
    $deadline = [DateTime]::UtcNow.AddSeconds(30)
    while ([DateTime]::UtcNow -lt $deadline -and -not $slider) {
        $settings = Get-Process -Name SystemSettings -ErrorAction SilentlyContinue | Select-Object -First 1
        if ($settings) { $slider = Find-SettingsElement $settings.Id ([Windows.Automation.ControlType]::Slider) }
        if (-not $slider) { Start-Sleep -Milliseconds 500 }
    }
    if (-not $slider) { throw 'no text size slider on the Settings page (ms-settings:easeofaccess-display) on this host' }

    $range = $slider.GetCurrentPattern([Windows.Automation.RangeValuePattern]::Pattern)
    $from = $range.Current.Value
    if ($percent -lt $range.Current.Minimum -or $percent -gt $range.Current.Maximum) {
        throw "the slider ($($slider.Current.AutomationId)) goes from $($range.Current.Minimum) to $($range.Current.Maximum), not $percent"
    }
    if ([math]::Round($from) -eq $percent) { throw "the slider already shows $percent, so Apply would stay disabled" }

    $runtimeId = { param($element) ($element.GetRuntimeId() -join '.') }
    $enabledBefore = @(Find-SettingsElement $settings.Id ([Windows.Automation.ControlType]::Button) -All |
        Where-Object { $_.Current.IsEnabled } | ForEach-Object { & $runtimeId $_ })
    $range.SetValue($percent)

    $apply = $null
    $deadline = [DateTime]::UtcNow.AddSeconds(10)
    while ([DateTime]::UtcNow -lt $deadline -and -not $apply) {
        $enabledNow = @(Find-SettingsElement $settings.Id ([Windows.Automation.ControlType]::Button) -All |
            Where-Object { $_.Current.IsEnabled -and $enabledBefore -notcontains (& $runtimeId $_) })
        $apply = $enabledNow | Where-Object { $_.Current.AutomationId -match 'TextScal' } | Select-Object -First 1
        if (-not $apply) { $apply = $enabledNow | Select-Object -First 1 }
        if (-not $apply) { Start-Sleep -Milliseconds 250 }
    }
    if (-not $apply) { throw "no button became enabled after the slider ($($slider.Current.AutomationId)) moved from $from to $percent" }
    $applyId = $apply.Current.AutomationId
    $apply.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()

    $reported = $null
    $deadline = [DateTime]::UtcNow.AddSeconds(20)
    while ([DateTime]::UtcNow -lt $deadline) {
        $reported = Get-SystemTextScale
        if ($reported -eq $percent) { break }
        Start-Sleep -Milliseconds 500
    }
    if ($reported -ne $percent) { throw "after Apply ($applyId) UISettings.TextScaleFactor reports $reported, not $percent" }
    "slider $($slider.Current.AutomationId) $from->$percent, Apply $applyId, UISettings $reported"
}

function Close-Settings {
    Get-Process -Name SystemSettings -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
}

function Invoke-QaLaunch([string]$launcherPath, [string]$exePath, [string[]]$launchArguments) {
    Set-StrictMode -Off
    & $launcherPath -Exe $exePath -Arguments $launchArguments
}

function Find-ByName($root, [string]$text) {
    $condition = [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::NameProperty, $text)
    $root.FindFirst([Windows.Automation.TreeScope]::Descendants, $condition)
}

# The first named text of the window, then that same text again: its height grows with a text size the app took.
function Get-TextHeight($window, [ref]$textName) {
    if (-not $window) { return $null }
    try {
        if (-not $textName.Value) {
            $condition = [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ControlTypeProperty, [Windows.Automation.ControlType]::Text)
            foreach ($candidate in $window.FindAll([Windows.Automation.TreeScope]::Descendants, $condition)) {
                if ($candidate.Current.Name -and $candidate.Current.BoundingRectangle.Height -gt 0) { $textName.Value = $candidate.Current.Name; break }
            }
            if (-not $textName.Value) { return $null }
        }
        $element = Find-ByName $window $textName.Value
        if ($element) { return [math]::Round($element.Current.BoundingRectangle.Height, 1) }
    }
    catch { }
    $null
}

# Each case: the scale at launch, where it starts, whether it goes back to Overview first, then the live changes.
$cases = @(
    [ordered]@{ Name = 'settings-100-to-225'; Start = 'settings'; Back = $false; Initial = 100; Changes = @(225) }
    [ordered]@{ Name = 'settings-225-to-200'; Start = 'settings'; Back = $false; Initial = 225; Changes = @(200) }
    [ordered]@{ Name = 'settings-then-overview-225-to-150'; Start = 'settings'; Back = $true; Initial = 225; Changes = @(150) }
    [ordered]@{ Name = 'overview-only-200-to-225'; Start = 'overview'; Back = $false; Initial = 200; Changes = @(225) }
    [ordered]@{ Name = 'settings-several-in-a-row'; Start = 'settings'; Back = $false; Initial = 100; Changes = @(150, 200, 225, 125, 100) }
)

$existing = Get-ItemProperty -Path $key -ErrorAction SilentlyContinue
$original = if ($existing -and $existing.PSObject.Properties[$name]) { $existing.$name } else { $null }
$launcher = Join-Path $PSScriptRoot 'Start-QaApp.ps1'
$results = [System.Collections.Generic.List[object]]::new()
New-Item -ItemType Directory -Force -Path $DumpRoot | Out-Null

try {
    foreach ($case in $cases) {
        $result = [ordered]@{ Label = $Label; Case = $case.Name; Survived = $null; ExitCode = $null; TookIt = $null; Heights = @(); Applied = @(); Exceptions = @(); Note = $null }
        $watcher = $null
        $app = $null
        $process = $null
        $heights = [System.Collections.Generic.List[object]]::new()
        $caseDumps = Join-Path $DumpRoot "$Label-$($case.Name)"
        New-Item -ItemType Directory -Force -Path $caseDumps | Out-Null
        try {
            Set-TextScale $case.Initial
            $result.Applied += @("launch: registry $($case.Initial), UISettings $(Get-SystemTextScale)")
            $arguments = @('--qa-overview', '--qa-backup=ok', '--qa-ui-language=en-US')
            if ($case.Start -ceq 'settings') { $arguments += '--qa-start=settings' }
            $app = Invoke-QaLaunch $launcher $Exe $arguments
            $process = $app.Process
            $deadline = [DateTime]::UtcNow.AddSeconds($WindowTimeoutSeconds)
            while ([DateTime]::UtcNow -lt $deadline -and -not $process.HasExited) {
                $process.Refresh()
                if ($process.MainWindowHandle -ne [IntPtr]::Zero) { break }
                Start-Sleep -Milliseconds 250
            }
            if ($process.HasExited) { throw "exited before its window, code $($process.ExitCode)" }
            if ($process.MainWindowHandle -eq [IntPtr]::Zero) { throw "no window within $WindowTimeoutSeconds s" }
            Start-Sleep -Seconds 3
            if ($ProcDump) {
                # -e 1: first-chance exceptions too; -f: only .NET ObjectDisposed/COM ones and the stowed fail-fast get a dump.
                $log = Join-Path $caseDumps 'procdump.log'
                # A thread job runs ProcDump (it attaches to the PID; it never starts the app). It ends with the process.
                $procDumpArguments = @('-accepteula', '-ma', '-e', '1', '-n', '3', '-f', 'ObjectDisposed', '-f', 'COMException', '-f', 'C000027B', "$($app.Pid)", $caseDumps)
                $watcher = Start-ThreadJob -ScriptBlock { param($tool, $toolArguments, $toolLog) & $tool @toolArguments *> $toolLog } -ArgumentList $ProcDump, $procDumpArguments, $log
                Start-Sleep -Seconds 3
            }

            $window = [Windows.Automation.AutomationElement]::FromHandle($process.MainWindowHandle)
            $textName = $null
            if ($case.Back) {
                $overview = Find-ByName $window 'Overview'
                if (-not $overview) { throw 'no Overview item in the sidebar' }
                $pattern = $null
                if ($overview.TryGetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern, [ref]$pattern)) { $pattern.Select() }
                elseif ($overview.TryGetCurrentPattern([Windows.Automation.InvokePattern]::Pattern, [ref]$pattern)) { $pattern.Invoke() }
                else { throw 'the Overview item can be neither selected nor invoked' }
                Start-Sleep -Seconds 3
            }

            $heights.Add((Get-TextHeight $window ([ref]$textName)))
            foreach ($change in $case.Changes) {
                $result.Applied += @(Set-TextScale $change -Live)
                $settle = [DateTime]::UtcNow.AddSeconds($SettleSeconds)
                while ([DateTime]::UtcNow -lt $settle -and -not $process.HasExited) { Start-Sleep -Milliseconds 250 }
                if ($process.HasExited) { break }
                $heights.Add((Get-TextHeight $window ([ref]$textName)))
            }
        }
        catch { $result.Note = $_.Exception.Message }
        finally {
            # Recorded here so a step that fails (or a crash in the middle of one) still leaves its row.
            $result.Heights = @($heights)
            if ($process) {
                $result.Survived = -not $process.HasExited
                if ($process.HasExited) { $result.ExitCode = '0x{0:X8}' -f $process.ExitCode }
            }
            $known = @($heights | Where-Object { $null -ne $_ })
            $result.TookIt = if ($known.Count -lt 2) { '?' } elseif (@($known | Select-Object -Unique).Count -gt 1) { 'yes' } else { 'no' }
            Close-Settings
            if ($app) {
                $current = Get-Process -Id $app.Pid -ErrorAction SilentlyContinue
                if ($current -and $current.StartTime -eq $app.StartTime) { Stop-Process -Id $app.Pid -Force }
            }
            if ($watcher) {
                if (-not (Wait-Job -Job $watcher -Timeout 15)) { Stop-Job -Job $watcher }
                Remove-Job -Job $watcher -Force
            }
        }

        $logFile = Join-Path $caseDumps 'procdump.log'
        if (Test-Path -LiteralPath $logFile) {
            $result.Exceptions = @(Get-Content -LiteralPath $logFile | Where-Object { $_ -match 'Exception:|CLR|C000027B|Dump \d' } | Select-Object -First 40)
        }
        $results.Add([pscustomobject]$result)
        # Printed as each case ends, so a step that runs out of time keeps the cases already done.
        Write-Host "CASE $Label | $($result.Case) | survived $($result.Survived) | exit $($result.ExitCode) | took the new size $($result.TookIt) | heights $(@($result.Heights) -join ' -> ') | note $($result.Note)"
        foreach ($step in $result.Applied) { Write-Host "  applied: $step" }

        $dump = Get-ChildItem -LiteralPath $caseDumps -Filter *.dmp -ErrorAction SilentlyContinue | Sort-Object LastWriteTime | Select-Object -First 1
        if ($dump -and $DotnetDump) {
            Write-Host "::group::$Label $($case.Name): managed exception and stack ($($dump.Name))"
            & $DotnetDump analyze $dump.FullName -c 'pe -nested' -c 'clrstack' -c 'exit' 2>&1 | Select-Object -First 200 | ForEach-Object { Write-Host $_ }
            Write-Host '::endgroup::'
        }
    }
}
finally {
    if ($null -eq $original) { Remove-ItemProperty -Path $key -Name $name -ErrorAction SilentlyContinue }
    else { Set-ItemProperty -Path $key -Name $name -Value $original -Type DWord }
    $ignored = [UIntPtr]::Zero
    [void][TextScaleProbe.Native]::SendMessageTimeout([IntPtr]0xffff, 0x1A, [UIntPtr]::Zero, 'Accessibility', 0x2, 2000, [ref]$ignored)
}

$lines = [System.Collections.Generic.List[string]]::new()
$lines.Add("## Text scale live probe: $Label")
$lines.Add('')
$lines.Add('| Case | Survived | Exit code | Took the new size | Text heights | Applied | Note |')
$lines.Add('|---|---|---|---|---|---|---|')
foreach ($r in $results) { $lines.Add("| $($r.Case) | $($r.Survived) | $($r.ExitCode) | $($r.TookIt) | $(@($r.Heights) -join ' -> ') | $(@($r.Applied) -join '; ') | $($r.Note) |") }
foreach ($r in $results | Where-Object { @($_.Exceptions).Count -gt 0 }) {
    $lines.Add('')
    $lines.Add("<details><summary>$($r.Case): ProcDump log</summary>")
    $lines.Add('')
    $lines.Add('```')
    foreach ($line in $r.Exceptions) { $lines.Add($line) }
    $lines.Add('```')
    $lines.Add('</details>')
}
$lines | ForEach-Object { Write-Host $_ }
if ($env:GITHUB_STEP_SUMMARY) { $lines | Out-File -FilePath $env:GITHUB_STEP_SUMMARY -Append }
