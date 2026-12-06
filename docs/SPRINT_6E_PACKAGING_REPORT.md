# Sprint 6E — Windows Packaging & Deployment Report

## A. Executive Summary & Readiness Verdict

**Verdict: GO FOR SPRINT 6F FINAL DELIVERY (Windows x64 Installer Compiled, Verified via Isolated Install/Upgrade/Uninstall, `8.85 MB`, `0` Secrets Bundled, `200/200` Windows + `120/120` Portable Tests Passed)**

Sprint 6E audited and optimized audio buffer LOH allocations in `WhisperLocalProvider` and `SherpaOnnxDiarizer`, authored and compiled a bilingual (Turkish & English) Windows `x64` Inno Setup 6 installer (`MeetingAssistant-Setup-1.0.0-win-x64.exe`), verified isolated silent installation, upgrade, and clean uninstallation, updated `README.md` and `README.tr.md`, and passed all Release verification gates.

## B. Targeted Resource Management Audit

- **Root Cause of Post-Endurance Working Set Retention (`516 MB` after 30m, `1,144 MB` after 60m):**
  1. **Intentional Model Caching:** `WhisperLocalProvider._factory` intentionally caches the loaded native `ggml-base.bin` model (~200 MB) across transcriptions and releases it deterministically in `Dispose()`.
  2. **LOH Doubling Fragmentation (FIXED):** Both `WhisperLocalProvider.ReadAudio` (`new List<float>()`) and `SherpaOnnxDiarizer.LoadMono16kFloatSamples` (`new List<float>(RequiredSampleRate * 16)`) grew via repeated `2×` Large Object Heap reallocations on 30–60 minute audio (`~57.6M` floats = `230 MB` per array), leaving fragmented LOH segments committed in working set.
  3. **Fix:** Pre-allocated `List<float>` initial capacity directly from `reader.TotalTime` in both `WhisperLocalProvider.cs` and `SherpaOnnxDiarizer.cs`, eliminating intermediate LOH reallocations while preserving deterministic `Dispose()` of all native resources.

## C. Windows `x64` Installer Artifact (`installer/MeetingAssistant.iss`)

- **Compiler:** Inno Setup `6.7.3` (`ISCC.exe`, LZMA2 ultra64)
- **Artifact Path:** `artifacts/sprint-6e/MeetingAssistant-Setup-1.0.0-win-x64.exe`
- **Size:** **`8.85 MB`** (`9,280,697` bytes)
- **SHA-256:** `4341133a811db43a024be8dcf4e318861522026ad2a29d7b538dbad1817ffddc`
- **Included Features:**
  - Bilingual Turkish (`Turkish.isl`) and English (`Default.isl`) wizard.
  - Existing application branding (`src/MeetingAssistant.Wpf/Assets/Branding/app.ico`), version info (`1.0.0`), Start Menu shortcut, optional Desktop shortcut.
  - `ArchitecturesAllowed=x64compatible`, `MinVersion=10.0.19041`, `PrivilegesRequired=lowest` (per-user install without UAC disruption).
  - Prerequisite registry checks for **Visual C++ 2015–2022 Redistributable (x64)** and **.NET 10 Desktop Runtime (x64)** with localized Turkish/English prompts.
  - Excludes `.env`, `*.db*`, `*.dpapi`, model weights, and non-`win-x64` runtimes; preserves `%LOCALAPPDATA%\MeetingAssistant` on upgrade and uninstall.

## D. Isolated Deployment Verification

- **Silent Install (`/VERYSILENT /NOICONS /DIR=artifacts/sprint-6e/isolated-install-test`):** Exit code **`0`**; `MeetingAssistant.Wpf.exe` present (`True`), `unins000.exe` present (`True`), `.env` present (**`False`**).
- **Silent Upgrade (re-install over existing directory):** Exit code **`0`**.
- **Silent Uninstall (`unins000.exe /VERYSILENT`):** Exit code **`0`**; `MeetingAssistant.Wpf.exe` removed (`True`); user `%LOCALAPPDATA%\MeetingAssistant` preserved.

## E. Final Verification Gates

- **Release `win-x64` Publish (`artifacts/sprint-6e/publish`):** **28.41 MB** (`38` files), **`0` non-`win-x64` files**, **`.env in publish: False`**
- **Locked Portable Regression (`MeetingAssistant.Portable.Tests`, `--locked-mode`):** **120 / 120 passed** (`0` failed)
- **Native Windows Regression (`MeetingAssistant.Tests`):** **200 / 200 passed** (`0` failed)
- **Localization Parity:** **399 / 399** matching `tr-TR` / `en-US` keys (`0` diff)
- **`git diff --check`:** exit `0` | **Paid API Spend:** `$0.00`

## F. Remaining Limitations & 122-Requirement Accounting

- **Unsigned Installer:** `MeetingAssistant-Setup-1.0.0-win-x64.exe` is unsigned (no Authenticode certificate); Windows SmartScreen may warn on untrusted machines.
- **Clean-Machine Acceptance:** Isolated install/upgrade/uninstall was verified on the development host (not a separate clean VM/machine).
- **122 Active Requirements (83 FR / 39 NFR):** **119 VERIFIED** (`82` FR / `37` NFR — packaging & installer verified), **3 DEFERRED** (`1` FR / `2` NFR — physical human-spoken mic capture, Win11/20348+ process-specific loopback, separate clean-machine VM acceptance).

## G. Git Status

- Branch `sprint6c` (uncommitted; no commits, pushes, merges, or Sprint 6F work performed).
