# Local Transcription Architecture and Runtime

> Current status (Sprint 3.1, 5 December 2026): Active production transcription uses `Whisper.net` `1.9.1` and `Whisper.net.Runtime` `1.9.1` on the native Windows `x64` CPU path. Soniox batch and live streaming adapters have been removed. GPU acceleration (`Vulkan`) is disabled after an observed native `0xC0000005` access violation during model context initialization.

## 1. End-to-End Local Audio-to-Transcript Flow

```mermaid
flowchart TD
    Source["WASAPI Capture (.pcm + .meta.json) or Media Import"] --> Validate["Local Audio Integrity & Media Foundation Validation"]
    Validate --> Prepare["PrepareTracksAsync (.m4a copy & dual playback.m4a mix)"]
    Prepare --> Cache{"Durable per-track result in stt_track_results?"}
    Cache -->|yes| Tokens["Reuse persisted local channel tokens"]
    Cache -->|no| Decode["WhisperLocalProvider.ReadAudio (16 kHz mono float[-1, 1] on ThreadPool)"]
    Decode --> Silence{"Peak amplitude < 0.0001?"}
    Silence -->|yes| Empty["Return empty token list without loading native model"]
    Silence -->|no| Ready["LocalModelManager.RequireReadyAsync (size + SHA-256 check)"]
    Ready --> Runtime["LocalRuntime.Load (CPU-only WhisperFactory reuse)"]
    Runtime --> Infer["WhisperProcessor.ProcessAsync (1..4 threads, cancellation-aware)"]
    Infer --> SaveTrack["SaveTrackTranscriptAsync (per-channel recovery cache)"]
    SaveTrack --> Tokens
    Tokens --> Post["TranscriptPostProcessor (chronological merge, filler & review flags)"]
    Post --> Persist["Transactional SQLite canonical AsyncRefined persistence"]
    Persist --> Manual["Manual per-segment speaker attribution & local review"]
```

Raw meeting audio never leaves the user's computer. No transcription API key exists, and no cloud fallback provider is registered.

## 2. Production Adapter (`WhisperLocalProvider`)

`WhisperLocalProvider` (`src/MeetingAssistant.Core/Providers/WhisperLocalProvider.cs`) implements `IAsyncSttProvider` (`ProviderName = "whisper_local"`) and `IDisposable`:

- **Concurrency and Serialization**: A `SemaphoreSlim(1, 1)` serializes all `TranscribeAsync` and `Dispose` operations so at most one native inference runs at a time and a single `WhisperFactory` instance is safely reused across tracks and meetings while model path and runtime setting remain unchanged.
- **UI Responsiveness**: Audio decoding, resampling, SHA-256 verification, native model initialization, and `WhisperProcessor.ProcessAsync` execute inside `Task.Run(...)` away from the WPF UI dispatcher thread.
- **Audio Input Validation and Preparation (`ReadAudio`)**:
  - Missing files fail immediately with a localized `FileNotFoundException`.
  - `.wav` files undergo structural RIFF/WAVE header, format (`PCM` tag `1` or `IEEE float` tag `3`), block-alignment, and exact payload length validation via `AudioIntegrity.ValidateWave`.
  - `.pcm` files require even byte length (16-bit samples) and read through a deterministically disposed `FileStream` wrapped in `RawSourceWaveStream(16000 Hz, 16-bit, mono)`.
  - `.m4a`, `.mp3`, and `.mp4` media decode locally via Windows `MediaFoundationReader`.
  - Duration must be positive and within `AppSettings.GetMeetingDurationLimit()` (`1..300` minutes; default `60` minutes).
  - Stereo (`2` channels) converts to mono via `StereoToMonoSampleProvider`; non-1/2 channel counts fail with `NotSupportedException`.
  - Non-16 kHz sample rates resample locally via `WdlResamplingSampleProvider(..., 16000)`.
  - Every sample is checked for `float.IsFinite` and clamped to `[-1.0f, 1.0f]`. Digital silence (`|s| < 0.0001f` for all samples) returns an empty token list locally without invoking native inference.
- **Language and Glossary Configuration**:
  - Supported `AsyncSttOptions.Language` values are `"tr"`, `"en"`, and `"auto"`. Any other code throws `ArgumentException` locally.
  - `"auto"` configures `builder.WithLanguageDetection()`; `"tr"` and `"en"` configure `builder.WithLanguage(...)`.
  - User glossary terms (`StructuredGlossary.Terms`, up to 64 terms / 1,024 characters) pass to `builder.WithPrompt(...)` as local decoder prompt context.
- **Thread Bounds and Timestamps**:
  - CPU threads are clamped with `Math.Clamp(settings.LocalThreads, 1, 4)` (default `2`) to prevent saturating active desktop systems.
  - Segment start/end timestamps are clamped to `[0, audioDurationMs]`; empty text and zero/negative-length trailing segments beyond actual audio duration are discarded.
  - Because `Whisper.NET` does not perform multi-speaker diarization, `AsyncSttToken.Speaker` is emitted as `null`, which `TranscriptPostProcessor` maps to `speaker_unknown` (`NeedsReview = true`) per audio channel.

## 3. Native Runtime Packaging and Prerequisites

| Aspect | Verified Repository Configuration |
|---|---|
| Managed wrapper | `Whisper.net` `1.9.1` (MIT) |
| Native runtime package | `Whisper.net.Runtime` `1.9.1` (MIT) |
| Target OS / architecture | `net10.0-windows`, Windows `x64` (`Directory.Build.targets` strips unused `win-x86` and `win-arm64` Whisper payloads) |
| Bundled `runtimes/win-x64/` DLLs | `whisper.dll` (484,864 B), `ggml-cpu-whisper.dll` (782,848 B), `ggml-base-whisper.dll` (636,928 B), `ggml-whisper.dll` (67,072 B) |
| Native C++/OpenMP imports | `MSVCP140.dll`, `VCRUNTIME140.dll`, `VCRUNTIME140_1.dll`, `VCOMP140.DLL`, and Windows Universal CRT (`api-ms-win-crt-*.dll`) |
| Clean-machine prerequisites | 64-bit Windows 10/11, .NET 10 Windows Desktop Runtime (`x64`), Microsoft Visual C++ 2015–2022 Redistributable (`x64`, including OpenMP `VCOMP140.DLL`), Windows Media Foundation codecs, and compatible x86-64 SIMD support |

### GPU / Vulkan Block

During Sprint 3.1 isolated acceptance testing (`artifacts/sprint-3.1/inference-auto.log`) on the development host (`AMD Ryzen 7 5700U with Radeon Graphics`, Windows 10 build `19045`), `Whisper.net.Runtime.Vulkan` `1.9.1` terminated the child process with native access violation **`0xC0000005`** inside `WhisperProcessorModelFileLoader.LoadNativeContext`. Because an unmanaged access violation corrupts process memory and cannot be caught safely by managed `try/catch` blocks inside the WPF desktop process, `Whisper.net.Runtime.Vulkan` was removed from `MeetingAssistant.Core.csproj`, the GPU option was removed from `SettingsWindow.xaml`, and `LocalRuntime` pins `RuntimeOptions.RuntimeLibraryOrder = [RuntimeLibrary.Cpu]` with `UseGpu = false`. Legacy `"gpu"` settings safely fall back to CPU with localized status `Local.CpuFallback`.

## 4. Executed Actual CPU Inference Evidence

Actual native CPU inference was executed through `tools/InferenceAcceptance` on `AMD Ryzen 7 5700U` (`8` cores / `16` logical processors, `x64`, Windows `10.0.19045.0`) using pinned `ggml-base.bin` (`147,951,465` bytes, SHA-256 `60ed5bc3dd14eea856493d334349b405782ddcaf0028d4b5df4088345fba2efe`, `ggerganov/whisper.cpp` revision `5359861c739e955e79d9a303bcbc70fb988958b1`) with `LocalThreads = 2`:

| Run / Artifact | Audio Fixture & License | Language Option | Audio Duration | Processing Time | RTF | Peak Working Set | Recognized Text | Network Checks |
|---|---|---|---:|---:|---:|---:|---|---|
| `artifacts/sprint-3.1/inference-cpu.json` | Public-domain `jfk.wav` (`whisper.cpp` sample, 16 kHz mono, `352,078` B) | `en` | `11.00 s` | `3.92 s` | `0.36` | `377.2 MiB` (`395,476,992` B) | `" And so my fellow Americans, ask not what your country can do for you, ask what you can do for your country."` (`0..11000 ms`) | `0` HTTP handler calls |
| `artifacts/sprint-3.1/inference-final.json` | Same `jfk.wav` | `en` | `11.00 s` | `4.76 s` | `0.43` | `376.7 MiB` (`394,989,568` B) | Same exact reference wording (`0..11000 ms`) | `0` HTTP handler calls; `0` `.NET System.Net` socket/DNS/HTTP starts |
| `artifacts/sprint-3.1/inference-turkish.json` | Wikimedia Commons `File:LL-Q256 (tur)-Veravi95-teşekkür ederim.wav` (`CC0 1.0`, 48 kHz mono PCM normalized RIFF header, `127,788` B) | `tr` | `1.33 s` | `3.33 s` | `2.50` (dominated by cold load + 30s Whisper window on a 1.33s clip) | `375.6 MiB` (`393,887,744` B) | `" Teşekkür ederim."` (`0..1280 ms`, `Language = "tr"`) | `0` HTTP handler calls; `0` `.NET System.Net` socket/DNS/HTTP starts |
| `artifacts/sprint-3.1/inference-turkish-auto.json` | Same `CC0` Turkish clip | `auto` | `1.33 s` | `6.17 s` | `4.64` (language detection + 30s window on 1.33s clip) | `374.2 MiB` (`392,331,264` B) | `" Teşekkür ederim."` (`0..1280 ms`, detected `Language = "tr"`) | `0` HTTP handler calls; `0` `.NET System.Net` socket/DNS/HTTP starts |

### Evidence Scope Boundaries

- These short-clip `base` measurements verify native DLL loading, model checksum enforcement, `48 kHz -> 16 kHz` resampling, English and Turkish UTF-8 decoding, automatic language identification, and zero managed network activity.
- They do **not** establish recognition accuracy or real-time factor for the default `small` model (`487.6 MB`), multi-speaker overlapping room recordings, mixed TR/EN conversations, or 60-minute meetings.
- Managed `EventListener` (`System.Net.Http`, `System.Net.Sockets`, `System.Net.NameResolution`) proves zero `.NET` network starts in the isolated process; native WinSock isolation or physical disconnected-machine desktop verification remains a Sprint 6 manual check.
