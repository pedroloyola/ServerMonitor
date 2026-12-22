<#
.SYNOPSIS
    Counterproof for Assert-PackageNotices.ps1: builds synthetic MSIX packages and proves the check
    rejects every way the licence or the third-party notices can go missing or wrong.

.DESCRIPTION
    Each case changes exactly one thing in an otherwise valid synthetic package built over a
    throwaway repository root; the baseline case asserts the unchanged package is accepted. Every
    rejection must come with the check's own message, so a case cannot pass by failing for an
    unrelated reason.

    Nothing here touches a real package, a real install, the network or Partner Center.
#>
[CmdletBinding()]
param([string] $CheckScript = (Join-Path $PSScriptRoot 'Assert-PackageNotices.ps1'))

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem

if (-not (Test-Path -LiteralPath $CheckScript -PathType Leaf)) { throw "Cannot find $CheckScript" }

$work = Join-Path ([IO.Path]::GetTempPath()) "package-notices-$([guid]::NewGuid().ToString('n'))"
try {
    $root = Join-Path $work 'root'
    New-Item -ItemType Directory -Force -Path $root | Out-Null
    $sources = [ordered]@{
        'LICENSE'                = "MIT License`n`nCopyright (c) self-test`n`nPermission is hereby granted, free of charge, ...`n"
        'THIRD-PARTY-NOTICES.md' = "# Third-party notices`n`nSSH.NET (MIT)`n"
    }
    function Write-Sources {
        foreach ($source in $sources.GetEnumerator()) { [IO.File]::WriteAllText((Join-Path $root $source.Key), $source.Value) }
    }
    Write-Sources

    $script:n = 0
    function New-TestPackage([hashtable] $Entries) {
        $script:n++
        $path = Join-Path $work "package-$($script:n).msix"
        $zip = [IO.Compression.ZipFile]::Open($path, [IO.Compression.ZipArchiveMode]::Create)
        try {
            foreach ($entry in $Entries.GetEnumerator()) {
                $writer = [IO.StreamWriter]::new($zip.CreateEntry($entry.Key).Open())
                try { $writer.Write($entry.Value) } finally { $writer.Dispose() }
            }
        }
        finally { $zip.Dispose() }
        return $path
    }
    function Get-GoodEntries {
        # Ordinal keys, so a case can add an entry that differs from another only in case.
        $entries = [hashtable]::new([StringComparer]::Ordinal)
        $entries['AppxManifest.xml'] = '<Package/>'
        $entries['ServerMonitor.App.exe'] = 'MZ'
        $entries['Notices/LICENSE.txt'] = $sources['LICENSE']
        $entries['Notices/THIRD-PARTY-NOTICES.md'] = $sources['THIRD-PARTY-NOTICES.md']
        return $entries
    }
    function Invoke-Check([string] $Package) {
        & $CheckScript -PackagePath $Package -Root $root | Out-Null
    }

    # Baseline: the clean package passes.
    Invoke-Check (New-TestPackage (Get-GoodEntries))
    Write-Host 'PASS baseline: the clean package is accepted'

    $cases = [ordered]@{
        'no licence'                    = @({ param($e) $e.Remove('Notices/LICENSE.txt') }, 'the package has no Notices/LICENSE.txt')
        'no third-party notices'        = @({ param($e) $e.Remove('Notices/THIRD-PARTY-NOTICES.md') }, 'the package has no Notices/THIRD-PARTY-NOTICES.md')
        'the licence at the root only'  = @({ param($e) $e['LICENSE.txt'] = $e['Notices/LICENSE.txt']; $e.Remove('Notices/LICENSE.txt') }, 'the package has no Notices/LICENSE.txt')
        'an edited licence'             = @({ param($e) $e['Notices/LICENSE.txt'] = $e['Notices/LICENSE.txt'].Replace('self-test', 'someone') }, 'Notices/LICENSE.txt in the package is not byte-identical')
        'the two files swapped'         = @({ param($e) $t = $e['Notices/LICENSE.txt']; $e['Notices/LICENSE.txt'] = $e['Notices/THIRD-PARTY-NOTICES.md']; $e['Notices/THIRD-PARTY-NOTICES.md'] = $t }, 'Notices/LICENSE.txt in the package is not byte-identical')
        'truncated notices'             = @({ param($e) $e['Notices/THIRD-PARTY-NOTICES.md'] = '# Third-party' }, 'Notices/THIRD-PARTY-NOTICES.md in the package is not byte-identical')
        'empty notices'                 = @({ param($e) $e['Notices/THIRD-PARTY-NOTICES.md'] = '' }, 'Notices/THIRD-PARTY-NOTICES.md in the package is not byte-identical')
        'a second copy in another case' = @({ param($e) $e['notices/license.txt'] = 'other' }, 'the package holds Notices/LICENSE.txt more than once')
        'the only copy in another case' = @({ param($e) $e['notices/LICENSE.TXT'] = $e['Notices/LICENSE.txt']; $e.Remove('Notices/LICENSE.txt') }, 'the package holds Notices/LICENSE.txt more than once or under another spelling')
    }
    $failures = 0
    foreach ($case in $cases.GetEnumerator()) {
        $entries = Get-GoodEntries
        & $case.Value[0] $entries
        $package = New-TestPackage $entries
        $message = $null
        try { Invoke-Check $package } catch { $message = $_.Exception.Message }
        if ($null -eq $message) { Write-Host "FAIL $($case.Key): accepted"; $failures++ }
        elseif (-not $message.StartsWith("NOTICES: $($case.Value[1])", [StringComparison]::Ordinal)) { Write-Host "FAIL $($case.Key): rejected for another reason: $message"; $failures++ }
        else { Write-Host "PASS $($case.Key): rejected" }
    }

    # Source-side cases: the package copies its source faithfully and still fails.
    $sourceCases = [ordered]@{
        'a licence that is not MIT'     = @({ $sources['LICENSE'] = "All rights reserved`n" }, 'LICENSE is not the MIT licence.')
        'an empty notices source'       = @({ $sources['THIRD-PARTY-NOTICES.md'] = '' }, 'THIRD-PARTY-NOTICES.md is empty.')
        'no notices source'             = @({ $sources.Remove('THIRD-PARTY-NOTICES.md') }, 'the repository has no THIRD-PARTY-NOTICES.md.')
    }
    foreach ($case in $sourceCases.GetEnumerator()) {
        $saved = [ordered]@{}; foreach ($s in $sources.GetEnumerator()) { $saved[$s.Key] = $s.Value }
        Remove-Item -LiteralPath (Join-Path $root 'LICENSE'), (Join-Path $root 'THIRD-PARTY-NOTICES.md') -Force -ErrorAction SilentlyContinue
        & $case.Value[0]
        Write-Sources
        $entries = [hashtable]::new([StringComparer]::Ordinal)
        $entries['AppxManifest.xml'] = '<Package/>'
        $entries['Notices/LICENSE.txt'] = $(if ($sources.Contains('LICENSE')) { $sources['LICENSE'] } else { '' })
        $entries['Notices/THIRD-PARTY-NOTICES.md'] = $(if ($sources.Contains('THIRD-PARTY-NOTICES.md')) { $sources['THIRD-PARTY-NOTICES.md'] } else { '' })
        $package = New-TestPackage $entries
        $message = $null
        try { Invoke-Check $package } catch { $message = $_.Exception.Message }
        if ($null -eq $message) { Write-Host "FAIL $($case.Key): accepted"; $failures++ }
        elseif ($message -cne "NOTICES: $($case.Value[1])") { Write-Host "FAIL $($case.Key): rejected for another reason: $message"; $failures++ }
        else { Write-Host "PASS $($case.Key): rejected" }
        $sources = $saved
        Write-Sources
    }

    # A missing package is a failure, never a skip.
    $message = $null
    try { Invoke-Check (Join-Path $work 'missing.msix') } catch { $message = $_.Exception.Message }
    if ($null -eq $message -or -not $message.StartsWith('NOTICES: no package at ', [StringComparison]::Ordinal)) { Write-Host 'FAIL a missing package: not rejected as such'; $failures++ }
    else { Write-Host 'PASS a missing package: rejected' }

    $total = $cases.Count + $sourceCases.Count + 1
    if ($failures -gt 0) { throw "Package notices self-test: $failures of $total cases failed." }
    Write-Host "All $total package-notices cases rejected as required; the clean package passed."
}
finally {
    Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue
}
# Explicit success. A native command or a stub inside the suite may have left $LASTEXITCODE non-zero,
# and the GitHub Actions pwsh wrapper ends a step with `exit $LASTEXITCODE` (PR #53 B-1).
exit 0
