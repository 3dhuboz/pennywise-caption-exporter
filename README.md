# Pennywise Photo Caption Exporter

A Windows utility for collecting titles and captions from selected albums in the primary iCloud photo library into one ZIP for email. No photo downloads, cloud edits or automatic sending.

**Development status:** the release package has passed the 30-check native acceptance suite on Windows 11 Enterprise LTSC, including a repeat under a fresh non-administrator account. Live Apple sign-in and account-specific captions still require client-side verification.

The wrapper uses the pinned icloudpd 1.35.0 release. Apple sign-in stays on the user's computer. See [instructions and privacy details](exporter/READ-ME.txt). Shared Albums comments are not supported.

## Validation

The manual Windows workflow compiles the utility, tests the exact extracted package and verifies the bundled upstream executable hash. Artifacts are published only after successful checks. Tests use synthetic text in the upstream metadata schema; no customer files or account details belong in this repository. Live Apple sign-in and account-specific caption coverage require client-side verification.
