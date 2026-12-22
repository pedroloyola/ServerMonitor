# Release automation

How a ServerAlyzer release goes from a tag to a Microsoft Store submission, what each
workflow is allowed to do, and what still needs a person.

> **Store releases go out from the private commercial repository (December 2026).** That
> repository pins this one as a submodule, builds the Store package from the same tag and runs the
> Store workflows (`store-submit`, `store-certify`, `store-status`), calling the scripts in
> `tools/release/` from here. Those three workflows, and every Store environment and secret, were
> removed from this repository; `Test-ReleaseWorkflowShape.ps1` (ST-0) fails CI if a workflow or a
> local action here uses `msstore`, joins an environment or names a Store secret again. This repository keeps
> `release-build.yml` (the public MSIX, checked), `ci.yml`, the release scripts with their self-tests,
> `release/store/` and this description of the Store stages, which the commercial workflows follow.

The design principle throughout: **the pipeline can prepare and submit, but it can never
make the product public.** Publishing stays a human act. Since REL.0E (P-1) preparing and
submitting are also separate human decisions: `store-submit` only **stages** a draft, and only a
second, separate human act sends it to certification: `store-certify`, dispatched and approved
separately, for a draft nobody edited in Partner Center, or *Submit for certification* in the Partner
Center UI after a manual edit there (owner decision (ii), step 5b of the human procedure).

## The four workflows

| workflow | where it runs | trigger | talks to the Store | commits to certification | can publish |
| --- | --- | --- | --- | --- | --- |
| `release-build.yml` | this repository (the public MSIX) | tag `v*` builds and checks; a GitHub Release only by manual dispatch | no | no | no |
| `store-submit.yml` | the private commercial repository | manual dispatch only (`STAGE`); provenance job, then the `microsoft-store` environment | yes: uploads into a draft | **no** | no |
| `store-certify.yml` | the private commercial repository | manual dispatch only (`CERTIFY <version>`); provenance job, then the `microsoft-store` environment | yes: commits the staged draft, only if nobody edited it in Partner Center (otherwise step 5b, in the Partner Center UI) | yes | no |
| `store-status.yml` | the private commercial repository | manual dispatch only, `microsoft-store-status` environment | reads only | no | no |

No workflow or local action of this repository holds a Store secret or joins an environment (ST-0).

### 1. `release-build.yml`

Builds the shippable MSIX from an exact tag and proves it is what the tag says.

1. Refuses any tag that is not `vMAJOR.MINOR.PATCH`.
2. Checks out that exact tag with full history.
3. `Assert-TagVersion.ps1` — the tag must resolve to the checked-out commit, and the
   csproj `Version` / `FileVersion` / `InformationalVersion` plus both appxmanifests must
   all agree with it. `AssemblyVersion` is deliberately excluded; it is pinned at `1.0.0.0`.
   Then `Assert-PackageVersionFloor.ps1` on that version (see *Package version floor*), before
   anything is built.
4. Installs exactly the SDK `global.json` pins (`global-json-file`; see *.NET runtime servicing*),
   then restore, non-incremental Release build, full test run, vulnerability scan.
5. Runs the release checks' own counterproof suites, so a green package check means
   something.
6. Builds the MSIX and refuses to continue if the build produced anything other than
   exactly one app package.
7. `Assert-PackageIdentity.ps1` — reads the package, not the source tree: identity name,
   publisher, version, architecture, app-level capabilities, payload hygiene, the exact set
   of executables, and that **every executable is PE subsystem 2 (Windows GUI)**.
8. `Assert-PackageRuntime.ps1` — also reads the package. Both executables are **self-contained
   for .NET**: each `runtimeconfig.json` has `includedFrameworks` and no shared-framework reference,
   and each `deps.json` is RID-specific and names the same runtime pack. Both are on the same
   runtime version. Every asset their `deps.json` names is present next to them, and so are the
   runtime files. The Windows App Runtime is still a **framework package**: the `PackageDependency`
   is declared, and `Microsoft.WindowsAppRuntime.dll` is not in the payload. Windows does not ship
   .NET 10 and the Store has no .NET framework package, so a framework-dependent package would not
   start on a clean machine (REL.0C). The bundled `Microsoft.NETCore.App` must also be at or above
   the **runtime floor** in `release/min-dotnet-runtime.txt`, and the runtime files themselves
   (`hostfxr`, `hostpolicy`, `System.Private.CoreLib`, `System.Runtime`) must report that same
   version in their version resource (see *.NET runtime servicing*).
   Then `Assert-PackageResources.ps1`: the package's default (fallback) language — the first manifest
   `<Resource Language>` and the `scoreAsDefault="1.0"` candidate of each string in `resources.pri` —
   is **en-US**, and every `ms-resource:` string of the manifest (`AppDescription` always) resolves,
   non-empty, in en-US, pt-PT and pt-BR. It dumps `resources.pri` with the build's own `makepri`
   (Microsoft.Windows.SDK.BuildTools, else the Windows SDK) and fails closed when there is none.
9. `Write-PackageTrace.ps1` — the **build record**: commit, SDK (must equal the `global.json` pin),
   bundled .NET runtime and floor (re-proven from the package), Windows App Runtime dependency and
   SHA-256, written as `<package>.build.json` next to the package and into the run summary.
10. `Assert-DistributionPrivacy.ps1` — opens everything about to be uploaded (the build record
   included) and fails closed if any file carries an absolute development path (see *Distribution
   privacy* below). It runs before the upload and before the GitHub Release, so a failure publishes
   nothing.
11. Writes the SHA-256 next to the package and uploads the package, the checksum and the build
   record as a workflow artifact.
12. Creates the GitHub Release **only if it does not already exist**, and by default
   **does not attach the MSIX**: the Microsoft Store is the distribution channel. Its notes are
   `docs/release-notes-<version>.md` from the tagged commit; when that file is missing or empty the
   step **fails** and no Release is created (RELEASE-NOTES-1), so commit the notes before tagging.

**The GitHub Release is never a side effect of a tag push (G2).** A push of `vX.Y.Z` runs every
step above up to the artifact upload, in a `build` job with **read-only** repository access. The
Release is created by a separate `release` job, which runs only on a **manual dispatch** with
`create_release: true` (default `false`), only after the `build` job succeeded, and is the only job
with `contents: write`. `attach_package` stays `false` by default. The MSIX name carries the commit
that was actually checked out (`git rev-parse HEAD`), not `github.sha`, which on a manual dispatch is
the commit of the branch the dispatch ran on.

> **Sections 2, 2b and 3** describe the Store workflows as they ran in this repository until
> December 2026. The commercial repository's workflows of the same names keep these stages and call
> the same scripts; their runner, environments and secrets are set up there, and their run logs are
> that repository's. Where these sections say a shape guard here enforces something, that held while
> the workflows lived here.

### 2. `store-submit.yml` (stage only)

Takes the artifact from a `release-build` run and **stages** it in a Partner Center draft of the
existing product. It never commits: there is no commit step in the workflow, and
`Test-ReleaseWorkflowShape.ps1` failed CI if one was added (P-1).

It never builds. The package must arrive from a specific run id and its SHA-256 must match
what the operator types in, so the thing that gets certified is provably the thing that was
built and checked.

Inputs: the release tag (`vX.Y.Z`), the run id of that tag's `release-build` run, the package
version (`X.Y.Z.0`), the SHA-256 from that run, and `STAGE`.

Order of operations, and why:

0. **Provenance job (G4)**, with no environment, no reviewer prompt and no Store secret, only the
   job's `GITHUB_TOKEN` with `actions: read`. It reads the run, the tag ref (and the annotated tag
   object behind it) and a `tag...main` comparison from the GitHub API, and
   `Assert-ReleaseRunProvenance.ps1` fails closed unless the run is
   `.github/workflows/release-build.yml` of this repository (not a fork), `completed` with
   `success`, started by the **push of that tag** (`event push`, `head_branch` = tag), on exactly the
   commit the tag points at, that commit is contained in `main`, and the package version is the
   tag's version with Revision 0. Runs started by a manual dispatch are refused: the API records the
   dispatching branch's commit for them, not the tag they built, so they cannot be bound to the tag.
   The submit job `needs` this job, so a failure here stops everything before anyone is asked to
   approve the Store environment.
1. Confirmation phrase `STAGE`, plus shape checks on the version, digest and the tag commit handed
   over by the provenance job.
2. Download the artifact from the named run. Before any secret is used, with this checkout's gates:
   the version floor; the file name must be `ServerAlyzer_<version>_x64_<first 7 of the tag
   commit>.msix`; the full package identity check against the typed SHA-256; distribution privacy;
   and the **package runtime** check (`Assert-PackageRuntime.ps1`, REL.0C). The runtime check ships
   with the self-contained runtime change; on a branch where the script does not exist yet the step
   **fails** on purpose instead of skipping, so a framework-dependent package can never be submitted.
3. `msstore reconfigure` from environment secrets, passed to the step as environment values rather
   than written into the generated script.
4. `msstore apps get 9N6ZBSBN1TD2` — the product must report identity
   `PedroLoy.ServerAlyzer`, or the run stops.
5. **`Assert-NoPendingSubmission.ps1`.** This is the most important guard in the pipeline,
   because of what `msstore publish` does to a draft that already exists (see *What `msstore
   publish --noCommit` does to an existing draft* below): it **deletes** it. So the workflow
   refuses to run at all while anything is in flight (anything but `None`, `Published`,
   `Canceled`), and fails closed on unparseable output. A `PendingCommit` draft (typically one
   this workflow staged and a person is completing) gets an explicit refusal that says what to do
   instead: certify it with `store-certify` (or, if it was edited in Partner Center, in the Partner
   Center UI, step 5b), or delete it by hand in Partner Center to stage again.
   The workflow calls the guard **exactly** as `Assert-NoPendingSubmission.ps1 -SubmissionPath
   before.json`, with its default allowed statuses; the shape guard refuses any other call (an extra
   `-AllowedStatuses`), and the guard's self-test runs through that default and pins it, so neither
   side can quietly let a `PendingCommit` draft through (PR #56 Relay M-1).
6. `msstore publish <msix> -id <productId> --noCommit` — uploads the package and leaves the
   submission in draft. This must come **before** metadata edits, because `publish`
   recreates the draft.
7. `msstore submission get`, then `Update-StoreSubmission.ps1`, which asserts
   `targetPublishMode == Manual`, asserts visibility, asserts that the draft's one pending upload is
   the file this run uploaded (`-ExpectedPackageFileName`, see *Before the commit* below), and writes
   the release notes from `release/store/`. The release notes are the only listing field this
   workflow writes through the API.
8. `msstore submission update <productId> --payload updated.json` applies the metadata. The JSON is
   read from the file, so the SAS upload URL it holds is not on the command line (Vigil L-2).
9. **Read back from the Store and prove the draft is staged, not committed**
   (`Assert-StagedSubmission.ps1`, on what the Store actually stored, not on the file that was
   sent): status exactly `PendingCommit`, `targetPublishMode` `Manual`, visibility unchanged, exactly
   one pending upload **under the file name this run uploaded**
   (`ServerAlyzer_<version>_x64_<first 7 of the tag commit>.msix`, which `msstore publish` writes into
   `applicationPackages[].fileName`) and **no newer live package**. It prints the draft's packages
   (`fileName / fileStatus / version` only) and, per language, the lengths and counts of the listing
   fields and whether the release notes equal the repository's.
10. **Hand over.** The run summary reports the draft's **submission id**, the package and the next
    steps. Nothing has been sent to certification. A person reviews the draft in Partner Center; how
    it is then certified depends on whether they edit it there (owner decision (ii), see
    *Staged release: the human procedure*).

#### Before the commit: the draft has no package version yet (STORE-PIPE-1)

What a staged draft looks like, from the pinned CLI's source (`PrepareBundleAsync`, v0.4.3) and the
submission API documentation, and seen in the first live STAGE run (SVA-9, run 42478961083, which
failed on it):

- `msstore publish --noCommit` marks the published package `PendingDelete` and adds the upload as
  `{ fileStatus: PendingUpload, fileName: <the uploaded file> }`, **without a `version`**. The API
  says that apart from `fileName`, `fileStatus` and two system-requirement fields "the other values
  are populated by Partner Center". It fills in `version` only when it processes the upload, which
  happens **after the commit** (`CommitStarted`, then `PreProcessing`). What SVA-9 **observed** is
  only the first half: no version before the commit. That the version is filled in after the commit
  is documented and inferred, **not yet observed**; its first live proof is `store-certify` at 1.1.9.
- So before the commit no script can read the new version from the draft. The rule both
  `Update-StoreSubmission.ps1` and `Assert-StagedSubmission.ps1` apply is: exactly one `PendingUpload`
  entry, whose `fileName` is byte for byte `ServerAlyzer_<version>_x64_<sha7>.msix`; a `version` on it
  is optional but, if present, must be the expected one; every other package is `PendingDelete`, or
  live with a readable version older than the expected one; anything else (two pending uploads, none,
  another name, a `fileStatus` or `version` that is not one string) fails. The name binds the draft to
  the bytes that were proven before the upload (version floor, package identity, SHA-256 against the
  release run, tag-commit file name). The rule before STORE-PIPE-1 required the version and read the
  real draft as `[]`; the self-tests keep that as a regression case.
- The **Partner Center UI** shows such a draft as unchanged ("Sem alterações" / "No changes"), with
  the **previous** package (for example `ServerAlyzer_1.1.7.0_x64_1ff0fe3.msix`, *Validated*) and no
  row for the new one. Our reading (an **inference**, not documented): the UI shows the processed
  package set, and the upload is a pending operation until the commit. That is expected and does
  **not** mean the upload was lost. Check the
  staged file in the read-back log of the `store-submit` run (the `PendingUpload` line), not on the
  *Packages* page.
- The version is proven after the commit, by `store-certify` (see 2b step 5), on the expectation
  above that Partner Center fills it in then (documented, not yet observed: first live proof at
  1.1.9). If it does not, the wait fails closed (R3b).
- The submission JSON also holds `fileUploadUrl`, a SAS URI with **write** access to the upload. No
  script prints it, and the workflows keep the JSON only in the job's working directory, never as an
  artifact. Each Store job ends with an `if: always()` step that removes those files by name
  (`store-submit`: `before.json`, `draft.json`, `updated.json`, `readback.json`; `store-certify`:
  `draft.json`), and `msstore submission update` reads `updated.json` by `--payload`, so the URL is
  not on its command line (Vigil L-2; the shape guard enforces both). The URL stays **in**
  `updated.json`: the pinned CLI deserializes the file and PUTs the whole object, and neither its
  source nor the API documentation says whether Partner Center accepts the update without it, which
  only a live call could settle. Outside our control: the pinned CLI itself logs the URL at
  Information level when it uploads (`IStorePackagedAPIExtensions.cs`, v0.4.3); the public log of
  the SVA-9 run shows no `sig=`. Any future capture of a real draft (for a fixture) must remove it
  before the file is written anywhere.

#### What `msstore publish --noCommit` does to an existing draft

Sources: the CLI documentation (DOC) and the CLI source, `microsoft/msstore-cli` `main` at
`5f15f06` (2026-10-06), `IStorePackagedAPIExtensions.PublishAsync` and the `submission` commands
(VERIFIED by reading the source; no Store call was made). The pinned release, **v0.4.3**
(`193cb57`), differs from `5f15f06` only in `version.json` (v0.4.3 side) and two unit-test fixtures
(`5f15f06` side), so this behaviour is the pinned CLI's (VERIFIED with the GitHub compare API, REL.0E).

- `--noCommit` is **not a dry run**: it creates or reuses a draft, uploads the package and updates the
  draft; it only skips the final commit (DOC: "`--noCommit` uploads the package and updates the
  draft; it isn't a dry run").
- **Existing draft + a published submission** (our product): `publish` **deletes the pending draft**
  and creates a new one from the last published submission, discarding everything staged in it —
  listing text, screenshots, release notes, notes for certification (DOC and source:
  `if (pendingSubmissionId != null && lastPublishedSubmittion != null) DeleteSubmissionAsync(...)`).
  There is no prompt and no option to keep it. `--noCommit` changes nothing here.
- Existing draft and **no** published submission (first submission only): the draft is reused, or
  deleted and recreated if its upload URL expired or it is `CommitFailed`. Not our case.
- `msstore submission get` returns the pending draft if there is one, **otherwise the last published
  submission**; `msstore submission publish` commits whatever that lookup returns. It takes no
  submission id. Hence `Assert-StagedSubmission.ps1` proves `status == PendingCommit` and the id as
  the last read before any commit.
- `msstore submission update` replaces the **whole** submission with the JSON it is given (DOC), which
  is why `Update-StoreSubmission.ps1` starts from `submission get` and changes only the release notes.

Guarding against it: `Assert-NoPendingSubmission.ps1` before the upload (stage refuses while any
draft exists), the shared `store-submit` concurrency group (stage and certify never overlap), and no
workflow ever calls `msstore publish` except that one upload with `--noCommit`. A draft created in
Partner Center *between* the in-flight check and the upload (seconds) would still be deleted; the
procedure below says not to edit the product in Partner Center while a stage run is in progress.

**The Store CLI is pinned and verified (REL.0E; addresses the Vigil PR #56 Medium, whose closure is Vigil's call).** The
CLI receives the Store client secret in `reconfigure` and decides what is deleted or committed, so the
three Store workflows no longer use `microsoft-store-apppublisher` (which installed whatever release was
**latest**, unchecked). Their *Setup* step runs `tools/release/Install-MsStoreCli.ps1`, which installs
only the release named in `tools/release/msstore-cli-pin.json` and fails closed, before *Configure*:

| Check | Pinned value (v0.4.3) |
| --- | --- |
| Exact asset URL (the tag, never `latest`) | `releases/download/v0.4.3/MSStoreCLI-win-x64.zip` |
| Archive SHA-256 and size, **before** extraction, on one private copy held open exclusively through the extraction | `c5fb008b616f96b1b55f1d52e4e0a5dd8f6c156129b5f52f9b97ec0eed11bd57`, 57 635 931 bytes |
| Authenticode `Valid`, signer subject and issuing CA, on `msstore.exe`, `msalruntime.dll`, `libSkiaSharp.dll` | `CN=Microsoft Corporation, O=Microsoft Corporation, L=Redmond, S=Washington, C=US`, issued by `CN=Microsoft Code Signing PCA 2024, O=Microsoft Corporation, C=US` |
| `msstore.exe` product version (read, not executed) | `0.4.3.2+193cb57f2a` (source commit `193cb57f2a58a50c9fd4d000fa12c6078852bb7a`) |

Provenance of the pin (VERIFIED 2026-10-16, without running the CLI): the hash is the same in the
downloaded file, GitHub's asset digest and the release's own `MSStoreCLI-win-x64.zip.sha256.txt`; the
archive's SPDX build manifest names Microsoft's official build of `microsoft/msstore-cli` at
`193cb57`. The release has no GitHub artifact attestation and the tag commit is unsigned, so the
Authenticode signer and the pinned hash are the trust anchors. The issuing CA is pinned exactly: the
hash fixes the bytes, so the signature (and its issuer) of this release cannot change; a new release
signed under another Microsoft CA is a pin update anyway. The thumbprint is not pinned (the signing
certificate is renewed yearly; it adds nothing the hash does not already fix).

The archive is copied into a new folder with a random name and opened once with `FileShare.None`;
the hash and the extraction read that same handle, so the file cannot be swapped or rewritten between
the check and the extraction (Vigil #66 L-1).

**Known gap (documented, not enforced):** M-1 does not forbid another step from writing `GITHUB_PATH`
and putting a different `msstore` ahead of the verified one. In the three Store workflows today the
only other steps are the repository's own `run:` steps and two pinned actions, `actions/checkout` and
(store-submit) `actions/download-artifact`; none of the `run:` steps writes `GITHUB_PATH` (VERIFIED by
search), and neither action is expected to (HYPOTHESIS). A change adding one is a workflow change under
review (Vigil #66 Nit-2). `Test-ReleaseWorkflowShape.ps1` (M-1)
refused the action, any other download of `msstore-cli`, an installer call with arguments, a condition
or `continue-on-error` on it, and any `msstore` use before it.

**Updating the CLI is a reviewed pull request:** take every value of the pin from the new release
(digest, `.sha256.txt`, signature and product version of the extracted `msstore.exe`), re-read
`PublishAsync` and the `submission` commands at the new tag, and run
`./tools/release/Install-MsStoreCli.ps1 -ArchivePath <zip> -Destination <empty folder> -NoPath` on the
downloaded archive. Dependabot cannot track a release-asset hash.

### 2b. `store-certify.yml` (the certification gate)

Commits to certification the draft that `store-submit` staged, after a person reviewed it. A
**second dispatch**, with its own inputs, its own confirmation phrase and its own approval of the
`microsoft-store` environment (each run is approved separately). It uploads nothing, edits nothing
and deletes nothing (`Test-ReleaseWorkflowShape.ps1` enforced this).

**Only for a draft nobody edited in Partner Center (owner decision (ii), STORE-PIPE-1).** Microsoft
documents that a submission created through the API and then changed in Partner Center can no
longer be changed or committed through the API, and may be left in an error state that only a
delete clears. So when the listing text or screenshots were edited in the draft in Partner Center,
certification is done **in the Partner Center UI** (*Submit for certification*, with *Publish
manually* still selected) and `store-certify` is **not** dispatched. The input description of
`confirm` and the run summary say the same.

Inputs: the release tag, the run id of that tag's `release-build` run, the package version, the
**submission id** from the stage run's summary, and the phrase **`CERTIFY <version>`** (for example
`CERTIFY 1.1.7.0`, so a phrase typed for another release cannot certify this one).

0. The same provenance job (G4) as `store-submit`, before the environment is reached. It also refuses a
   malformed `submission_id` or a phrase other than `CERTIFY <version>` (and `store-submit`'s
   provenance job a phrase other than `STAGE`), so a doomed run fails **before** anyone is asked to
   approve the environment.
1. Confirmation phrase, version, submission id and tag commit checked again before any secret is used;
   the version floor is re-checked. `SUBMISSION_ID` comes **only** from the dispatch input: the shape
   guard refuses a second declaration, an assignment, a `GITHUB_ENV` write, an environment API call or
   **any `Env:` provider path** other than the `$env:`/`${env:}` reads (so `Set-Item` and its alias `si`,
   `ni`, `sc`, ... are all refused by one rule; only a line that is exactly `<indent>env:`, a YAML key, is
   exempt, so `cd env:` / `Push-Location Env:` followed by a relative `si` is refused too) that could rebind it
   to the draft itself (PR #56 Relay W4, W11; Vigil L-4). A provider path built from strings
   (`'En' + 'v:…'`) is the documented W1/W2 limit.
2. `msstore reconfigure`, `msstore apps get` (identity), as in `store-submit`.
3. **`Assert-StagedSubmission.ps1 -ExpectedSubmissionId`**, on a fresh `msstore submission get`,
   immediately before the commit: the pending draft must be exactly the staged submission id, still
   `PendingCommit`, on the publishing hold (`Manual`), with the visibility unchanged, carrying the
   package version **as the file uploaded from the tag commit** that the provenance job proved
   (`TAG_COMMIT`, PR #56 Vigil L-1; another package of the same version under another name is refused)
   and no newer live package. Otherwise nothing is committed. The listing report is printed again
   (what is about to be certified).
4. `msstore submission publish` — the only commit in the pipeline. The publishing hold stays in
   force, so certification never means publication.
5. **`Wait-CommittedSubmission.ps1`** (STORE-PIPE-1): Partner Center fills in the package version
   only while it processes the commit (documented and inferred, not yet observed: first live proof
   at 1.1.9). The step reads the submission (`msstore submission get`) at
   most 30 times, 20 s apart, while it is `CommitStarted` or `PreProcessing`, and stops at the first
   other status. It then requires `Certification`, `Release` or `PendingPublication` (exact, case
   included; `Release` can follow `PreProcessing` directly, as it did for 1.1.24) and, on a re-read of the
   same submission id, `targetPublishMode` still `Manual` (the hold survived the commit), the package
   named `ServerAlyzer_<version>_x64_<sha7>.msix` as `Uploaded` with `version` equal to the expected
   one and no other live package of that or a newer version.
   `CommitFailed`, `PreProcessingFailed`, `ReleaseFailed`, `Publishing`, `Published` or any other
   status, a version mismatch, another submission
   id and a timeout fail the run. The submission is then left as it is: nothing can go live, because
   of the publishing hold; to stop it, cancel it in Partner Center (R4). It prints only status, id
   and the packages' `fileName / fileStatus / version`, never the submission JSON; like the other
   Store scripts it prints a value read from Partner Center only if it is plain
   (`[A-Za-z0-9._ -]`, at most 200 characters), else `<unprintable>`, so a value cannot inject a
   workflow command (Vigil L-1). Its reads go through
   an injectable function, so `-SelfTest` runs every case offline.
6. Report the resulting state.
7. Remove the submission JSON files (`if: always()`, see §2 *Before the commit*).

No step of either Store job may be conditional (other than the final report and the JSON cleanup,
whose exact form, one `Remove-Item` of named `.json` files, the shape guard pins) or
`continue-on-error`, so a later Store call can never run past a failed guard.

**Logs (STORE-PIPE-1 round 3).** Every print of raw CLI output in the three Store workflows (`apps get`,
`submission status`, and `store-status`'s output when it holds no JSON) goes out between
`::stop-commands::<token>` and `::<token>::`, with a fresh random token per step that is never printed
before its stop line, so a value in the output cannot run as a workflow command (a forged `::error::`
or `::notice::` at the gate, Vigil V-1). No `msstore` call may run with `--verbose` / `-v`, since the
pinned CLI logs the SAS upload URL at Information level (Vigil V-3). The shape guard enforced both.

**Limits of the shape guard.** `Test-ReleaseWorkflowShape.ps1` read the workflow **text**. It caught
regressions written the ordinary way: a commit step put back, `--noCommit` dropped, a guard removed,
reordered, made conditional or widened. It did not try to recognise a deliberately disguised command,
for example a verb held in a variable (`msstore submission $verb`) or a direct REST call to the
submission's `commit` endpoint (PR #56 Relay W1/W2). Against a hostile edit the controls are the pull
request review and the branch protection on `main`, which the Store environment's deployment rule
depends on. Chasing disguises with more patterns is deliberately not attempted.

### 3. `store-status.yml`

Read-only. Reports one of:

| reported state | underlying API status |
| --- | --- |
| `NO SUBMISSION` | `None` |
| `DRAFT (not submitted)` | `PendingCommit` |
| `SUBMITTED` | `CommitStarted` |
| `CERTIFICATION IN PROGRESS` | `PreProcessing`, `Certification`, `Release` |
| `CERTIFIED (awaiting manual Publish now)` | `PendingPublication` |
| `PUBLISHING` | `Publishing` |
| `PUBLIC` | `Published` **and** visibility `Public` |
| `PUBLISHED (audience: X, not public)` | `Published` with any other visibility |
| `FAILED (…)` | any `*Failed` |

`Published` is not the same as public. A product whose visibility is `Private` is published
to its audience and to nobody else, and the report says so rather than claiming the product
is live.

**The run fails when a submission in flight is not on the publishing hold (G6)**, after printing
the report: `Assert-ManualPublishMode.ps1`.
- **In flight** (`PendingCommit`, `CommitStarted`, `PreProcessing`, `Certification`, `Release`,
  `PendingPublication`, `Publishing`), or any status it doesn't know, including an empty one:
  `targetPublishMode` must be `Manual`, or the run fails. Such a submission would publish itself once
  certification passes, and a mode changed in Partner Center during certification used to produce
  only a warning.
- **Idle** (`None`, `Published`, `Canceled` and the five `…Failed` states): a different mode on that
  last submission is reported, not failed. Nothing is waiting to be published, and the next
  submission's mode is set and verified by `store-submit` itself.

So `store-status` stays usable as the "product is idle" check before a submission.

Artifact paths are also validated: exactly one regular `.msix`, directly inside `incoming`,
with a file name matching `\A[A-Za-z0-9._-]+\.msix\z`; reparse points and nested packages
are rejected. The upload step receives the path through `env`, revalidates it and passes
it as a quoted argument. Inputs, step outputs, other jobs' outputs (`needs.*`) and the event
payload (`github.event.*`) must not be interpolated into `run` scripts;
`Test-WorkflowRunInterpolation.ps1 -SelfTest` checks `release-build.yml`, and each Store workflow
wherever it exists (the commercial repository runs it on its own copies with `-RepositoryRoot`), and
proves detection by reintroducing each kind of interpolation in memory.

**Actions are pinned to full commit SHAs (G8)** in `release-build.yml` and the Store workflows, with the release
in a trailing comment (`uses: actions/checkout@<40 hex> # v4.4.0`). A tag or branch is a moving
reference, and these jobs hold Store secrets or write Releases. `Test-WorkflowActionPins.ps1
-SelfTest` fails on any other form; like the interpolation guard, it checks each Store workflow wherever
it exists. Dependabot keeps proposing updates for SHA-pinned actions;
review each one as a supply-chain change (the release notes and the diff of the action), and keep
the comment in step with the SHA. `ci.yml` (no secrets, read-only token) still uses major tags.

`Test-ReleaseWorkflowShape.ps1 -SelfTest` checks the wiring itself: the Release only from the
dispatch-only job (G2), and ST-0. ST-0 reads every workflow in `.github/workflows` (reusable ones
included), every file under `.github/actions`, and every file under each directory a workflow or a
local action names with `uses: ./path` anywhere in the repository (`action.yml`, `action.yaml` and the
scripts next to them), followed from one local action to the next. A local `uses:` path that is not in
the checkout (made at run time by a second checkout or a download), that leaves the repository, that is
not written as `./path`, or that names a file other than a workflow in `.github/workflows` fails closed.
None of them may:

- be named `store-*` (workflows);
- use `msstore` (the CLI, its download or an action), in any case;
- name the CLI under another spelling (`msstore_cli`, `MSStoreCLI`, `ms-store`);
- name a `microsoft-store` environment or action;
- join any environment, through a plain or a quoted (`"environment":`) key;
- name a Store secret, or read a secret other than `GITHUB_TOKEN`;
- pass secrets to another workflow, through a plain or a quoted (`"secrets":`) key;
- ask for an OIDC token (`id-token` set to `write`) or grant `permissions: write-all`;
- run the pinned CLI installer other than as its self-test.

Each rule is proven by breaking it in memory (a planted local action is written to a scratch
repository, so the reading of `.github/actions` and of the `uses: ./path` directories is proven too),
and must be caught by its own rule; four accepted shapes (a clean action outside `.github/actions`, one
named twice, a called workflow, a `uses:` in a comment) must pass and read exactly their files. A
name built on purpose to hide from a text guard (`'ms' + 'store'`, a string decoded at run time) is out
of scope: review catches that. Until December 2026 it also checked the
wiring of the Store workflows (provenance before the Store environment, every gate before the Store CLI
is configured, `store-status` failing off the publishing hold); those checks were removed with the
workflows.

## Package version floor

`release/min-package-version.txt` tracks the minimum acceptable package version, currently
**1.1.7.0**. It exceeds the installed Developer version 1.1.2.2 and the local QA versions
1.1.3.0 through 1.1.6.0, preserving the upgrade path. This is the provisional REL.0
candidate; a future release may use 1.2.0.0.

`Assert-PackageVersionFloor.ps1` requires exactly four canonical decimal components,
MSIX component bounds and **Revision = 0** (a nonzero revision was rejected by Partner
Center). Missing, malformed or ambiguous floor files stop the run. Equality is allowed
for a retry of the same candidate; this tracked floor is not a live Store history query.

The release workflow checks the floor after tag/source coherence and before building or
uploading. The submission workflow checks it again with the current checkout's floor,
before any Store CLI or secret use, and verifies that the actual package identity matches
that checked version. An older artifact cannot bypass the current submission gate.

To raise the floor, review all previously used Developer, QA and Store versions, select a
strictly higher four-part version ending in `.0`, update the single version line in the
floor file and explain the reason in its comments. Never lower it to accept an old artifact.
Run the floor, tag and mutation suites below. The RC preparation updates the project and
both manifests together and creates the matching `vMAJOR.MINOR.PATCH` tag separately;
changing the floor alone does not bump those files or authorize a release.

## Distribution privacy

A build records where it ran. Without care, every Release DLL carried the PDB path of the
developer's checkout (the PE CodeView entry), and `ServerMonitor.App.dll` a `CallerFilePath`
constant: a user profile and folder layout, shipped inside the MSIX (`PRIV-PDBPATH`).

**The fix** is `src/Directory.Build.props`: Release builds of every project under `src/` set
`ContinuousIntegrationBuild`, which turns on the SDK's deterministic source paths. The git
checkout is mapped to `/_/` in the PE, the PDB and `CallerFilePath`, and Source Link is written
against the mapped paths, so the PDB still resolves to the exact commit on GitHub. Debug is not
affected: breakpoints and source stepping keep the real local paths — so a **Debug package must
never leave the machine**, and any package that is shared goes through the gate first. The file
chains to a repository-root `Directory.Build.props` if one is ever added (and only that one).

**The gate** is `tools/release/Assert-DistributionPrivacy.ps1`.

* *Channels:* zip containers are opened recursively and entry names are checked; every PE is
  parsed with System.Reflection.Metadata (CodeView PDB path, embedded portable PDB — decompressed
  and checked against its declared size — and every `#US` string, where `CallerFilePath` lands);
  every portable PDB is parsed (documents, then Source Link and the rest of its bytes); every file
  is then byte-scanned as UTF-8 and UTF-16 (both alignments).
* *Detectors:* absolute drive, UNC, profile (`\Users\`, `/home/`, `/Users/`) and CI runner paths,
  plus this machine's own profile, user name, computer/domain name, checkout and CI workspace, read
  from the environment at run time. A path made only of non-ASCII folder names is caught only by
  those environment literals, on the machine it came from.
* *Fail-closed:* no input, a missing input, an empty directory, anything it cannot parse (reported
  with its exception type or a fixed reason), a Windows/MSF PDB, nesting deeper than 4, a file or
  zip entry over 1 GiB or a run over 2 GiB decompressed (`-MaxEntryBytes`, `-MaxTotalBytes`), a
  missing required file, an internal error, and **two artifacts or two inputs with the same name**
  (so nothing keyed by a name — the allowlist, the report — can confuse them).
* *Redaction:* the output names the artifact, the channel, the category and a 12-hex SHA-256 token
  of the matched text. Any part of an artifact name (input, file or zip entry) that itself matches
  a detector is printed as `<redacted:token>`, in the console, in `-ReportPath` JSON and in the
  allowlist candidates. Errors never carry an exception message.

It runs in `release-build.yml` (before the upload), in `store-submit.yml` (before the Store), and
in CI on every PR twice: on the first-party Release binaries, and on a **packaged** Release build
made exactly as `release-build.yml` makes it (unsigned, nothing uploaded), with the allowlist — the
proof that the allowlist holds for the runner's SDK before a release depends on it. That CI
package job also runs, on the same package, `Assert-PackageVersionFloor.ps1` and
`Assert-PackageIdentity.ps1` (with the version the repository declares: `Get-RepositoryPackageVersion.ps1`
reads the csproj `FileVersion` and both manifests and refuses any disagreement), `Assert-PackageRuntime.ps1`, `Assert-PackageResources.ps1`
and `Write-PackageTrace.ps1`, so every gate `release-build.yml` applies to the package is exercised on
every PR, not first on release day.

**Third-party binaries** carry their vendors' build paths (Microsoft build agents, NuGet
authors' machines). `tools/release/distribution-privacy-allowlist.json` excuses each one by exact
file name plus either the SHA-256 of the very bytes that produced the finding or the exact path
tokens, for the categories reviewed; `reason` is a single string. Files this repository builds, and
environment matches, can never be allowlisted. After a dependency update the gate fails closed;
regenerate the candidates with `-AllowlistCandidatesPath` (written redacted, reason `REVIEW`, which
the loader refuses), review each entry, write its real reason, and commit it. Never widen a
category to make a run pass.

The package carries the **.NET runtime** (REL.0C), so its native binaries (`coreclr.dll`,
`clrjit.dll`, `hostfxr.dll`, `mscordaccore*.dll`, `msquic.dll`, …) carry Microsoft build-agent paths.
Their allowlist entries are bound to path tokens, which stayed identical across runtime patches
10.0.11 to 10.0.13. Two things can change with a .NET patch: the file name
`mscordaccore_amd64_amd64_<file version>.dll`, and a token of `Microsoft.DiaSymReader.Native.amd64.dll`
(10.0.11 had its own; 10.0.12 and 10.0.13 share theirs). The SDK is pinned, so this happens only
in the pull request that moves `global.json` to a new SDK: its package job fails closed on those
files, and only on those. Review the candidates and add them in that same pull request. When the
runtime floor rises, **prune** the entries below it: `Test-RuntimeServicing.ps1` (S4) refuses a
versioned `mscordaccore` entry under the floor (the runtime patch is the file version's build
number divided by 100: `10.0.1326.x` is 10.0.13) and one whose `reason` does not name its runtime.
Such a package is refused by the runtime check anyway, so a stale entry could only widen the gate.

## .NET runtime servicing

Decision: ADR-017, amendment REL.0C (accepted 2026-10-14). The production MSIX carries its own .NET
runtime (self-contained); the Windows App Runtime stays a framework package that the Store keeps up
to date. **Windows Update and Microsoft Update do not patch a self-contained .NET runtime**: an
installed package keeps the runtime it was built with until we ship a new package. Servicing the
runtime is therefore a release obligation of this project.

**Controls.**

* **SDK pinned.** `global.json` pins one exact SDK (`10.0.402`, `rollForward: disable`,
  `allowPrerelease: false`). The SDK decides which runtime pack a self-contained build bundles
  (SDK 10.0.402 bundles `Microsoft.NETCore.App` 10.0.13; SDK 10.0.400 bundled 10.0.11), so a commit
  always builds with the same runtime. Every `actions/setup-dotnet` step in `ci.yml` and
  `release-build.yml` installs from `global-json-file: global.json`; none names a version of its own.
  `disable` rather than `latestPatch`: the runner image may already carry a newer SDK of the same
  band, and `latestPatch` would pick it and silently change the bundled runtime.
* **Runtime floor.** `release/min-dotnet-runtime.txt` holds the lowest runtime a package may bundle.
  `Assert-PackageRuntime.ps1` fails closed below it (CI package job, `release-build.yml`, and again in
  `store-submit.yml` with the **current** checkout's floor, so an older artifact that is still
  downloadable cannot be submitted once the floor has moved past it).
* **Build record.** Every packaged build writes what it is made of (see step 9 above), so "which
  runtime is in the package the Store has?" is answered from the artifact, not from memory.
* **The vulnerability scan does not cover the runtime.** `dotnet list package --vulnerable` reports
  NuGet package references; the runtime pack a self-contained build bundles is not one of them. The
  floor and the monthly review below are the control for the runtime.
* **Repository wiring** is itself checked on every PR: `Test-RuntimeServicing.ps1 -SelfTest` (SDK pin,
  `setup-dotnet` wiring, floor file, allowlist vs floor, build record placement).

**Process.**

* **Monthly:** .NET servicing releases ship monthly (normally on Patch Tuesday). Each month, read
  the .NET 10 release notes and decide whether to move. Target: a package with the new runtime
  submitted **within 7 days** of the regular release, when QA and distribution allow (the human
  decides; a Store submission stays a human action).
* **Critical CVE in the runtime:** evaluate **immediately**, not at the next monthly review.
* **Moving to a new runtime (one pull request):**
  1. Set `global.json` `version` to the SDK that bundles it (the release notes list SDK and runtime
     together).
  2. Raise `release/min-dotnet-runtime.txt` to that runtime, with a comment naming the release.
  3. Let the CI package job fail on the version-named runtime files; review the allowlist
     candidates, add the new `mscordaccore_amd64_amd64_<file version>.dll` entry (its `reason` names
     `Microsoft.NETCore.App <version>)`), prune the entries below the new floor.
  4. Green CI, review, merge, then the normal release path (version bump, tag, `release-build`,
     `store-submit`).
* **Local consequence:** with `rollForward: disable`, building this repository needs exactly the
  pinned SDK. On a development machine use the SDK installed machine-wide
  (`C:\Program Files\dotnet\dotnet.exe`, which has 10.0.402); an older user-scoped SDK (for example
  10.0.400 under `~/.dotnet`) now stops with "A compatible .NET SDK was not found". Install the new
  SDK on development machines in the same change that moves the pin.

## The publishing hold

`targetPublishMode` in the submission resource takes `Immediate`, `Manual` or
`SpecificDate`. `Manual` is the API spelling of *"Don't publish this submission until I
select Publish now"*.

Two independent places assert it is `Manual`: once on the JSON before it is sent, and once
on the JSON read back from the Store immediately before committing. Neither is overridable
from a workflow input. Turning automatic publishing on is a product decision and belongs to
a person changing it in Partner Center deliberately.

## Store metadata

```
release/store/
  en-US/whats-new.txt
  pt-BR/whats-new.txt
  pt-PT/whats-new.txt
```

One folder per Store listing language, matched case-insensitively against the listing keys
in the submission JSON. Rules the pipeline enforces:

* a folder with no `whats-new.txt` stops the run — no language ships with empty notes;
* notes longer than 1500 characters stop the run, rather than being silently truncated;
* a folder whose language has no listing in the submission stops the run — adding a
  language is a product decision;
* listings present in the submission but absent from `release/store/` are left untouched
  and reported.

Nothing else in any listing is written. Descriptions, features, screenshots, pricing,
markets, age ratings and visibility are never modified by these workflows.

**No credentials belong in these files.** Certification test credentials live in Partner
Center under *Additional Testing Info*, and stay there.

## Secrets

> **None in this repository since December 2026.** The Store secrets are environment secrets of the
> private commercial repository, where the Store workflows run. The environments of the same names in
> this repository are deleted by the owner, and the client secret is rotated then, so the old value is
> useless wherever it was. The table and the rotation steps below describe the secrets wherever the
> Store workflows run.

Stored as GitHub **environment** secrets on `microsoft-store` and
`microsoft-store-status`. Never in a repository, never printed.

> **`microsoft-store-status` is not a privilege boundary.** Both environments carry the same
> Entra application, and that application holds the Manager role in Partner Center — it can
> write. Only the *commands in `store-status.yml`* are read-only. Anyone who can edit that
> workflow, or add another workflow that joins the environment, holds a credential that
> could submit or publish. What actually constrains the credential is the branch/ref
> restriction on each environment and the required reviewer on `microsoft-store`.
>
> A genuinely read-only credential would need a second Entra application with a Partner
> Center role that cannot submit. Microsoft documents Manager as the role for this flow and
> does not document a weaker one that works, so that option is not available today.
>
> The settings that make these restrictions hold (protecting `main`, a reviewer on
> `microsoft-store-status`, CODEOWNERS enforcement) are human steps, described with read-only
> verification commands in [`operations/release-security-setup.md`](operations/release-security-setup.md).

| secret | what it is |
| --- | --- |
| `AZURE_AD_TENANT_ID` | the Microsoft Entra tenant associated with the Partner Center account |
| `AZURE_AD_APPLICATION_CLIENT_ID` | Application (client) ID of the Entra app registration |
| `AZURE_AD_APPLICATION_SECRET` | client secret for that registration |
| `SELLER_ID` | the publisher/seller ID from Partner Center account settings |

These four names are the ones Microsoft's own documentation uses.

### The identity behind them

| | |
| --- | --- |
| Entra tenant | `ServerAlyzer.onmicrosoft.com` — dedicated to this project, nothing else lives in it |
| Tenant ID | `483ae5df-a88a-4256-9c93-5b419c9e312f` |
| Application | **ServerAlyzer Store CI** |
| Client ID | `3539a75c-3fca-42be-af76-c472706d5e8c` |
| Partner Center role | Manager (Windows), and only that role |
| Reply URL | `https://pedroloyola.com` — mandatory in the Partner Center creation form; unused, because the runtime authenticates with client credentials and never performs an interactive redirect |

`SELLER_ID` comes from Partner Center → Account settings → **Legal info**.

## Rotating the client secret

Entra caps client secrets at 24 months and Microsoft recommends under 12; this one is
issued for **6 months**. Rotate it **before** it expires — an expired secret fails every
Store workflow at the `msstore reconfigure` step, and the error does not say "expired" in
an obvious way.

Overlap the old and new secret. Never revoke first:

1. **Create the new secret** in Entra → App registrations → ServerAlyzer Store CI →
   Certificates & secrets → New client secret. Description `GitHub Store CI <yyyy-mm>`,
   expiry 6 months. Copy the **Value**, not the Secret ID — they are different, and only
   the Value works. It is shown once.
2. **Update `AZURE_AD_APPLICATION_SECRET`** in *both* environments, `microsoft-store` and
   `microsoft-store-status`. Missing one leaves a workflow that fails later, in isolation,
   for no visible reason.
3. **Run `store-status.yml`** and confirm it authenticates and reports the real state. This
   is the proof the new secret works, and it writes nothing.
4. **Only then delete the old secret** in Entra.

Record the description and the expiry date. Never record the value — not in this
repository, not in an issue, not in a run log.

| description | created | expires |
| --- | --- | --- |
| `GitHub Store CI` | 2026-09-05 | **2027-03-04** |

## Running a release

Steps 3 to 8 run from the private commercial repository, on its own tag of the same version (see the
note at the top).

1. Land the version bump on `main`, together with `docs/release-notes-X.Y.Z.md` if a GitHub Release
   will be created (without it the Release step fails), and tag that commit (`vX.Y.Z`).
2. `release-build.yml` runs on the tag push. Record the **run id**, the package name and the
   SHA-256 from the run summary, and keep the build record (SDK, bundled .NET runtime, commit) with
   the release notes. No GitHub Release is created; if one is wanted, dispatch
   `release-build.yml` for the tag with `create_release: true` (it rebuilds and re-checks first).
3. Run `store-status.yml` and confirm the product is idle and on the publishing hold.
4. **Stage:** dispatch `store-submit.yml` with the tag, the run id **of the tag-push run**, the
   package version, the SHA-256, and `STAGE`. The provenance job runs first; approve the
   `microsoft-store` environment only after it is green. Record the **submission id** from the run
   summary. Nothing has gone to certification.
5. **Review the draft** by hand: *Staged release: the human procedure* below. Before the commit the
   Partner Center UI shows the draft as unchanged, with the previous package; check the staged file
   name in the read-back log of the stage run.
6. **Certification GO**, one of two ways (owner decision (ii)):
   - nothing was edited in the draft in Partner Center: dispatch `store-certify.yml` with the tag, the
     same run id, the package version, the submission id and `CERTIFY <version>`, and approve the
     environment after the provenance job is green;
   - the listing text or screenshots were edited in the draft in Partner Center: certify in the
     Partner Center UI (*Submit for certification*), and do **not** dispatch `store-certify` (an
     API-created submission changed in Partner Center can no longer be committed through the API).
     This route is a **HYPOTHESIS** until first seen live; never upload an MSIX by hand on it, and
     prove the package with `store-status` afterwards (step 5b, failure: R3c).
7. Watch with `store-status.yml`.
8. When it reports `CERTIFIED (awaiting manual Publish now)`, a person decides whether to
   press **Publish now** in Partner Center (**publication GO**). No workflow does this.

Three separate human decisions, each with its own action: stage (`STAGE` + environment approval),
certify (`CERTIFY <version>` + a second environment approval, or *Submit for certification* in Partner
Center after a manual edit), publish (Partner Center only).

## Staged release: the human procedure

> **Since December 2026** the `store-submit`, `store-certify` and `store-status` runs below are
> dispatched in the private commercial repository; the Partner Center steps are unchanged.
>
> **Changed by STORE-PIPE-1 (2026-11-09), owner decision (ii).** The REL.0E audit (2026-10-16)
> blocked steps 2-5 as written for two reasons. Both are now handled, but the API path has **not yet
> run end to end live** after the change; 1.1.9 is its first run.
>
> 1. Steps 3a/3b edit, in Partner Center, a draft that `store-submit` created through the submission
>    API. Microsoft documents: "If you use Partner Center to change a submission that you originally
>    created by using the API, you will no longer be able to change or commit that submission by
>    using the API. In some cases, the submission could be left in an error state where it cannot
>    proceed in the submission process. If this occurs, you must delete the submission and create a
>    new submission." (*Manage app submissions*, see Sources). **Decision (ii):** after any manual
>    edit in Partner Center, step 5 is *Submit for certification* in the Partner Center UI;
>    `store-certify` is used only when nobody edited the draft there.
> 2. Partner Center fills in the new package's `version` only when it processes the upload after the
>    commit. The SVA-9 STAGE run (42478961083), which stopped after its upload, confirmed only the
>    first half: the version is missing **before** the commit. That it is filled in after the commit
>    is documented and inferred, not yet observed (first live proof at 1.1.9). `store-submit` now
>    identifies the upload by file name, and `store-certify` proves the version after the commit
>    (see §2 *Before the commit* and §2b step 5).
>
> The **portal-only release** below stays available. It is the path when no API stage is wanted.

### Portal-only release (no API stage)

The fallback when no API stage is wanted, or when the API path fails (R3c). Before STORE-PIPE-1 it
was the only way a release could complete: the API path then failed closed (Vigil, independent check:
**High, process/availability**), with nothing published by mistake and no data exposed. That block is
handled above, but the API path is not yet proven live, so this path stays documented and ready.

Every Store change is made by a person in Partner Center; the API is never used on the draft.
`release-build` still builds and proves the package, and `store-status` stays read-only. What the
API path proved automatically (G4, the package bound to the tag-push run) is proven by hand in P2a.

| step | who | action | evidence |
| --- | --- | --- | --- |
| P1. Package | `release-build` (tag push) | Tag `vX.Y.Z` on the `main` commit; record the run id, package name `ServerAlyzer_<version>_x64_<sha7>.msix` and SHA-256 from the summary | run id, SHA-256, build record |
| P2a. Run provenance (manual G4) | person, local, read-only | See *P2a commands* below: the run is `.github/workflows/release-build.yml`, `event` **push**, `headBranch` **= the tag**, `headSha` **= the tag commit**, `status` completed, `conclusion` **success**, and the tag commit is reachable from `main`. Any mismatch: STOP, do not download | command output |
| P2b. Verify the download | person, local | `gh run download <run id> -n serveralyzer-msix-<version> -D <new empty folder>`; SHA-256 equals the summary and the `.sha256` file; `.build.json` commit equals the tag commit; rerun `Assert-PackageIdentity` (with `-ExpectedSha256`), `Assert-PackageRuntime`, `Assert-PackageResources`, `Assert-DistributionPrivacy` on it | gate logs |
| P2c. Freeze the file | person, local | Mark the verified `.msix` read-only (`Set-ItemProperty <file> -Name IsReadOnly -Value $true`) and record its SHA-256 in the evidence **before** the upload. Upload **that exact path** in P4, from a folder that holds no other package (never next to a local QA build) | SHA-256 + path |
| P3. Backup | person, read-only | Product idle (no draft, publishing hold `Manual`); **Export listings** (CSV) to private evidence | CSV + date |
| P4. Draft | person, Partner Center | *Update* the product (the draft is a copy of the last published submission); upload **the P2c file**, and only that file; check the version, architecture and identity Partner Center shows. Partner Center does not show the hash | screenshot |
| P5. Listing | person, in this draft | Steps 3a and 3b below (text, release notes from `whats-new.txt`, screenshots in order with captions); their note about step 5b concerns only the API path. Touch nothing else | — |
| P6. Verify | person, read-only | *Submission options*: **Publish manually** (the hold) still selected; all three languages present; **Export listings** of the draft and diff it against the repository text; then read the package back: either dispatch **`store-status`** with **`include_metadata: true`** (`gh workflow run store-status.yml -f include_metadata=true`; read-only `GET`) and read `ApplicationPackages[].FileName` in the redacted submission JSON of its log, or read it on the draft's *Packages* page in Partner Center. Without `include_metadata` the run prints only the package versions, not the file name. The live package must be `ServerAlyzer_<version>_x64_<sha7>.msix` (sha7 = the tag commit) and, if already filled in, `Version` `<version>`. The JSON dump redacts the upload SAS URL and other credential-like values, but the log is readable by anyone who can read the Actions logs of the repository that runs it: check it shows nothing else sensitive before relying on it. HYPOTHESIS until seen: `store-status` reads a portal-created draft without changing it (it only calls `apps get` and `submission get`) | draft CSV + diff, `store-status` run id |
| P7. Certify | person (**certification GO**) | *Submit to the Store* in Partner Center, with *Publish manually* still selected | date, submission id |
| P8. Publish | person (**publication GO**) | After certification: **Publish now** | — |

**P2a commands** (read-only; the same checks and the same script as the `provenance` job of
`store-submit.yml`; `R` is the repository, `TAG` the tag, `RUN` the run id):

```powershell
gh run view $RUN --json workflowName,event,headBranch,headSha,status,conclusion
$tagCommit = (git rev-parse "$TAG^{commit}").Trim()      # after git fetch --tags origin
git merge-base --is-ancestor $tagCommit origin/main; if ($LASTEXITCODE -ne 0) { throw 'tag commit not on main' }
# The full G4, as store-submit runs it, writing the evidence files:
gh api "repos/$R/actions/runs/$RUN" > run.json
gh api "repos/$R/git/ref/tags/$TAG" > tagref.json
# annotated tag: gh api "repos/$R/git/tags/<tagref object.sha>" > tagobject.json ; lightweight: '{}' > tagobject.json
$main = (gh api "repos/$R/git/ref/heads/main" --jq '.object.sha').Trim()
gh api "repos/$R/compare/$tagCommit...$main" --jq '{status: .status, ahead_by: .ahead_by, behind_by: .behind_by}' > compare.json
./tools/release/Assert-ReleaseRunProvenance.ps1 -RunPath run.json -TagRefPath tagref.json -TagObjectPath tagobject.json `
  -ComparePath compare.json -Repository $R -Tag $TAG -PackageVersion <version>
```

`gh run view` has no `path` field; the workflow file is proven by the script (`path` from the REST
run object). Expected: `workflowName` `Release build`, `event` `push`, `headBranch` = `$TAG`,
`headSha` = `$tagCommit`, `status` `completed`, `conclusion` `success`.

**Credentials and accounts on this path:**

* The `microsoft-store` / `microsoft-store-status` Entra application holds the **Manager** role (it
  can write). On the portal-only path it is used **only** by `store-status`, whose commands read.
  Prefer a credential with a read-only Partner Center role for `store-status` if Partner Center
  offers one (**NEEDS HUMAN**); otherwise keep the CLI version pinned and the publishing hold
  asserted.
* **NEEDS HUMAN:** the Partner Center account that performs P4-P8 has MFA enabled, and no other user
  or role can submit or publish for the product (review *Account settings → Users*).

Rollback is R1, R2, R4-R6 below (R3, R3b, R3c and R3d do not apply: they concern the API path). A package that reached customers cannot be
withdrawn by a lower version: the fix is a new release with a higher version.

For a release whose listing (text and/or screenshots) changes, or whenever the draft should be
reviewed before certification. The repository holds the content: text in
`release/store/<lang>/` (`description.md`, `short-description.txt`, `features.txt`,
`keywords.txt`, `whats-new.txt`, `screenshot-captions.txt`; `support.txt` is a fill-in sheet, and
its GATED privacy line is not filled until `PRIVACY.md` is rewritten), screenshots in
`release/store-screenshots/<lang>/NN-slug.png` with the caption of the matching `NN-slug` line.

**Rule while a draft exists:** do not run `store-submit` again (it refuses, because its upload
would delete the draft), and do not edit the product in Partner Center while a stage run is in
progress.

| step | who | action | idempotent? | evidence |
| --- | --- | --- | --- | --- |
| 1. Backup | person, read-only | **Before staging**, with the product idle: Partner Center → app → *Store listings* → **Export listings** (CSV of the published listing). Keep it in private evidence (`.boss/evidence/<release>/`), never in the public repository | yes (export only reads) | CSV + date |
| 2. Stage | workflow `store-submit` | Upload, release notes, read-back proof (see §2). The draft is `PendingCommit` | no: a second run **refuses** while the draft exists. To stage again: delete the draft (step R1), then rerun | run id, submission id |
| 3a. Text (only if the listing text changes) | person, in **this draft** | Per language, paste each field from `release/store/<lang>/` into the listing form (one feature per line, one keyword per line). Touch nothing else: not pricing/availability, properties, age ratings, packages or submission options. **Any edit here means step 5 is done in the Partner Center UI (5b), never by `store-certify`** | yes (setting the same value twice changes nothing) | — |
| 3b. Screenshots (only if they change) | person, in this draft | Per language: remove the old screenshots not on the list, upload `01…NN` **in order** with the caption of the matching `NN-slug` line. Count and compare names before uploading: Partner Center does not de-duplicate. **Any edit here means step 5 is 5b** | only if you compare first | — |
| 4. Verify | person, read-only | *Submission options*: **Publish manually** (the hold) still selected; all three languages present; **the draft's package file name in the read-back log of the `store-submit` run**: the `PendingUpload` line must be `ServerAlyzer_<version>_x64_<sha7>.msix` (sha7 = the tag commit); **Export listings** of the draft and diff it against the repository text; `store-status` reports `DRAFT (not submitted)`. Do **not** look for the new version on *Packages*: before the commit Partner Center has not processed the upload, so that page shows the draft as unchanged, with the previous package (see §2 *Before the commit*) | yes | read-back log, draft CSV + diff |
| 5a. Certify, draft not edited in Partner Center | workflow `store-certify` (**certification GO**) | Only if steps 3a and 3b were not done. `CERTIFY <version>` + submission id; the run re-proves the draft (id, `PendingCommit`, hold, visibility, pending upload by file name), commits it, waits for Partner Center to process it and proves the package version (§2b step 5). Check that the listing report in its log matches what you reviewed | yes: once committed, the draft is no longer `PendingCommit`, so a second run refuses | run id, state `CERTIFICATION IN PROGRESS` or `CERTIFIED` |
| 5b. Certify, draft edited in Partner Center | person (**certification GO**), Partner Center | **HYPOTHESIS until first seen live**: that Partner Center certifies, from its UI, a draft staged through the API, with the staged upload. After step 3a or 3b: *Submit for certification* in the Partner Center UI, with *Publish manually* still selected. Do **not** dispatch `store-certify`: an API-created submission changed in Partner Center can no longer be committed through the API. **Never upload an MSIX by hand on this path** (the staged upload is the file the stage run proved). Once processing is done, dispatch `store-status` (`include_metadata: true` (`include_metadata` writes the redacted submission JSON to the Actions log of the repository that runs it: check it shows nothing sensitive, see P6)) and check that the submission has the new package `ServerAlyzer_<version>_x64_<sha7>.msix` with version `<version>`. No new package, a package that is not `<version>`, or an error state: **R3c** (certified with the old package: **R3d**), and **never Publish now** | no (one submission) | date, submission id, `store-status` run id |
| 6. Publish | person (**publication GO**) | After certification: **Publish now** in Partner Center | — | — |

Alternative to 3a, **Import listings (CSV) into the draft**: start from the CSV exported for **this
draft** (so every column is explicit), replace only the columns that come from the repository, and
import with the PNG folder. HYPOTHESIS until confirmed in Partner Center on a draft: an import
overwrites the fields present and treats empty cells as "delete" (H-1), and screenshots referenced
in the CSV replace the language's set (H-2). Never import a CSV built from scratch.

### Rollback

| when | action (by a person) | effect |
| --- | --- | --- |
| R1. Before certification (steps 2–4) | Partner Center → the draft → **Delete** | Customers see no change. The next `store-submit` starts a new draft from the last published submission (old listing) |
| R2. The draft content is wrong, the package is fine | Fix it in the draft (or import the step-1 CSV into the draft), then repeat step 4 | Draft only |
| R3. `store-certify` refused before the commit | Nothing was committed. Read the reason (another draft id, status, hold, visibility, package); fix it in Partner Center or restage (R1 + step 2), then certify again. If the draft was edited in Partner Center, certify it in the UI (step 5b) | — |
| R3b. `store-certify` failed after the commit (wait timed out, `CommitFailed` / `PreProcessingFailed`, wrong package version) | The submission was committed and left as it is; the publishing hold still holds. `store-certify` cannot be rerun on it (it is no longer `PendingCommit`). **After a timeout**, first dispatch `store-status` (`include_metadata: true` (`include_metadata` writes the redacted submission JSON to the Actions log of the repository that runs it: check it shows nothing sensitive, see P6)): the submission may still progress; if it reaches certification with the package `ServerAlyzer_<version>_x64_<sha7>.msix` at version `<version>`, carry on from step 6. Otherwise (a failure status, another package or version, or no progress) **Cancel submission** (R4); after the cancel the product is idle again and a new `store-submit` (step 2) is allowed | Customers see no change |
| R3c. Step 5b did not take (`store-status` shows no new package, a package that is not `<version>`, or an error state) | **Never Publish now.** In certification: **Cancel submission** (R4); still a draft or in an error state: **Delete** it (R1). Then release through the *portal-only release* (P1-P8). Do not upload an MSIX into that submission by hand | Customers see no change; the hold still holds |
| R3d. Step 5b certified, waiting for Publish now, but `store-status` shows the old package (or no package at `<version>`): the new listing would ship with the previous package | **Never Publish now.** Cancel it (R5), then release through the *portal-only release* (P1-P8) | Customers see no change; the hold still holds |
| R4. Committed, in certification | **Cancel submission** in Partner Center | The published listing does not change |
| R5. Certified, waiting for Publish now | Do not publish; cancel it | Same, thanks to the publishing hold |
| R6. Already published | A listing-only submission that **imports the step-1 CSV** (plus the old screenshots if needed) | Restores the previous listing |

## Local checks

Everything the workflows rely on runs offline:

```powershell
./tools/release/Test-PackageVersionFloor.ps1   # synthetic floor and revision cases
./tools/release/Test-TagVersion.ps1            # synthetic tag/source coherence cases
./tools/release/Test-VersionGuardMutations.ps1 # remove checks; require suite failures; rerun originals
./tools/release/Test-ReleaseChecks.ps1          # package checks, 12 cases
./tools/release/Test-PackageRuntime.ps1         # .NET self-contained package runtime + runtime floor, 58 cases
./tools/release/Test-PackageTrace.ps1           # package build record, 17 cases
./tools/release/Test-RuntimeServicing.ps1 -SelfTest # SDK pin, setup-dotnet wiring, floor, allowlist vs floor, build record + CI identity/floor wiring, self-tests only via the runner and ending in `exit 0`, 29 mutations
./tools/release/Invoke-ReleaseSelfTests.ps1 -SelfTest # the runner catches a leaked exit code, a throw, a non-zero exit, 8 cases
./tools/release/Test-RepositoryPackageVersion.ps1 # csproj + both manifests declare one package version, 9 cases
./tools/release/Test-PackageResources.ps1       # en-US default + manifest strings in 3 languages (makepri stubbed), 23 cases
./tools/release/Test-DistributionPrivacy.ps1    # distribution privacy, 52 cases
./tools/release/Test-StoreSubmissionUpdate.ps1  # publishing hold + the real draft shape (pending upload by file name, STORE-PIPE-1), SAS URL never printed, SVA-9 regression, a Partner Center value never printed raw (no workflow command), 40 cases
./tools/release/Get-SubmissionState.ps1 -SelfTest        # status mapping, 18 cases
./tools/release/Assert-NoPendingSubmission.ps1 -SelfTest # in-flight guard through its default allowed statuses (pinned); status must be one string, a Partner Center status never printed raw (no workflow command), 25 cases
./tools/release/Assert-StagedSubmission.ps1 -SelfTest    # staged draft (P-1): PendingCommit, id, hold, visibility, one pending upload under the tag-bound file name, version optional before the commit (STORE-PIPE-1), each a single JSON string (never a one-element array); applicationPackages a JSON array; a non-string fileStatus refused; SVA-9 regression, 56 cases + 3 main-path cases (-ListingReport, step summary and output: no SAS, no workflow command)
./tools/release/Wait-CommittedSubmission.ps1 -SelfTest   # store-certify after the commit (STORE-PIPE-1): bounded wait through CommitStarted/PreProcessing, end state, re-read, package Uploaded as the expected version, the hold re-asserted, Release as a processed status, SAS URL never printed, no workflow command, 45 cases
./tools/release/Test-StoreStageCertify.ps1                # weaken each staged-draft / in-flight / post-commit check in a copy; the named case must fail, 42 mutations
./tools/release/Test-ReleaseRunProvenance.ps1             # release run provenance (G4), 40 cases
./tools/release/Test-ManualPublishMode.ps1                # publishing hold in store-status (G6), 20 cases
./tools/release/Test-HardeningMutations.ps1               # weaken each G4/G6 check and the pin/wiring/ST-0 guards; require detection, 40 mutations
./tools/release/Test-WorkflowRunInterpolation.ps1 -SelfTest # no inputs/steps/needs/event in run blocks (release-build, and each Store workflow where it exists)
./tools/release/Test-WorkflowActionPins.ps1 -SelfTest     # actions pinned by full SHA (G8; release-build, and each Store workflow where it exists)
./tools/release/Test-ReleaseWorkflowShape.ps1 -SelfTest   # G2 release wiring + ST-0 no Store access from any workflow or local action here, 42 mutations
./tools/release/Install-MsStoreCli.ps1 -SelfTest          # pinned Store CLI: pin shape, hash/size before extraction on one held private copy (swap cases), signer + issuer, product version, PATH, 35 cases
```

CI runs the version, provenance, publishing-hold, submission-update, in-flight, staged-draft, interpolation,
pinning and wiring suites on every pull request (job *Release build + vulnerability scan*), not only on release day.

**A self-test passes only if it exits 0.** The workflows never call a `Test-*.ps1` directly: they hand
the list to `Invoke-ReleaseSelfTests.ps1`, which runs each one in its own `pwsh`, wrapped exactly like an
Actions step (`$ErrorActionPreference = 'stop'`, then `exit $LASTEXITCODE`), and fails on any exit code
other than 0. A suite that prints its success line but leaks `$LASTEXITCODE` from a stub or native
command (PR #53 B-1, `Test-PackageResources.ps1`) is named and fails the run, instead of failing a release
build on tag day. Every self-test also ends with an explicit `exit 0`. `Test-RuntimeServicing.ps1` (S7)
enforces both.

## Sources

* [Microsoft Store Developer CLI (MSIX) — overview](https://learn.microsoft.com/en-us/windows/apps/publish/msstore-dev-cli/overview)
* [Microsoft Store Developer CLI — commands](https://learn.microsoft.com/en-us/windows/apps/publish/msstore-dev-cli/commands)
* [Publish app updates to Microsoft Store with GitHub Actions](https://learn.microsoft.com/en-us/windows/apps/publish/msstore-dev-cli/github-actions)
* [Manage app submissions (submission resource, `targetPublishMode`, status values)](https://learn.microsoft.com/en-us/windows/uwp/monetize/manage-app-submissions)
* [Add and manage app credentials in Microsoft Entra ID](https://learn.microsoft.com/en-us/entra/identity-platform/how-to-add-credentials)
* [microsoft/microsoft-store-apppublisher](https://github.com/microsoft/microsoft-store-apppublisher) (no longer used; read at `cc9910a`: `version` defaults to `latest`, no checksum)
* [microsoft/msstore-cli releases](https://github.com/microsoft/msstore-cli/releases) · [v0.4.3](https://github.com/microsoft/msstore-cli/releases/tag/v0.4.3)
* [GitHub REST — workflow runs (`path`, `event`, `head_branch`, `head_sha`, `conclusion`)](https://docs.github.com/en/rest/actions/workflow-runs#get-a-workflow-run)
* [GitHub REST — git references and tag objects](https://docs.github.com/en/rest/git/refs) · [tags](https://docs.github.com/en/rest/git/tags)
* [GitHub — security hardening for GitHub Actions (pinning to a full-length commit SHA, untrusted input)](https://docs.github.com/en/actions/security-for-github-actions/security-guides/security-hardening-for-github-actions)
* [global.json overview (`version`, `rollForward`, `allowPrerelease`)](https://learn.microsoft.com/en-us/dotnet/core/tools/global-json)
* [actions/setup-dotnet — `global-json-file`](https://github.com/actions/setup-dotnet)
* [.NET release notes (SDK and runtime per servicing release)](https://github.com/dotnet/core/tree/main/release-notes) · [.NET support policy](https://dotnet.microsoft.com/platform/support/policy/dotnet-core)
* [.NET SDK MSBuild properties — `ContinuousIntegrationBuild`](https://learn.microsoft.com/en-us/dotnet/core/project-sdk/msbuild-props#continuousintegrationbuild)
* [C# compiler options — `Deterministic`, `PathMap`](https://learn.microsoft.com/en-us/dotnet/csharp/language-reference/compiler-options/code-generation)
* [dotnet/sourcelink — deterministic builds and `ContinuousIntegrationBuild`](https://github.com/dotnet/sourcelink/blob/main/docs/README.md)
* [PE/COFF debug directory entries (CodeView, embedded portable PDB)](https://github.com/dotnet/runtime/blob/main/src/libraries/System.Reflection.Metadata/specs/PE-COFF.md)
* [Portable PDB metadata (Document table, Source Link record)](https://github.com/dotnet/runtime/blob/main/src/libraries/System.Reflection.Metadata/specs/PortablePdb-Metadata.md)
