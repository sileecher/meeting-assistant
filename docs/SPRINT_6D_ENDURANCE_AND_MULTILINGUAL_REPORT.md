# Sprint 6D — Multilingual Reliability, Endurance & Performance Report

## A. Executive Summary & Readiness Verdict

**Release Readiness Verdict: GO FOR SPRINT 6E PACKAGING (Mixed-Language Switching Fixed to `WER = 0.000`; Full 30-Min & 60-Min CPU Endurance Verified; `200/200` Windows + `120/120` Portable Tests Passed)**

Sprint 6D resolved the single-track mixed-language switching limitation in `WhisperLocalProvider.cs` using zero-dependency RMS silence region segmentation (`SplitSpeechRegions`) for automatic language mode (`options.Language == "auto"`), dropping `mixed-tr-en.wav` WER from **`0.917` to `0.000`** across both `Whisper Base` and `Whisper Small`, and executed full **30-minute** (`1,800s`) and **60-minute** (`3,600s`) synthetic endurance runs through the real production `WhisperLocalProvider` + `SherpaOnnxDiarizer` + `SpeakerDiarizationAligner` + `TranscriptPostProcessor` + `SqliteMeetingRepository` + `ReportExporter` pipeline on CPU.

## B. Mixed-Language Transcription Fix & Measured WER (`artifacts/sprint-6d/mixed-language-results.json`)

- **Fix (`src/MeetingAssistant.Core/Providers/WhisperLocalProvider.cs`):** Added `SplitSpeechRegions(float[] samples, int sampleRate = 16000)` (20 ms RMS frames, `>= 400 ms` silence split, `150 ms` edge padding, `28s` maximum region cap) invoked ONLY when `options.Language == "auto"`. Each speech region runs fresh per-region language detection with exact millisecond timestamp offsets. Explicit `tr` and `en` modes retain single-pass zero-overhead execution.
- **Measured Results (Host CPU, 4 threads, `Peak RAM = 819 MB`):**

| Model | Case | Dur (s) | Tokens | Detected Langs | Monotonic | Elapsed (ms) | RTF | WER |
| --- | --- | --- | --- | --- | --- | --- | --- | --- |
| `base` | `TR→EN` | 13.33 | 2 | `[tr, en]` | `True` | 16,986 | `1.274x` | **`0.000`** |
| `base` | `EN→TR` | 13.33 | 3 | `[en, en, tr]` | `True` | 14,859 | `1.115x` | **`0.000`** |
| `base` | `TR→EN→TR` | 15.66 | 3 | `[tr, en, tr]` | `True` | 22,670 | `1.448x` | **`0.000`** |
| `base` | `Silence-3s` | 3.00 | 0 | `[]` | `True` | 4 | `0.001x` | n/a |
| `small` | `TR→EN` | 13.33 | 2 | `[tr, en]` | `True` | 56,881 | `4.267x` | **`0.000`** |
| `small` | `EN→TR` | 13.33 | 2 | `[en, tr]` | `True` | 54,474 | `4.087x` | **`0.000`** |
| `small` | `TR→EN→TR` | 15.66 | 3 | `[tr, en, tr]` | `True` | 82,391 | `5.261x` | **`0.000`** |
| `small` | `Silence-3s` | 3.00 | 0 | `[]` | `True` | 12 | `0.004x` | n/a |

- **Scope Disclosure:** Per-region segmentation resolves inter-utterance language switches across pauses (`>= 400 ms`). Same-sentence mid-clause code-switching without pauses was not claimed as verified.

## C. 30-Minute & 60-Minute Endurance & Performance Measurements (`artifacts/sprint-6d/endurance-results.json`)

Executed on host CPU (`AMD Ryzen 7 5700U`, `x64`, 4 threads) using `Whisper Base` (selected over `Small` based on identical `WER = 0.000` with `3.5×` faster CPU turnaround) + `Sherpa-ONNX` + `SqliteMeetingRepository` + `ReportExporter` (Markdown & JSON):

| Endurance Run | Audio Dur | STT (ms) | STT RTF | Diarization (ms) | Diar RTF | Speakers | Segments | Monotonic | RAM Before→Peak→After | SQLite Size |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| **30-Minute** | 1,800s | 807,225 | `0.448x` | 287,205 | `0.160x` | 3 | 72 | `True` | `39 → 738 → 516 MB` | `80 KB` |
| **60-Minute** | 3,600s | 1,201,426 | `0.334x` | 326,556 | `0.091x` | 4 | 140 | `True` | `518 → 1,427 → 1,144 MB` | `96 KB` |

- *Disclosure:* Synthetic endurance fixtures repeat licensed speech clips interspersed with realistic pauses for endurance/memory/monotonicity verification and are not presented as conversational WER benchmarks. Temporary WAV files were removed immediately after measurement.

## D. Offline Acceptance

- Transcription, diarization, alignment, SQLite persistence, history, and JSON/Markdown export all executed with **zero external HTTP requests** (`$0.00` OpenAI spend). Offline refusal for unconfigured/offline OpenAI analysis remains verified by `Sprint6G4IsolationTests` and `AiProviderTests`.

## E. Final Automated Verification Gates

- **Locked Portable Regression (`MeetingAssistant.Portable.Tests`, Release, `--locked-mode`):** **120 / 120 passed** (`0` failed)
- **Native Windows Regression (`MeetingAssistant.Tests`, Release):** **200 / 200 passed** (`0` failed, `+1` new `SplitSpeechRegions` regression test)
- **Release `win-x64` Publish (`artifacts/sprint-6d/publish`):** **28.41 MB** (`38` files), **`0` non-`win-x64` files**, **`.env in publish: False`**
- **Localization Parity:** **399 / 399** matching `tr-TR` / `en-US` keys (`0` diff)
- **`git diff --check`:** exit `0`

## F. Complete 122-Requirement Reconciliation (83 Active FR / 39 Active NFR)

| Status | Active FR (83) | Active NFR (39) | Total (122) | Notes |
| --- | --- | --- | --- | --- |
| **VERIFIED** | 81 | 37 | **118** | Includes verified mixed-language switching (`WER = 0.000`) and 30m/60m endurance |
| **DEFERRED** | 2 | 2 | **4** | Physical human-spoken mic capture (user declined), Win11/20348+ process-specific loopback (host Win10 19045), clean-machine deployment (Sprint 6E) |
| **PARTIAL / NOT IMPLEMENTED / BLOCKED** | 0 | 0 | **0** | — |

## G. Git Status

- Branch `sprint6c` (uncommitted; no commits, pushes, or merges performed). Sprint 6E has not been started.
