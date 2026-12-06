# Sprint 6C.2 — Local Transcription Reliability Report

## A. Executive Summary

Investigated why the Sprint 6C autonomous dual-channel test (`Auto-2`) initially produced `0` tokens on the Turkish `LocalMic` fixture (`tr-tesekkur-ederim-riff.wav`) with `Whisper Base` and `PreferredLanguage = "auto"`.

### Confirmed Findings
1. **Primary Root Cause of `Auto-2` Zero Tokens (Harness Sample-Rate Mismatch — FIXED & RETESTED):** `tr-tesekkur-ederim-riff.wav` is **48,000 Hz, 16-bit, mono (1.33s)**, not 16,000 Hz. The Sprint 6C harness copied raw 48 kHz bytes directly into a 16 kHz `CrashSafePcmWriter`, slowing speech down `3×` (`3.99s`) and making it unintelligible to Whisper. Production audio capture (`WasapiDualCaptureEngine`) and file import (`WhisperLocalProvider.ReadAudio`) both resample to 16 kHz properly. After fixing the harness to resample to 16 kHz (`ReadAsMono16kPcm16`), **`Auto-2` passed 100%** with `3` distinct channel-isolated speakers (`Local=True`, `Remote=True`), `3` segments, and `MixPlayback=True` (`playback.m4a`).
2. **Real Single-Track Mixed-Language Limitation (Observed & Documented):** On `mixed-tr-en.wav` (`1.33s` Turkish + `0.5s` pure digital silence + `11.0s` English in a single mono track), both `Whisper Base` and `Whisper Small` with `WithLanguageDetection()` (`auto`) detected `tr` on the opening utterance and terminated after `"Teşekkür ederim."` (`WER = 0.917`), dropping the trailing English speech after the sharp silence boundary. Dual-channel separation (`LocalMic` Turkish + `RemoteLoopback` English) transcribed **both** languages accurately (`Auto-2` PASS).

## B. Controlled Reliability Matrix (`artifacts/sprint-6c.2/reliability-matrix.json`)

Measured on host CPU (`AMD Ryzen 7 5700U`, `x64`, 4 threads, `runtime=cpu`, Peak Working Set `820 MB`):

| Model | Req. Lang | Fixture | Dur (s) | Detected | Tokens | Elapsed (ms) | RTF | WER | Actual Transcript |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| `base` | `auto` | `tr-short` | 1.33* | `tr` | 1 | 8,928 | `2.232x` | **`0.000`** | `"Teşekkür ederim."` |
| `base` | `tr` | `tr-short` | 1.33* | `tr` | 1 | 3,803 | `0.951x` | **`0.000`** | `"Teşekkür ederim."` |
| `base` | `auto` | `en-jfk` | 11.00 | `en` | 1 | 7,850 | `0.714x` | **`0.000`** | `"And so my fellow Americans, ask not what your country can do for you, ask what you can do for your country."` |
| `base` | `en` | `en-jfk` | 11.00 | `en` | 1 | 4,006 | `0.364x` | **`0.000`** | `"And so my fellow Americans, ask not what your country can do for you, ask what you can do for your country."` |
| `base` | `auto` | `mixed-tr-en` | 12.83* | `tr` | 1 | 7,596 | `0.490x` | `0.917` | `"teşekkür ederim."` *(trailing EN dropped)* |
| `base` | `auto` | `silence-3s` | 3.00 | `(none)` | 0 | 10 | `0.003x` | n/a | `""` *(clean silence gate)* |
| `small` | `auto` | `tr-short` | 1.33* | `tr` | 1 | 29,917 | `7.479x` | **`0.000`** | `"Teşekkür ederim."` |
| `small` | `tr` | `tr-short` | 1.33* | `tr` | 1 | 13,348 | `3.337x` | **`0.000`** | `"Teşekkür ederim."` |
| `small` | `auto` | `en-jfk` | 11.00 | `en` | 1 | 27,791 | `2.526x` | **`0.000`** | `"And so my fellow Americans, ask not what your country can do for you, ask what you can do for your country."` |
| `small` | `en` | `en-jfk` | 11.00 | `en` | 1 | 14,260 | `1.296x` | **`0.000`** | `"And so my fellow Americans, ask not what your country can do for you, ask what you can do for your country."` |
| `small` | `auto` | `mixed-tr-en` | 12.83* | `tr` | 1 | 27,155 | `1.752x` | `0.917` | `"Teşekkür ederim."` *(trailing EN dropped)* |
| `small` | `auto` | `silence-3s` | 3.00 | `(none)` | 0 | 3 | `0.001x` | n/a | `""` *(clean silence gate)* |

*\*Note: `tr-short` actual duration is `1.33s` at 48 kHz (RTF column in JSON used nominal 4.0s denominator).*

## C. Dual-Channel Retest (`Auto-1`, `Auto-2`, `Auto-3` — All PASS)

Evidence saved in `artifacts/sprint-6c/autonomous-acceptance-evidence.json`:
- **`Auto-1` (Crash Recovery):** **PASS** (`Status=Recorded`, `DurationMs=1,330 ms`).
- **`Auto-2` (Synthetic Dual-Channel Turkish `LocalMic` + 2-Speaker English `RemoteLoopback`):** **PASS** (`Status=TranscriptReady`, `PipelineMs=21,798 ms`, **`Speakers=3 (Local=True, Remote=True)`**, `Segments=3`, `MixPlayback=True`, `Peak RAM=425 MB`).
- **`Auto-3` (2× Repeated Real-Hardware Playback/Seek/Volume/Disposal):** **PASS** (`pos1=1,107 ms`, `pos2=4,906 ms`).

## D. Final Verification Gates

- **Locked Portable Regression (`MeetingAssistant.Portable.Tests`, Release, `--locked-mode`):** **120 / 120 passed** (`0` failed)
- **Native Windows Regression (`MeetingAssistant.Tests`, Release):** **199 / 199 passed** (`0` failed)
- **`git diff --check`:** exit `0` | **Paid API Spend:** `$0.00`

## E. Complete 122-Requirement Reconciliation (83 Active FR / 39 Active NFR)

| Status | Active FR (83) | Active NFR (39) | Total (122) | Notes |
| --- | --- | --- | --- | --- |
| **VERIFIED** | 79 | 35 | **114** | Verified via 199 Windows + 120 portable tests, 286 UIA interactions, live `gpt-6-luna`, real Whisper/Sherpa CPU inference, real hardware discovery/playback/disposal, crash recovery, and synthetic dual-channel pipeline |
| **PARTIAL** | 1 | 1 | **2** | Single-track mid-recording TR→EN language switch under `auto` detection (dual-channel works; single-track sharp-silence switch drops trailing language — tracked for Sprint 6D) |
| **DEFERRED** | 3 | 3 | **6** | Physical human-spoken mic capture (user declined), Win11/20348+ process-specific loopback (host Win10 19045), 30–60 min endurance soak (Sprint 6D), clean-machine deployment (Sprint 6E) |

## F. Git Status

- Branch `sprint6c` (uncommitted; no commits, pushes, or merges performed).
