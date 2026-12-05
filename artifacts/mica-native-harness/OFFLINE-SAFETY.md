# QA runner authorization and offline status — 2026-10-12

The original harness was copied from the main workspace. The historical 2026-10-11 note required a new explicit instruction before a visible run. The user has now explicitly authorized completing native device validation, and asked for a noninteractive CLI runner. That historical instruction is satisfied. No new confirmation prompt is needed for the main agent's authorized run.

This worker has not installed, registered, launched, activated, closed, or captured any GUI. Device execution remains coordinated by the main agent to prevent competing desktop operations.

- build-harness.ps1 builds only this isolated QA project; default Current, pinned 51a63f5.
- prepare-layout.ps1 extracts and audits the unsigned independent QA package; no registration/activation.
- run-isolated-qa.ps1 defaults to NO ACTION. Explicit -Run launches a single QA variant; optional -RegisterQa registers only its audited developer layout, using ForceUpdateFromAnyVersion for QA updates. There is no ShouldContinue/Read-Host confirmation.
- start-single-window.ps1 defaults to NO ACTION. Explicit -Launch requires a fresh registered QA binary/resources hash and refuses any already-running harness process before activation.
- The app uses one initial Activate call, one view/Frame, no view switching, no focus retries and no production-client invocation. It autoruns from arguments, preserves the window by default, and persists result/stage data.
- -WaitForResult polls only QA LocalState data and never retries activation or kills processes. -ExitAfterRun is explicit opt-in for sequential baseline/current runs.
- Screenshots remain opt-in and occur after evidence; XAML bitmaps do not establish desktop HostBackdrop pixels. Ownership/DP checks and package memory are native; managed weak-reference probes do not prove GPU/COM release.

Default 100 cycles and optional visual transitions are documented in README.md. Baseline is diagnostic, not expected to satisfy current ownership gates. Offline algorithm/fixture tests and successful UWP package generation are not live device acceptance.
