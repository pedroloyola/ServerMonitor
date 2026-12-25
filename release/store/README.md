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

Notes for **1.1.27** (package 1.1.27.0, tag `v1.1.27`). The Store is live at 1.1.25 (1.1.26 did not reach it), so these notes cover only
what changes for someone coming from 1.1.25: the real disk usage on Macs, the alert for a server that is already
offline or critical at startup, the history deleted with a removed server, Settings with a large text size, the
third-party licences dialog, and the matching privacy policy changes. Do not suggest that an AI client can be
connected in this version.

The text size crash fixed in 1.1.27 was only in 1.1.26, so the Store notes do not mention it.

Known issues that are **not** fixed in 1.1.27 (large text size, switching between two high
contrast themes) are listed in `docs/release/1.1.27-known-issues.md`. Do not describe them as fixed here.
