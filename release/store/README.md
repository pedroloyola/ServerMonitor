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

Notes for **1.1.31** (package 1.1.31.0, tag `v1.1.31`). These notes assume the Store is live at 1.1.30 when 1.1.31
is submitted, so they cover only what changes for someone coming from 1.1.30: with a large text size in the
narrowest window, texts on the server page, in the server editor and in the history buttons in Settings stay inside
the page; the overview's searching line wraps; the newest server list is kept when reads end out of order; and the
containers and services of a removed server no longer come back, except in one very rare case. Check the Store
catalogue before submitting: if 1.1.30 is not live there, these notes must also cover the 1.1.30 History fix. Do
not suggest that an AI client can be connected in this version.

Known issues that are **not** fixed in 1.1.31 (texts that still end with an ellipsis or are cut off at a large
text size, the large text fixes not yet seen on a real Windows screen, switching between two high contrast themes)
are listed in `docs/release/1.1.31-known-issues.md`. Do not
describe them as fixed here.
