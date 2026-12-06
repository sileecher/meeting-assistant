# Sprint 3.2 — Local Speaker Diarization & Transcription Quality Implementation Report

## A. Executive Summary

Sprint 3.2 implemented genuine, offline, CPU-only local speaker diarization using **Sherpa-ONNX (`org.k2fsa.sherpa.onnx` 2.0.3)** in-process alongside **Whisper.NET 1.9.1** and **Microsoft.ML.OnnxRuntime 1.19.2** (`SileroVadProcessor`), extended `LocalModelManager` with pinned SHA-256 diarization models (`pyannote-segmentation-3-0.int8.onnx` MIT + `3dspeaker_speech_eres2net_sv_en_voxceleb_16k.onnx` Apache-2.0, ~28.0 MB total), implemented deterministic maximum-overlap timestamp alignment (`SpeakerDiarizationAligner`), integrated diarization controls and localization (`tr-TR` / `en-US`, 388 matching keys) into WPF `SettingsWindow`, and verified real CPU inference for Whisper `Base` and `Small` as well as full combined end-to-end diarization into canonical SQLite.

## B. Native Runtime Compatibility (Phase A)

- **Isolated Harness:** `tools/DiarizationAcceptance/DiarizationAcceptance.csproj` (`net10.0-windows`, `x64`).
- **Package Evaluated:** `org.k2fsa.sherpa.onnx` `2.0.3` (Apache-2.0) + `org.k2fsa.sherpa.onnx.runtime.win-x64` `2.0.3`.
- **Coexistence Result:** **PASS (In-process safe)**.
  - `Microsoft.ML.OnnxRuntime.OrtEnv.Instance()` initialized cleanly with `CPUExecutionProvider` both **before** and **after** `SherpaOnnx.OfflineSpeakerDiarization` inference in the same `win-x64` process.
  - Native payloads in output: `sherpa-onnx-c-api.dll` (4.80 MB), `onnxruntime.dll` (17.80 MB), `onnxruntime_providers_shared.dll` (22 KB), `whisper.dll` / `ggml-*-whisper.dll` (win-x64 only).
  - Zero native crashes, zero DLL collisions, zero ABI incompatibilities.
  - Existing `Directory.Build.targets` `LimitWindowsNativeRuntimePayloads` automatically stripped all non-`win-x64` Sherpa-ONNX runtimes (Android, iOS, macOS, Linux, win-x86, win-arm64).

## C. Selected Diarization Models & Licensing (Phase B)

| Role | Model ID | File Name | Size (Bytes) | Sample Rate | License | Source & Revision | SHA-256 |
| --- | --- | --- | --- | --- | --- | --- | --- |
| Segmentation | `pyannote-segmentation-3-0-int8` | `pyannote-segmentation-3-0.int8.onnx` | `1,540,506` (~1.54 MB) | 16 kHz | MIT (pyannote / CNRS; exported by k2-fsa/sherpa-onnx) | `huggingface.co/csukuangfj/sherpa-onnx-pyannote-segmentation-3-0` rev `9403a6902bb58e3d5ae8c7e77c3422de279db2e0` | `d582f4b4c6b48205de7e0643c57df0df5615a3c176189be3fc461e9d18827b5d` |
| Embedding | `3dspeaker-eres2net-en-voxceleb-16k` | `3dspeaker_speech_eres2net_sv_en_voxceleb_16k.onnx` | `26,485,264` (~26.49 MB) | 16 kHz | Apache-2.0 (3D-Speaker / ModelScope; exported by k2-fsa/sherpa-onnx) | `github.com/k2-fsa/sherpa-onnx/releases/download/speaker-recongition-models/3dspeaker_speech_eres2net_sv_en_voxceleb_16k.onnx` | `c4947caf150b8502fdd75bbe4089b971ab1ec42e90ee3ba547faca2cde44d9ee` |

- **Model Management:** Extended `LocalModelManager` (`src/MeetingAssistant.Core/Providers/LocalModelManager.cs`) with `DiarizationCatalog`, `DiarizationPathFor`, `AreDiarizationModelsInstalled`, `RequireDiarizationReadyAsync`, `DownloadDiarizationModelsAsync` (direct `.onnx` HTTP streaming, atomic `.download` temp file, free-space check, SHA-256 verification, cancellation cleanup), and `DeleteDiarizationModelsAsync` (confirmed deletion). Zero automatic downloads at startup; no model weights committed to Git.

## D. Production Local Diarization Architecture (Phase C)

- **Contract:** `ISpeakerDiarizer` (`src/MeetingAssistant.Core/Providers/ISpeakerDiarizer.cs`).
- **Implementation:** `SherpaOnnxDiarizer` (`src/MeetingAssistant.Core/Providers/SherpaOnnxDiarizer.cs`).
  - CPU-only (`Provider = "cpu"`), threads clamped `1..4`.
  - Automatic unknown speaker count by default (`NumClusters = -1`, `Clustering.Threshold = 0.50f`), with optional expected speaker count (`>= 2`).
  - Cancellation via `OfflineSpeakerDiarizationProgressCallback`.
  - Deterministic `using` disposal of native `OfflineSpeakerDiarization`.
  - Graceful fallback (`Succeeded = false`, `FallbackReason`) when models are missing, corrupt, or runtime fails — transcription continues with unknown speakers and manual attribution.
- **Orchestration & DI:** Integrated into `JobOrchestrator.TranscribeTracksAsync` and registered in `ServiceCollectionExtensions`.

## E. Deterministic Timestamp Alignment (Phase D)

- **Implementation:** `SpeakerDiarizationAligner` (`src/MeetingAssistant.Core/Pipeline/SpeakerDiarizationAligner.cs`), pure portable C# linked into `MeetingAssistant.Portable.Tests`.
- **Algorithm:**
  - Normalizes diarization speaker indices deterministically by order of first appearance within each channel (`diar_mic_1`, `diar_remote_1`, etc.), preventing cross-channel label collisions.
  - Assigns each Whisper token by **maximum temporal overlap** with valid diarization intervals (`EndMs > StartMs`).
  - Marks ambiguous simultaneous overlap (second-best overlap >= 80% of best overlap) as `speaker_unknown` for review rather than guessing.
  - Assigns short utterances within 250 ms of a single unambiguous diarization interval; leaves far unassigned silence and invalid timestamps as `speaker_unknown`.
  - **Text & Evidence Preservation:** Never duplicates, drops, or modifies transcript text; existing manual speaker renames/merges/attributions in SQLite are never overwritten.

## F. WPF UI & Localization Integration (Phase E)

- **Settings UI:** Extended `src/MeetingAssistant.Wpf/Views/SettingsWindow.xaml` and `SettingsWindow.xaml.cs` with:
  - `AutoDiarizationCheck` (`AppSettings.EnableAutomaticDiarization`, default `true` when models are installed).
  - `DiarizationStatus` (installed size / not installed disclosure), Download / Cancel / Delete buttons, and `DiarizationProgress` bar.
  - Preserved manual speaker attribution disclosure (`Local.ManualSpeakers`).
- **Localization:** Added 10 matching keys to `src/MeetingAssistant.Core/Localization/tr-TR.json` and `en-US.json` (total **388 matching keys**, 0 missing/extra, UTF-8 verified).

## G. Transcription Quality Benchmarks (Phase F)

Measured on host CPU (`AMD Ryzen 7 5700U`, `x64`, 4 threads, `runtime=cpu`), evidence in `artifacts/sprint-3.2/benchmark-results.json`:

| Model | Fixture | Language | Audio (s) | Elapsed (ms) | RTF | WER | Transcript |
| --- | --- | --- | --- | --- | --- | --- | --- |
| `ggml-base.bin` | `jfk.wav` | `en` | 11.0 | 5,981 | `0.544x` | `0.000` | `"And so my fellow Americans, ask not what your country can do for you, ask what you can do for your country."` |
| `ggml-base.bin` | `tr-tesekkur-ederim-riff.wav` | `tr` | 4.0 | 3,776 | `0.944x` | `0.000` | `"Teşekkür ederim."` |
| `ggml-small.bin` | `jfk.wav` | `en` | 11.0 | 16,576 | `1.507x` | `0.000` | `"And so my fellow Americans, ask not what your country can do for you, ask what you can do for your country."` |
| `ggml-small.bin` | `tr-tesekkur-ederim-riff.wav` | `tr` | 4.0 | 13,832 | `3.458x` | `0.000` | `"Teşekkür ederim."` |

- `ggml-small.bin` (`487,601,967` bytes, SHA-256 `1be3a9b2063867b937e64e2ec7483364a79917e157fa98c5d94b5c1fffea987b`) verified and retained as default for higher multilingual quality; `Base` remains available for faster CPU turnaround. Short-clip benchmarks are not extrapolated to 30–60 minute meetings.

## H. Actual Local Diarization & Combined E2E Acceptance (Phase G)

- **Fixture:** Official `1-two-speakers-en.wav` (16.0s, 2 distinct speakers).
- **Diarization Inference:** `3,347 ms` (RTF `0.209x`), unknown speaker count mode (`NumClusters = -1`, `Threshold = 0.50`), predicted **2 speakers**, **4 diarization segments**:
  - `[1.62s – 3.27s]` Speaker 0
  - `[4.44s – 6.43s]` Speaker 0
  - `[9.35s – 11.46s]` Speaker 1
  - `[12.18s – 14.64s]` Speaker 1
- **Combined E2E Pipeline (`Audio -> Whisper Small -> SherpaOnnxDiarizer -> SpeakerDiarizationAligner -> TranscriptPostProcessor -> SqliteMeetingRepository`):**
  - Isolated SQLite DB persisted **2 anonymous speakers**, **2 cleanly separated segments**, **2/2 tokens assigned**:
    - `[0..7000 ms]` Speaker 1: `"A pencil with black lead writes best. The lamp shone with a steady green flame."`
    - `[7000..15000 ms]` Speaker 2: `"Clothes and lodging are free to new men. The glow deepened in the eyes of the sweet girl."`

## I. Regression Testing & Coverage

- **Native Windows Suite (`MeetingAssistant.Tests`):** **194 / 194 PASSED** (0 failed, 0 skipped), including new `LocalDiarizationTests` (model download/SHA-256/corruption/delete, zero-network fallback when models missing).
- **Portable Suite (`MeetingAssistant.Portable.Tests`, `--locked-mode`):** **104 / 104 PASSED** (0 failed, 0 skipped), including new `SpeakerDiarizationAlignmentTests` (multi-speaker overlap, ambiguous overlap, short utterance boundary, invalid timestamps, channel separation).

## J. Build Footprint & Native Payload Audit

- `Directory.Build.targets` preserved (`LimitWhisperNativePayload` + `LimitWindowsNativeRuntimePayloads`).
- Release `win-x64` publish (`artifacts/sprint-3.2/publish`): audited for zero non-`win-x64` (Android, iOS, macOS, Linux, win-x86, win-arm64) native payloads.
- `MeetingAssistant.Portable.Tests` remains free of Windows/native packages and passes `dotnet restore --locked-mode`.

## K. Privacy, Security & Safety Compliance

- 100% offline local inference for both Whisper transcription and Sherpa-ONNX diarization; zero external HTTP calls during inference.
- Anonymous per-meeting speaker labels only; no real-world identity inference or cloud diarization.
- No microphone activation, no audio capture, no audible playback, no foreground GUI automation, no Docker/Windows restarts.

## L. Documentation Reconciled

- Created `docs/SPRINT_3_2_IMPLEMENTATION_REPORT.md`
- Updated `docs/LOCAL_DIARIZATION.md`

## M. Known Limitations

- Short-clip benchmarks (`4s–16s`) verify functional correctness and per-second RTF on CPU, not 30–60 minute meeting endurance.
- Overlapping simultaneous speech is intentionally flagged as `speaker_unknown` for manual review rather than guessed.
- Docker daemon (`dockerDesktopLinuxEngine`) was unavailable on host; `docker compose config --quiet` validated configuration syntax.

## N. Next Steps (Not Started)

- Awaiting explicit user authorization before committing/pushing Sprint 3.2 changes or beginning Sprint 4B.
