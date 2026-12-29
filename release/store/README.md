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

Notes for **1.1.30** (package 1.1.30.0, tag `v1.1.30`). The Store is live at 1.1.27 (1.1.28 and 1.1.29 did not reach it), so these notes cover only
what changes for someone coming from 1.1.27: the screens outside Settings with a large text size, line heights
after the text size changes while the app is open, and the widget after an unexpected close. Do not suggest that
an AI client can be connected in this version.

1.1.30 changes only History since 1.1.29: with a large text size in a narrow window, the range buttons and the date
no longer lose their last letters. No Store version had that problem, since History first followed a large text size
in 1.1.28, so the Store notes do not mention it. These are the 1.1.28 notes with the new version number.

Known issues that are **not** fixed in 1.1.30 (texts that still end with an ellipsis or are cut off at a large
text size, the History fix not yet checked on a real Windows screen, switching between two high contrast themes)
are listed in `docs/release/1.1.30-known-issues.md`. Do not
describe them as fixed here.
