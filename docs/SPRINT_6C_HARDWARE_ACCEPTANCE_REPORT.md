# Sprint 6C — Real Hardware & Autonomous Audio Acceptance Report

## A. Executive Summary

Completed all independently executable hardware and synthetic audio acceptance tests on branch `sprint6c` (`Windows 10 Build 19045`, isolated `artifacts/sprint-6c/qa-data`) without requiring human speech, without activating the microphone, and without performing unauthorized system-wide audio capture.

Sprint 6C discovered and fixed a **HIGH-severity AB-BA deadlock in `AudioPlaybackService`** (`Stop` / `Load` / `Dispose`), improved Windows 10 capture mode defaults (`MicOnly` when process-specific loopback is unsupported), verified real-hardware playback/seek/volume/disposal across repeated sessions, verified crash-safe PCM recovery, and passed all **199 / 199** Windows and **120 / 120** locked portable regression tests.

## B. Acceptance Matrix (Hardware vs. Synthetic vs. Deferred)

| Test | Verification Mode | Status | Measured Evidence |
| --- | --- | --- | --- |
| **WASAPI Capture Device Discovery** | Real Hardware | **PASS** | `Mikrofon (Realtek(R) Audio) (Varsayılan)` (`Default=True`) |
| **Process-Specific Loopback OS Guard (Win10 19045)** | Real Hardware / OS | **PASS** | Cleanly refused without silent fallback (`Windows 11 / Win10 Build 20348+ gereklidir.`) |
| **Real-Hardware Audible Playback, Seek, Volume & Disposal** | Real Hardware | **PASS** | `remote.m4a` (`pos1=1,384 ms`, seek `5,000 ms` → `pos2=6,205 ms`, `vol=0.15→0.10`) + 2× repeated sessions on mixed `playback.m4a` (`pos1=1,096 ms`, `pos2=4,917 ms`) |
| **Interrupted Recording Crash Recovery (`Auto-1`)** | Synthetic PCM Fixture | **PASS** | `local.pcm` + `local.meta.json` recovered via `JobOrchestrator.RecoverPendingJobsAsync` → `Status=Recorded`, `DurationMs=3,992 ms` |
| **Dual-Channel Encoding, Mixing, Whisper & Sherpa-ONNX (`Auto-2`)** | Synthetic / Licensed Fixtures | **PARTIAL / OBSERVED** | `Status=TranscriptReady`, `PipelineMs=20,941 ms`, `MixPlayback=True` (`playback.m4a`), `Peak RAM=420 MB`, `RemoteLoopback` 2-speaker diarization succeeded (`Speakers=2`, `Segments=2`); `LocalMic` 4s Turkish clip with `PreferredLanguage="auto"` on `Whisper Base` emitted 0 tokens (observed language-auto sensitivity on very short clip) |
| **Live Human-Spoken Microphone Capture** | Real Hardware (Human) | **DEFERRED** | User declined spoken microphone testing; microphone not activated |
| **Process-Specific Application Loopback Capture** | Real Hardware (Win11 / 20348+) | **DEFERRED** | Host OS is `Windows 10 Build 19045` (`< 20348`); system-wide fallback is never classified as process-specific capture |

## C. Defects Fixed & Retested

- **`DEFECT-HW-01` (HIGH — FIXED & RETESTED):** `AudioPlaybackService.Stop()`, `Load()`, and `Dispose()` deadlocked with NAudio's `WasapiOut.Stop()` joining its playback thread while `_lock` was held (`OnPlaybackStopped` blocked on `_lock`). Fixed by detaching resources under `_lock` and calling `Stop()`/`Dispose()` outside `_lock`; added `Volume` property and threaded deadlock regression test `StopAndDispose_DoNotDeadlockWhenOutputJoinsPlaybackThreadFiringPlaybackStopped` in `PlaybackTests.cs`. Retested on real hardware across 3 playback runs (0 hangs).
- **`DEFECT-HW-02` (MEDIUM — FIXED):** Exposed `WasapiDualCaptureEngine.IsProcessLoopbackSupported` and defaulted `MainViewModel.SelectedCaptureMode` to `CaptureMode.MicOnly` on Windows 10 `< Build 20348`, never silently falling back to system-wide capture.

## D. Final Automated Verification Gates

- **Locked Portable Regression (`MeetingAssistant.Portable.Tests`, Release, `--locked-mode`):** **120 / 120 passed** (`0` failed)
- **Native Windows Regression (`MeetingAssistant.Tests`, Release):** **199 / 199 passed** (`0` failed)
- **`git diff --check`:** exit `0`
- **Paid OpenAI API Requests:** `0` (`$0.00` spend)

## E. Updated Active FR / NFR Accounting (83 FR / 39 NFR)

| Status | Active FR (83) | Active NFR (39) | Notes |
| --- | --- | --- | --- |
| **VERIFIED** | 80 | 36 | Automated + UIA + live `gpt-6-luna` + real hardware discovery/playback/disposal + crash recovery |
| **DEFERRED (Human / OS / Soak)** | 3 | 3 | Human-spoken live mic capture (user declined), Win11/20348+ process-specific loopback (host Win10 19045), 30–60 min endurance soak (Sprint 6D) |

## F. Evidence Artifacts & Git Status

- Evidence: `artifacts/sprint-6c/phase1-playback-recovery-evidence.json`, `artifacts/sprint-6c/autonomous-acceptance-evidence.json`
- Branch: `sprint6c` (uncommitted; no commits, pushes, or merges performed).
