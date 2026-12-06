# Local Model Management

> Current status (Sprint 3.1, 5 December 2026): Local Whisper GGML models are managed by `LocalModelManager` (`src/MeetingAssistant.Core/Providers/LocalModelManager.cs`) and exposed in `SettingsWindow`. Model installation is strictly opt-in and verified by exact byte length and SHA-256 digest.

## 1. Pinned Multilingual Model Catalog

All catalog entries point to the official `ggerganov/whisper.cpp` repository on Hugging Face pinned to immutable Git commit revision **`5359861c739e955e79d9a303bcbc70fb988958b1`** (MIT License, OpenAI Whisper / `whisper.cpp`). Byte sizes and SHA-256 digests match the authoritative Hugging Face Git LFS pointer metadata recorded during repository audit (`.tmp/model-metadata.json`):

| Model ID | Default? | Filename | Exact Size (Bytes) | Approx. Size | Authoritative Git LFS SHA-256 | Pinned URL |
|---|---|---|---:|---:|---|---|
| `base` | Acceptance test model | `ggml-base.bin` | `147,951,465` | `147 MB` | `60ed5bc3dd14eea856493d334349b405782ddcaf0028d4b5df4088345fba2efe` | `https://huggingface.co/ggerganov/whisper.cpp/resolve/5359861c739e955e79d9a303bcbc70fb988958b1/ggml-base.bin` |
| `small` | **Application default** (`AppSettings.LocalModelId`) | `ggml-small.bin` | `487,601,967` | `487 MB` | `1be3a9b2063867b937e64e2ec7483364a79917e157fa98c5d94b5c1fffea987b` | `https://huggingface.co/ggerganov/whisper.cpp/resolve/5359861c739e955e79d9a303bcbc70fb988958b1/ggml-small.bin` |
| `medium` | Optional higher-capacity model | `ggml-medium.bin` | `1,533,763,059` | `1,533 MB` | `6c14d5adee5f86394037b4e4e8b59f1673b6cee10e3cf0b11bbdbee79c156208` | `https://huggingface.co/ggerganov/whisper.cpp/resolve/5359861c739e955e79d9a303bcbc70fb988958b1/ggml-medium.bin` |

English-only `.en` models are intentionally excluded because Meeting Assistant requires Turkish, English, and automatic multilingual recognition.

## 2. Storage Layout and Exclusion Policy

- **Runtime storage path**: `%LOCALAPPDATA%\MeetingAssistant\models\ggml-<id>.bin` (`AppSettings.ModelsDirectory`, derived from `AppSettings.DataDirectory`).
- **Temporary download path**: `ggml-<id>.bin.download` in the same directory so `File.Move(temporary, target, overwrite: true)` finalizes on the same filesystem volume.
- **Git & Docker exclusions**: `.gitignore` excludes `models/`, `*.bin`, `*.onnx`, and `*.download`; `.dockerignore` is deny-by-default and additionally enforces `**/models/`, `**/*.bin`, `**/*.onnx`, and `**/*.download` so model weights never enter Git commits or portable container build contexts.

## 3. Security, Integrity, and Lifecycle Guarantees

1. **No Silent Startup or Background Downloads**: Neither `App.OnStartup`, `MainViewModel.InitializeAsync`, `RecoverPendingJobsAsync`, nor `WhisperLocalProvider.TranscribeAsync` invokes `DownloadAsync`. Missing models fail locally with `FileNotFoundException` (`Local.MissingModel`: *"Install a model in Settings before transcription."*).
2. **Path Traversal Protection**: `PathFor(LocalModel)` verifies catalog membership and rejects path separators, `.`, or `..` in model identifiers.
3. **Reuse of Verified Installations**:
   - Calling `DownloadAsync` when `IsInstalled(model)` is already true runs `VerifyAsync` and returns immediately with **zero HTTP requests** if the installed file's SHA-256 matches.
   - `VerifyAsync` caches `(Length, LastWriteTimeUtc)` per verified file path so repeated local transcriptions do not re-hash hundreds of megabytes unnecessarily unless the file changes on disk.
4. **Disk-Space Preflight**: Before opening an HTTP connection, `DownloadAsync` requires `AvailableFreeSpace >= model.Bytes + 64 MiB`; insufficient space throws `IOException` (`Local.DiskFull`) with zero network calls.
5. **Streaming Bounds, Cancellation, and Atomic Replacement**:
   - Downloads stream in `80 KiB` chunks with `HttpCompletionOption.ResponseHeadersRead` and report integer `0..100` percentage progress.
   - Mismatched `Content-Length`, truncated streams, oversized streams, or wrong SHA-256 digests throw `InvalidDataException` (`Local.InvalidModel`) before touching any existing valid model file.
   - Cancellation (`CancellationToken`) aborts streaming/hashing, deletes `.download` in `finally`, and releases the manager `SemaphoreSlim` guard.
6. **Confirmed Deletion**: `DeleteAsync(model, confirmed)` is a no-op unless `confirmed == true`. In `SettingsWindow`, deletion requires explicit confirmation through the localized `ConfirmationDialog` and preserves all meetings, audio files, transcripts, and reports.
