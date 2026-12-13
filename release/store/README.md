# Store listing metadata

One folder per Microsoft Store listing language. Each holds the **What's new in this
version** text for the release currently being prepared.

```
release/store/
  en-US/whats-new.txt
  pt-BR/whats-new.txt
  pt-PT/whats-new.txt
```

The folder name is matched case-insensitively against the listing keys in the submission
JSON (`en-us`, `pt-br`, `pt-pt`).

## Rules

* Plain text. The Store field renders no Markdown, so no `**bold**`, no headings, no lists
  built from `-`. Write paragraphs separated by blank lines.
* 1500 characters maximum, enforced by the pipeline before anything is sent.
* Every folder here must contain a non-empty `whats-new.txt`. A missing or empty file stops
  the release rather than shipping a language with blank notes.
* Each language is written for its own audience: `pt-PT` and `pt-BR` are not the same text.
* Update these files as part of the version bump, in the same commit, so the notes are
  reviewable in the pull request rather than typed into a web form at release time.

## Website changelog

The version PR also adds `docs/site-changelog/<version>.json`: the same change for the changelog on
serveralyzer.com, in en, pt-PT, pt-BR and es (format in `docs/site-changelog/README.md`). The website
publishes it, and moves to the new version, once the Store offers that version.

## What must never go in here

* Credentials of any kind. Certification test credentials belong in Partner Center under
  *Additional Testing Info* and stay there.
* Internal QA detail, defect IDs, agent or reviewer names, or anything from `.boss/`.
* Anything about unreleased plans.

These files are read by `tools/release/Update-StoreSubmission.ps1` and end up on the public
Store listing.

## Current contents

Notes for **1.1.24** (package 1.1.24.0, tag `v1.1.24`). The Store is live at 1.1.21, so these notes cover only
what changes for someone coming from 1.1.21: the privacy policy's new section on AI clients installed on the device
(from 1.1.22), the `serveralyzer-mcp` command in the app package, which has no use yet in this version, gives no
access to the user's data and sends nothing (from 1.1.22), and internal changes to how
remote commands are run (1.1.23: groundwork for actions on a server that you start yourself with a click, which this
build does not register, and each remote command typed as a read or an action). 1.1.24 itself changes no app code.
The existing screens do not change. The load average, the 1-minute load in the local history and the module pages
(1.1.12, 1.1.13) and the light theme fills (1.1.21) are already in the Store and are not repeated here. Do not
suggest that an AI client can be connected in this version. The notes do not describe the command's output.

Known issues that are **not** fixed in 1.1.24 (large text size, switching between two high contrast
themes) are listed in `docs/release/1.1.24-known-issues.md`. Do not describe them as fixed here.
