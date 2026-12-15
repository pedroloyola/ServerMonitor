<# Mutate temporary copies only, require detection for the stated reason, then rerun the untouched guards.
   Covers the REL.0C hardening guards:
     * release run provenance (G4) and the publishing hold (G6): each check is weakened in a copy and the
       suite must fail on the NAMED case;
     * the self-testing workflow guards (G8 pins, G2 wiring, ST-0 no Store access in a public workflow):
       each guard is weakened in a copy and its own -SelfTest must then report the surviving mutation. #>
[CmdletBinding()]
param()
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$temp = Join-Path ([IO.Path]::GetTempPath()) ('hardening-mutations-' + [guid]::NewGuid())
New-Item -ItemType Directory -Path $temp | Out-Null
$repositoryRoot = Join-Path $PSScriptRoot '../..'

$provenance = @{ Guard = 'Assert-ReleaseRunProvenance.ps1'; Suite = 'Test-ReleaseRunProvenance.ps1'; Marker = 'Provenance cases failed:' }
$publish = @{ Guard = 'Assert-ManualPublishMode.ps1'; Suite = 'Test-ManualPublishMode.ps1'; Marker = 'Publish mode cases failed:' }
$mutations = @(
    $provenance + @{ Name = 'head sha binding removed'; Edits = @(, @('if ($headSha -cne $tagCommit)', 'if ($false)')); Case = 'head sha mismatch' }
    # The weakening shown in review: prefix comparison and no format check (empty/short head_sha accepted).
    $provenance + @{ Name = 'head sha prefix compare'; Edits = @(
        @("if (`$headSha -cnotmatch `$sha) { throw 'Provenance: the run head_sha is not a full lowercase commit sha.' }", ''),
        @('if ($headSha -cne $tagCommit)', 'if (-not $tagCommit.StartsWith($headSha))')); Case = 'head sha empty' }
    $provenance + @{ Name = 'workflow path check removed'; Edits = @(, @("if ((Get-Field `$run 'path') -cne `$WorkflowPath)", 'if ($false)')); Case = 'other workflow' }
    $provenance + @{ Name = 'completed check removed'; Edits = @(, @("if ((Get-Field `$run 'status') -cne 'completed')", 'if ($false)')); Case = 'completed status missing' }
    $provenance + @{ Name = 'push-only check removed'; Edits = @(, @("if ((Get-Field `$run 'event') -cne 'push')", 'if ($false)')); Case = 'dispatch run on the tag ref' }
    $provenance + @{ Name = 'tag push check removed'; Edits = @(, @("if ((Get-Field `$run 'head_branch') -cne `$Tag)", 'if ($false)')); Case = 'other tag push' }
    $provenance + @{ Name = 'conclusion check removed'; Edits = @(, @("if ((Get-Field `$run 'conclusion') -cne 'success')", 'if ($false)')); Case = 'run failed' }
    $provenance + @{ Name = 'fork check removed'; Edits = @(, @("if (`$headRepositoryName -cne `$Repository)", 'if ($false)')); Case = 'fork head repository' }
    $provenance + @{ Name = 'main containment removed'; Edits = @(, @("if ((`$status -cnotin @('identical', 'ahead')) -or -not `$behindIsZero)", 'if ($false)')); Case = 'tag not on main (diverged)' }
    $provenance + @{ Name = 'package/tag binding removed'; Edits = @(, @('if ($PackageVersion -cne $expectedPackage)', 'if ($false)')); Case = 'package version mismatch' }
    $provenance + @{ Name = 'annotated tag name check removed'; Edits = @(, @("if ((Get-Field `$tagObject 'tag') -cne `$Tag)", 'if ($false)')); Case = 'annotated object names another tag' }
    $provenance + @{ Name = 'tag regex end anchor \z -> $'; Edits = @(, @('(0|[1-9][0-9]{0,4})\z'') { throw ''Provenance: the tag', '(0|[1-9][0-9]{0,4})$'') { throw ''Provenance: the tag')); Case = 'tag with trailing newline' }
    $publish + @{ Name = 'publishing hold check removed'; Edits = @(, @("`$isManual = -not [string]::IsNullOrEmpty(`$PublishMode) -and [string]::Equals(`$PublishMode, 'Manual', [StringComparison]::OrdinalIgnoreCase)", '$isManual = $true')); Case = 'Immediate' }
    $publish + @{ Name = 'in-flight treated as idle'; Edits = @(, @('if ($idle -ccontains $Status)', 'if ($true)')); Case = 'Immediate' }
    $publish + @{ Name = 'idle status case-insensitive'; Edits = @(, @('if ($idle -ccontains $Status)', 'if ($idle -contains $Status)')); Case = 'Immediate with status in other case' }
)

# Guards that test themselves (-SelfTest): weaken the guard, its own self-test must catch it.
$selfTesting = @(
    @{ Name = 'pin guard accepts a tag with a release comment (review S50-11)'; Guard = 'Test-WorkflowActionPins.ps1'
       Old = '@[0-9a-f]{40}\s+#\s*v[0-9]+(?:'; New = '@(?:[0-9a-f]{40}|v[0-9][0-9.]*)\s+#\s*v[0-9]+(?:'; Marker = 'Pin mutation survived' }
    @{ Name = 'pin guard accepts uppercase hex'; Guard = 'Test-WorkflowActionPins.ps1'
       Old = '@[0-9a-f]{40}\s+#\s*v[0-9]+(?:'; New = '@[0-9a-fA-F]{40}\s+#\s*v[0-9]+(?:'; Marker = 'Synthetic pin case survived' }
    @{ Name = 'G2 condition matched loosely (review R50-14, || true)'; Guard = 'Test-ReleaseWorkflowShape.ps1'
       Old = '$conditions[0].Value -cnotmatch "\A    if:\s*\$\{\{\s*github\.event_name == ''workflow_dispatch'' && inputs\.create_release == true\s*\}\}\s*\z"'
       New = '$conditions[0].Value -notmatch "if:.*github\.event_name == ''workflow_dispatch''.*&&.*inputs\.create_release == true"'; Marker = 'SURVIVED: release-build.yml / tautology' }
    # ST-0 (since December 2026): no public workflow reaches the Store again. Each rule weakened in turn; the planted
    # defect it alone catches must then survive.
    @{ Name = 'ST-0 Store workflow file name accepted'; Guard = 'Test-ReleaseWorkflowShape.ps1'
       Old = "if (`$Name -match '(?i)\Astore[-_.]')"; New = "if (`$false)"; Marker = 'SURVIVED: ST-0 / Store workflow file back' }
    @{ Name = 'ST-0 msstore matched case-sensitively'; Guard = 'Test-ReleaseWorkflowShape.ps1'
       Old = "if (`$Text -match '(?i)\bmsstore\b')"; New = "if (`$Text -cmatch '\bmsstore\b')"; Marker = 'SURVIVED: ST-0 / msstore in other case' }
    @{ Name = 'ST-0 only the microsoft-store environments refused'; Guard = 'Test-ReleaseWorkflowShape.ps1'
       Old = "if (`$Text -match '(?im)^[^#\n]*\benvironment\s*:')"; New = "if (`$false)"; Marker = 'SURVIVED: ST-0 / any other environment' }
    @{ Name = 'ST-0 Store secret names accepted'; Guard = 'Test-ReleaseWorkflowShape.ps1'
       Old = "if (`$Text -match ('(?i)\b(?:' + (`$storeSecretNames -join '|') + ')\b'))"; New = "if (`$false)"; Marker = 'SURVIVED: ST-0 / Store secret' }
    @{ Name = 'ST-0 only dotted secrets refused'; Guard = 'Test-ReleaseWorkflowShape.ps1'
       Old = "-match '(?i)\bsecrets\b(?!\s*\.\s*GITHUB_TOKEN\b)'"; New = "-match '(?i)\bsecrets\s*\.\s*(?!GITHUB_TOKEN\b)'"; Marker = 'SURVIVED: ST-0 / secret by bracket' }
    @{ Name = 'ST-0 pinned CLI installer accepted with any arguments'; Guard = 'Test-ReleaseWorkflowShape.ps1'
       Old = '-match "(?i)Install-MsStoreCli\.ps1(?! -SelfTest'')"'; New = '-match "(?im)Install-MsStoreCli\.ps1[ \t]*`$"'; Marker = 'SURVIVED: ST-0 / pinned CLI installed with another switch' }
    @{ Name = 'ST-0 other spellings of the Store CLI accepted'; Guard = 'Test-ReleaseWorkflowShape.ps1'
       Old = "-match '(?i)\bms[-_]?store')"; New = "-match '(?i)\bmsstore\b')"; Marker = 'SURVIVED: ST-0 / msstore_cli' }
    @{ Name = 'ST-0 quoted environment key accepted'; Guard = 'Test-ReleaseWorkflowShape.ps1'
       Old = "if (`$Text -match '(?im)^[^#\n]*[`"'']environment[`"'']\s*:')"; New = "if (`$false)"; Marker = 'SURVIVED: ST-0 / quoted environment key' }
    @{ Name = 'ST-0 quoted secrets key accepted'; Guard = 'Test-ReleaseWorkflowShape.ps1'
       Old = "if (`$Text -match '(?im)^[^#\n]*[`"'']secrets[`"'']\s*:')"; New = "if (`$false)"; Marker = 'SURVIVED: ST-0 / quoted secrets key' }
    @{ Name = 'ST-0 OIDC token accepted'; Guard = 'Test-ReleaseWorkflowShape.ps1'
       Old = "if (`$Text -match '(?im)^[^#\n]*\bid-token"; New = "if (`$false -and `$Text -match '(?im)^[^#\n]*\bid-token"; Marker = 'SURVIVED: ST-0 / OIDC token' }
    @{ Name = 'ST-0 write-all permissions accepted'; Guard = 'Test-ReleaseWorkflowShape.ps1'
       Old = "if (`$Text -match '(?im)^[^#\n]*\bpermissions"; New = "if (`$false -and `$Text -match '(?im)^[^#\n]*\bpermissions"; Marker = 'SURVIVED: ST-0 / write-all permissions' }
    @{ Name = 'ST-0 local actions not read'; Guard = 'Test-ReleaseWorkflowShape.ps1'
       Old = "`$pending.Enqueue(@('./.github/actions', `$null))"; New = "`$pending.Enqueue(@('./.github/no-actions', `$null))"; Marker = 'SURVIVED: ST-0 / Store CLI in a local action' }
    @{ Name = 'ST-0 local actions named by a workflow not read'; Guard = 'Test-ReleaseWorkflowShape.ps1'
       Old = "foreach (`$name in `$Workflows.Keys) { foreach (`$reference in (Get-LocalUses"; New = "foreach (`$name in @()) { foreach (`$reference in (Get-LocalUses"; Marker = 'SURVIVED: ST-0 / Store CLI in a local action outside .github/actions' }
    @{ Name = 'ST-0 local actions named by a local action not read'; Guard = 'Test-ReleaseWorkflowShape.ps1'
       Old = "if (`$file.Name -match '(?i)\Aaction\.ya?ml\z') {"; New = "if (`$false) {"; Marker = 'SURVIVED: ST-0 / Store CLI in a local action named by a local action' }
    @{ Name = 'ST-0 quoted uses key not read'; Guard = 'Test-ReleaseWorkflowShape.ps1'
       Old = "\buses[`"'']?\s*:"; New = "\buses\s*:"; Marker = 'SURVIVED: ST-0 / local action named through a quoted key' }
    @{ Name = 'ST-0 local action missing from the checkout accepted'; Guard = 'Test-ReleaseWorkflowShape.ps1'
       Old = "if (`$null -eq `$from) { continue }"; New = "continue"; Marker = 'SURVIVED: ST-0 / local action missing from the repository' }
    @{ Name = 'ST-0 local path outside the repository accepted'; Guard = 'Test-ReleaseWorkflowShape.ps1'
       Old = "if (`$directory -ne `$rootFull -and"; New = "if (`$false -and `$directory -ne `$rootFull -and"; Marker = 'SURVIVED: ST-0 / local path outside the repository' }
    @{ Name = 'ST-0 local uses path in another form accepted'; Guard = 'Test-ReleaseWorkflowShape.ps1'
       Old = "if (-not `$reference.StartsWith('./')) {"; New = "if (`$false) {"; Marker = 'SURVIVED: ST-0 / local uses path in another form' }
    @{ Name = 'ST-0 any local file accepted as a called workflow'; Guard = 'Test-ReleaseWorkflowShape.ps1'
       Old = "if (`$relative -match '\A\.github/workflows/[^/]+\.ya?ml\z') { continue }"; New = "continue"; Marker = 'SURVIVED: ST-0 / local file that is not a workflow' }
    # The other way: a guard that refuses what it must accept is caught by an accepted shape.
    @{ Name = 'ST-0 uses: in a comment followed'; Guard = 'Test-ReleaseWorkflowShape.ps1'
       Old = "'(?im)^[^#\n]*?[`"'']?\buses"; New = "'(?im)^.*?[`"'']?\buses"; Marker = 'REFUSED: ST-0 / uses: in a comment' }
    @{ Name = 'ST-0 only action.yml read'; Guard = 'Test-ReleaseWorkflowShape.ps1'
       Old = "Get-ChildItem -LiteralPath `$directory -File -Recurse -Force"; New = "Get-ChildItem -LiteralPath `$directory -File -Recurse -Force -Filter 'action.yml'"; Marker = 'SURVIVED: ST-0 / Store CLI in a local action (.yaml)' }
    @{ Name = 'ST-0 scripts next to a local action not read'; Guard = 'Test-ReleaseWorkflowShape.ps1'
       Old = "Get-ChildItem -LiteralPath `$directory -File -Recurse -Force"; New = "Get-ChildItem -LiteralPath `$directory -File -Recurse -Force -Include 'action.yml', 'action.yaml'"; Marker = 'SURVIVED: ST-0 / Store CLI in a script next to a local action' }
)

function Assert-Suites {
    foreach ($suite in @($provenance.Suite, $publish.Suite)) { & (Join-Path $PSScriptRoot $suite) | Out-Null }
    foreach ($guard in @('Test-WorkflowActionPins.ps1', 'Test-ReleaseWorkflowShape.ps1')) { & (Join-Path $PSScriptRoot $guard) -SelfTest | Out-Null }
}

try {
    Assert-Suites
    foreach ($mutation in $mutations) {
        $source = Get-Content -LiteralPath (Join-Path $PSScriptRoot $mutation.Guard) -Raw
        foreach ($edit in $mutation.Edits) {
            if (-not $source.Contains($edit[0])) { throw "Mutation target missing: $($mutation.Name)" }
            $source = $source.Replace($edit[0], $edit[1])
        }
        $copy = Join-Path $temp $mutation.Guard
        Set-Content -LiteralPath $copy -Value $source
        $detected = $false
        try { & (Join-Path $PSScriptRoot $mutation.Suite) -CheckScript $copy | Out-Null }
        catch {
            # A parser/setup error does not count as killing a mutation.
            if ($_.Exception.Message.Contains($mutation.Marker) -and $_.Exception.Message.Contains($mutation.Case)) { $detected = $true }
            else { throw }
        }
        if (-not $detected) { throw "SURVIVED: $($mutation.Name)" }
        Write-Host "MUTATION DETECTED: $($mutation.Name) [$($mutation.Case)]"
    }
    foreach ($mutation in $selfTesting) {
        $source = Get-Content -LiteralPath (Join-Path $PSScriptRoot $mutation.Guard) -Raw
        if (-not $source.Contains($mutation.Old)) { throw "Mutation target missing: $($mutation.Name)" }
        $copy = Join-Path $temp $mutation.Guard
        Set-Content -LiteralPath $copy -Value $source.Replace($mutation.Old, $mutation.New)
        $detected = $false
        try { & $copy -SelfTest -RepositoryRoot $repositoryRoot | Out-Null }
        catch {
            if ($_.Exception.Message.Contains($mutation.Marker)) { $detected = $true }
            else { throw }
        }
        if (-not $detected) { throw "SURVIVED: $($mutation.Name)" }
        Write-Host "MUTATION DETECTED: $($mutation.Name) [$($mutation.Marker)]"
    }
    Assert-Suites
    Write-Host "All $($mutations.Count + $selfTesting.Count) hardening mutations detected; original guards passed again."
}
finally {
    $resolved = [IO.Path]::GetFullPath($temp)
    if (-not $resolved.StartsWith([IO.Path]::GetFullPath([IO.Path]::GetTempPath()), [StringComparison]::OrdinalIgnoreCase)) { throw 'Unsafe cleanup path.' }
    Remove-Item -LiteralPath $resolved -Recurse -Force
}
# Explicit success. A native command or a stub inside the suite may have left $LASTEXITCODE non-zero,
# and the GitHub Actions pwsh wrapper ends a step with `exit $LASTEXITCODE` (PR #53 B-1).
exit 0
