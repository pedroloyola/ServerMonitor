<# Release workflow wiring, checked on the workflow text (no third-party YAML dependency):
   G2   release-build: a GitHub Release only from a manual dispatch with create_release=true (default
        false), in its own job that needs the build; the build job is read-only.
   ST-0 (since December 2026) no workflow of this repository reaches the Microsoft Store: no workflow file
        named store-*, no msstore (the CLI, its download or an action) under any spelling (msstore_cli,
        MSStoreCLI, ms-store), no microsoft-store environment or action, no job environment at all (a
        quoted key too), no Store secret name, no secrets context other than GITHUB_TOKEN, no secrets
        passed on (a quoted key too), no OIDC token and no write-all permissions, and the pinned CLI
        installer run only as its own self-test. The same rules read every file under .github/actions
        (action.yml, action.yaml and the scripts next to them), since a local action runs inside a
        workflow's job; reusable workflows live in .github/workflows and are read there. Store releases are built
        and submitted from the private commercial repository, which calls the scripts in tools/release
        from this one. The G4, G6, P-1, STORE-PIPE-1 and M-1 checks of the Store workflows were removed with
        them; they are in this repository's history until December 2026.
   Unsupported shapes fail closed. -SelfTest reintroduces each defect in memory and requires a failure. #>
[CmdletBinding()]
param([string] $RepositoryRoot = (Join-Path $PSScriptRoot '../..'), [switch] $SelfTest)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

function Get-Jobs([string] $Text) {
    $jobs = [ordered]@{}
    $inJobs = $false
    $current = $null
    foreach ($line in ($Text -split '\r?\n')) {
        if ($line -match '^jobs:\s*$') { $inJobs = $true; continue }
        if (-not $inJobs) { continue }
        if ($line -match '^\S') { break }
        if ($line -match '^  ([A-Za-z0-9_-]+):\s*$') { $current = $Matches[1]; $jobs[$current] = ''; continue }
        if ($null -ne $current) { $jobs[$current] += "$line`n" }
    }
    if ($jobs.Count -eq 0) { throw 'Shape: no jobs found.' }
    return $jobs
}

function Strip-Comments([string] $Text) { ($Text -split '\n' | Where-Object { $_ -notmatch '^\s*#' }) -join "`n" }

function Assert-ReleaseBuild([string] $Text) {
    if ($Text -notmatch '(?ms)^\s+create_release:\s*\n(?:\s+(?!default:)\S[^\n]*\n)*?\s+default:\s*false\s*$') { throw 'Shape G2: create_release must default to false.' }
    $jobs = Get-Jobs $Text
    $releaseJobs = @($jobs.Keys | Where-Object { (Strip-Comments $jobs[$_]) -match 'release.+create|gh @arguments' })
    if ($releaseJobs.Count -ne 1) { throw 'Shape G2: exactly one job may create the GitHub Release.' }
    $release = Strip-Comments $jobs[$releaseJobs[0]]
    if ($release -notmatch '(?m)^    needs:\s*build\s*$') { throw 'Shape G2: the release job must need the build job.' }
    # The whole condition, anchored: anything added around it ('|| true', another clause) is a different
    # condition and must be reviewed, not accepted because the expected words still appear somewhere.
    $conditions = @([regex]::Matches($release, '(?m)^    if:.*$'))
    if ($conditions.Count -ne 1 -or $conditions[0].Value -cnotmatch "\A    if:\s*\$\{\{\s*github\.event_name == 'workflow_dispatch' && inputs\.create_release == true\s*\}\}\s*\z") {
        throw 'Shape G2: the release job must run only on a dispatch with create_release == true (exact condition).'
    }
    foreach ($name in $jobs.Keys) {
        $body = Strip-Comments $jobs[$name]
        if ($name -ne $releaseJobs[0] -and $body -match 'contents:\s*write') { throw "Shape G2: job '$name' must not have contents: write." }
    }
}

# ST-0. Read on the whole file text, comments included: a Store word in a comment is cheap to
# rephrase, and a rule that skips comments is one more parser to trust. A name built on purpose to hide
# from a text guard ('ms' + 'store', a string decoded at run time) is out of scope: review catches that.
$storeSecretNames = @('AZURE_AD_APPLICATION_CLIENT_ID', 'AZURE_AD_APPLICATION_SECRET', 'AZURE_AD_TENANT_ID', 'SELLER_ID')
function Assert-NoStoreAccess([string] $Name, [string] $Text) {
    if ($Name -match '(?i)\Astore[-_.]') { throw "Shape ST-0: $Name is a Store workflow; Store releases run from the private commercial repository." }
    if ($Text -match '(?i)\bmsstore\b') { throw "Shape ST-0: $Name names msstore (the Store CLI, its download or an action)." }
    # The installer's own name (Install-MsStoreCli.ps1) has its rule below; any other ms-store, msstore_cli or
    # MSStoreCLI is the CLI under another spelling.
    if (($Text -replace '(?i)\bInstall-MsStoreCli\.ps1', '') -match '(?i)\bms[-_]?store') { throw "Shape ST-0: $Name names another spelling of the Store CLI (ms-store, msstore_cli, MSStoreCLI)." }
    if ($Text -match '(?i)microsoft-store') { throw "Shape ST-0: $Name names a microsoft-store environment or action." }
    if ($Text -match '(?im)^[^#\n]*\benvironment\s*:') { throw "Shape ST-0: $Name joins an environment; no public workflow holds environment secrets." }
    if ($Text -match '(?im)^[^#\n]*["'']environment["'']\s*:') { throw "Shape ST-0: $Name joins an environment through a quoted key." }
    if ($Text -match ('(?i)\b(?:' + ($storeSecretNames -join '|') + ')\b')) { throw "Shape ST-0: $Name names a Store secret." }
    # The secrets context only means something inside an expression (or as a reusable-workflow secrets: key).
    foreach ($expression in [regex]::Matches($Text, '(?s)\$\{\{.*?\}\}')) {
        if ($expression.Value -match '(?i)\bsecrets\b(?!\s*\.\s*GITHUB_TOKEN\b)') { throw "Shape ST-0: $Name reads a secret other than GITHUB_TOKEN." }
    }
    if ($Text -match '(?im)^[^#\n]*\bsecrets\s*:') { throw "Shape ST-0: $Name passes secrets to another workflow." }
    if ($Text -match '(?im)^[^#\n]*["'']secrets["'']\s*:') { throw "Shape ST-0: $Name passes secrets through a quoted key." }
    if ($Text -match '(?im)^[^#\n]*\bid-token["'']?\s*:\s*["'']?write\b') { throw "Shape ST-0: $Name asks for an OIDC token (id-token with write); no public workflow signs in to a cloud." }
    if ($Text -match '(?im)^[^#\n]*\bpermissions["'']?\s*:\s*["'']?write-all\b') { throw "Shape ST-0: $Name grants write-all permissions." }
    if ($Text -match "(?i)Install-MsStoreCli\.ps1(?! -SelfTest')") { throw "Shape ST-0: $Name installs the Store CLI (only its self-test may run here)." }
}

# Local actions and the scripts next to them (.github/actions/**), every file, read by the same rules.
function Get-LocalActions([string] $Root) {
    $actions = [ordered]@{}
    $directory = Join-Path $Root '.github/actions'
    if (-not (Test-Path -LiteralPath $directory)) { return $actions }
    foreach ($file in (Get-ChildItem -LiteralPath $directory -File -Recurse -Force | Sort-Object FullName)) {
        $relative = [IO.Path]::GetRelativePath($Root, $file.FullName) -replace '\\', '/'
        $actions[$relative] = ([string] (Get-Content -LiteralPath $file.FullName -Raw)) -replace "`r`n", "`n"
    }
    return $actions
}

function Get-Workflows([string] $Root) {
    $directory = Join-Path $Root '.github/workflows'
    $files = @(Get-ChildItem -LiteralPath $directory -File | Where-Object { $_.Name -match '(?i)\.ya?ml\z' })
    if ($files.Count -eq 0) { throw 'Shape ST-0: no workflow files found; refusing an unverified repository.' }
    $workflows = [ordered]@{}
    foreach ($file in ($files | Sort-Object Name)) { $workflows[$file.Name] = (Get-Content -LiteralPath $file.FullName -Raw) -replace "`r`n", "`n" }
    return $workflows
}

# Each planted defect is a job appended to release-build.yml (or a file of its own) and must fail ST-0 for its reason.
$storeJob = "`n  store:`n    runs-on: windows-latest`n    steps:`n      - name: Store`n        shell: pwsh`n        run: |`n"
$storeMutations = @(
    @{ Name = 'Store workflow file back'; Reason = 'is a Store workflow'; File = 'store-submit.yml'; Append = '' }
    @{ Name = 'Store workflow file back (.yaml)'; Reason = 'is a Store workflow'; File = 'Store-Status.yaml'; Append = '' }
    @{ Name = 'msstore command'; Reason = 'names msstore'; Append = $storeJob + "          msstore apps list`n" }
    @{ Name = 'msstore in other case'; Reason = 'names msstore'; Append = $storeJob + "          MSStore submission status 1`n" }
    @{ Name = 'msstore-cli download'; Reason = 'names msstore'; Append = $storeJob + "          Invoke-WebRequest https://github.com/microsoft/msstore-cli/releases/latest -OutFile c.zip`n" }
    @{ Name = 'floating Store action'; Reason = 'names a microsoft-store'; Append = "`n  store:`n    runs-on: windows-latest`n    steps:`n      - uses: microsoft/microsoft-store-apppublisher@cc9910a8d59f2eb55cbb83df0a3800cf3b5300e0 # v1.4`n" }
    @{ Name = 'microsoft-store environment'; Reason = 'names a microsoft-store'; Append = "`n  store:`n    runs-on: windows-latest`n    environment:`n      name: microsoft-store`n    steps:`n      - run: echo`n" }
    @{ Name = 'microsoft-store-status environment (inline)'; Reason = 'names a microsoft-store'; Append = "`n  store:`n    runs-on: windows-latest`n    environment: microsoft-store-status`n    steps:`n      - run: echo`n" }
    @{ Name = 'any other environment'; Reason = 'joins an environment'; Append = "`n  store:`n    runs-on: windows-latest`n    environment: production`n    steps:`n      - run: echo`n" }
    @{ Name = 'Store secret'; Reason = 'names a Store secret'; Append = $storeJob + "          Write-Host `${{ secrets.AZURE_AD_APPLICATION_SECRET }}`n" }
    @{ Name = 'Store secret name as a variable'; Reason = 'names a Store secret'; Append = $storeJob + "          `$id = `$env:SELLER_ID`n" }
    @{ Name = 'secret by bracket'; Reason = 'reads a secret other than'; Append = $storeJob + "          Write-Host `${{ secrets['STORE_KEY'] }}`n" }
    @{ Name = 'secret under another name'; Reason = 'reads a secret other than'; Append = $storeJob + "          Write-Host `${{ secrets.STORE_KEY }}`n" }
    @{ Name = 'whole secrets context'; Reason = 'reads a secret other than'; Append = $storeJob + "          Write-Host `${{ toJSON(secrets) }}`n" }
    @{ Name = 'secrets inherited by a called workflow'; Reason = 'passes secrets to another'; Append = "`n  store:`n    uses: ./.github/workflows/other.yml`n    secrets: inherit`n" }
    @{ Name = 'pinned CLI installed'; Reason = 'installs the Store CLI'; Append = $storeJob + "          ./tools/release/Install-MsStoreCli.ps1`n" }
    @{ Name = 'pinned CLI installed with another switch'; Reason = 'installs the Store CLI'; Append = $storeJob + "          ./tools/release/Install-MsStoreCli.ps1 -NoPath`n" }
    @{ Name = 'msstore_cli'; Reason = 'another spelling of the Store CLI'; Append = $storeJob + "          `$cli = Join-Path `$env:RUNNER_TEMP 'msstore_cli'`n" }
    @{ Name = 'MSStoreCLI'; Reason = 'another spelling of the Store CLI'; Append = $storeJob + "          Expand-Archive MSStoreCLI-win-x64.zip -DestinationPath cli`n" }
    @{ Name = 'ms-store'; Reason = 'another spelling of the Store CLI'; Append = $storeJob + "          Write-Host 'ms-store submission'`n" }
    @{ Name = 'quoted environment key'; Reason = 'joins an environment through a quoted key'; Append = "`n  store:`n    runs-on: windows-latest`n    `"environment`": production`n    steps:`n      - run: echo`n" }
    @{ Name = 'quoted secrets key'; Reason = 'passes secrets through a quoted key'; Append = "`n  store:`n    uses: ./.github/workflows/other.yml`n    'secrets': inherit`n" }
    # Built from parts, so a scan for the literal scope does not read this file as a workflow that asks for it.
    @{ Name = 'OIDC token'; Reason = 'asks for an OIDC token'; Append = "`n  store:`n    runs-on: windows-latest`n    permissions:`n      " + 'id-' + 'token: write' + "`n    steps:`n      - run: echo`n" }
    @{ Name = 'write-all permissions'; Reason = 'grants write-all'; Append = "`n  store:`n    runs-on: windows-latest`n    permissions: write-all`n    steps:`n      - run: echo`n" }
)
# Each planted local action is written to a scratch repository and must be found by Get-LocalActions, then fail ST-0.
$actionStep = "runs:`n  using: composite`n  steps:`n    - shell: pwsh`n      run: `${{ github.action_path }}/run.ps1`n"
$actionMutations = @(
    @{ Name = 'Store CLI in a local action'; Reason = 'names msstore'; Files = @{ 'store/action.yml' = "runs:`n  using: composite`n  steps:`n    - shell: pwsh`n      run: msstore apps list`n" } }
    @{ Name = 'Store CLI in a local action (.yaml)'; Reason = 'names msstore'; Files = @{ 'nested/store/action.yaml' = "runs:`n  using: composite`n  steps:`n    - shell: pwsh`n      run: msstore apps list`n" } }
    @{ Name = 'Store CLI in a script next to a local action'; Reason = 'names msstore'; Files = @{ 'store/action.yml' = $actionStep; 'store/run.ps1' = "msstore apps list`n" } }
)

$checks = [ordered]@{
    'release-build.yml' = ${function:Assert-ReleaseBuild}
}
$mutations = @{
    'release-build.yml' = @(
        @{ Old = "default: false`n        type: boolean`n      attach_package"; New = "default: true`n        type: boolean`n      attach_package"; Name = 'create_release defaults to true' }
        @{ Old = "if: `${{ github.event_name == 'workflow_dispatch' && inputs.create_release == true }}"; New = "if: `${{ inputs.create_release != false }}"; Name = 'release on tag push' }
        @{ Old = "inputs.create_release == true }}"; New = "inputs.create_release == true || true }}"; Name = 'tautology appended (|| true)' }
        @{ Old = "if: `${{ github.event_name"; New = "if: `${{ always() || github.event_name"; Name = 'tautology prepended (always() ||)' }
        @{ Old = "if: `${{ github.event_name == 'workflow_dispatch' && inputs.create_release == true }}"; New = "if: `${{ github.event_name == 'workflow_dispatch' && inputs.create_release == true }}`n    if: `${{ true }}"; Name = 'second condition line' }
        @{ Old = "contents: read         # building"; New = "contents: write        # building"; Name = 'build job writable' }
        @{ Old = "    needs: build`n"; New = ''; Name = 'release without the build' }
    )
}

$total = 0
foreach ($name in $checks.Keys) {
    $text = (Get-Content -LiteralPath (Join-Path $RepositoryRoot ".github/workflows/$name") -Raw) -replace "`r`n", "`n"
    & $checks[$name] $text
    Write-Host "PASS workflow shape: $name"
    if ($SelfTest) {
        foreach ($mutation in $mutations[$name]) {
            if (-not $text.Contains($mutation.Old)) { throw "Mutation target missing: $name / $($mutation.Name)" }
            $caught = $false
            try { & $checks[$name] $text.Replace($mutation.Old, $mutation.New) } catch {
                if (-not $_.Exception.Message.StartsWith('Shape')) { throw }
                $caught = $true
            }
            if (-not $caught) { throw "SURVIVED: $name / $($mutation.Name)" }
            Write-Host "MUTATION DETECTED: $name / $($mutation.Name)"
            $total++
        }
        & $checks[$name] $text
    }
}

$workflows = Get-Workflows $RepositoryRoot
foreach ($name in $workflows.Keys) { Assert-NoStoreAccess $name $workflows[$name] }
$actions = Get-LocalActions $RepositoryRoot
foreach ($name in $actions.Keys) { Assert-NoStoreAccess $name $actions[$name] }
Write-Host "PASS workflow shape ST-0 (no Store access): $($workflows.Keys -join ', '); local actions: $(if ($actions.Count -eq 0) { 'none' } else { $actions.Keys -join ', ' })"
if ($SelfTest) {
    $base = $workflows['release-build.yml']
    if ($null -eq $base) { throw 'Shape ST-0: release-build.yml is required for the self-test.' }
    foreach ($mutation in $storeMutations) {
        $file = if ($mutation.ContainsKey('File')) { $mutation.File } else { 'release-build.yml' }
        $caught = $false
        try { Assert-NoStoreAccess $file ($base + $mutation.Append) } catch {
            if (-not $_.Exception.Message.StartsWith('Shape ST-0')) { throw }
            # Caught by its own rule, not only by whichever other rule happens to run first.
            if (-not $_.Exception.Message.Contains($mutation.Reason)) { throw "SURVIVED: ST-0 / $($mutation.Name) (caught only by another rule: $($_.Exception.Message))" }
            $caught = $true
        }
        if (-not $caught) { throw "SURVIVED: ST-0 / $($mutation.Name)" }
        Write-Host "MUTATION DETECTED: ST-0 / $($mutation.Name)"
        $total++
    }
    foreach ($mutation in $actionMutations) {
        $scratch = Join-Path ([IO.Path]::GetTempPath()) ('st0-actions-' + [guid]::NewGuid())
        try {
            foreach ($relative in $mutation.Files.Keys) {
                $path = Join-Path $scratch ".github/actions/$relative"
                New-Item -ItemType Directory -Path (Split-Path -Parent $path) -Force | Out-Null
                Set-Content -LiteralPath $path -Value $mutation.Files[$relative] -NoNewline
            }
            $planted = Get-LocalActions $scratch
            $caught = $false
            try { foreach ($name in $planted.Keys) { Assert-NoStoreAccess $name $planted[$name] } } catch {
                if (-not $_.Exception.Message.StartsWith('Shape ST-0')) { throw }
                if (-not $_.Exception.Message.Contains($mutation.Reason)) { throw "SURVIVED: ST-0 / $($mutation.Name) (caught only by another rule: $($_.Exception.Message))" }
                $caught = $true
            }
            if (-not $caught) { throw "SURVIVED: ST-0 / $($mutation.Name)" }
        }
        finally { if (Test-Path -LiteralPath $scratch) { Remove-Item -LiteralPath $scratch -Recurse -Force } }
        Write-Host "MUTATION DETECTED: ST-0 / $($mutation.Name)"
        $total++
    }
    foreach ($name in $workflows.Keys) { Assert-NoStoreAccess $name $workflows[$name] }
    foreach ($name in $actions.Keys) { Assert-NoStoreAccess $name $actions[$name] }
}
if ($SelfTest) { Write-Host "All $total workflow shape mutations detected; original workflows passed again." }
# Explicit success. A native command or a stub inside the suite may have left $LASTEXITCODE non-zero,
# and the GitHub Actions pwsh wrapper ends a step with `exit $LASTEXITCODE` (PR #53 B-1).
exit 0
