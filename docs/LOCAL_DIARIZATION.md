# Local Speaker Attribution and Diarization Boundary

> Current status (Sprint 3.1, 5 December 2026):
> - **Automatic speaker diarization**: **NOT IMPLEMENTED** in active production code (targeted for Sprint 3.2).
> - **Manual per-segment speaker attribution**: **IMPLEMENTED & VERIFIED** across SQLite, portable, pipeline, and offscreen WPF tests as the supported local fallback.

## 1. Current Capabilities vs. Limitations

`Whisper.NET` (`whisper.cpp`) performs speech-to-text transcription and timestamp segmentation, not multi-speaker acoustic clustering or voice-embedding diarization:

- **Single-source audio** (microphone-only or imported media): `WhisperLocalProvider` emits `Speaker = null`, which `TranscriptPostProcessor` maps to a single anonymous speaker (`RawLabel = "speaker_unknown"`, `NeedsReview = true`, localized display label *"Konuşmacı (belirsiz)"*).
- **Dual-channel capture** (`RemoteLoopback` + `LocalMic`): `JobOrchestrator` processes each track separately (`RemoteLoopback:speaker_unknown` and `LocalMic:speaker_unknown`). Source-channel separation distinguishes the two recorded audio streams; it is **not** multi-speaker diarization when multiple remote or room participants speak on the same track, nor does it prove real-world identity.
- **UI Disclosure**: Both `SettingsWindow` and the New Meeting setup view display `Local.ManualSpeakers` (*"Automatic speaker separation is unavailable. Speakers remain unknown; assign names manually."*), and the legacy Soniox room-diarization checkbox (`LocalMultiSpeaker`) is collapsed so no nonfunctional diarization toggle is exposed.

## 2. Manual Per-Segment Speaker Attribution Fallback

Because renaming a single `speaker_unknown` record cannot separate multiple participants who spoke on the same audio track, Sprint 3.1 adds transactional per-segment speaker attribution:

- **Repository Operation**: `SqliteMeetingRepository.AssignSegmentSpeakerAsync(meetingId, segmentId, displayName, ct)`:
  - Validates a trimmed speaker name of `1..120` characters and verifies that `segmentId` belongs to `meetingId`'s canonical transcript source (`COALESCE(meetings.transcript_source, 'Realtime')`).
  - Looks up an existing active (`merged_into_speaker_id IS NULL`) speaker in the same meeting and `source_channel` matching `displayName`; if none exists, inserts a new `SpeakerRecord` (`RawLabel = "manual_<guid>"`, `NeedsReview = false`).
  - Reassigns only `transcript_segments.speaker_id` for `segmentId` and recalculates speaker `total_duration_ms`, `segment_count`, and bounded `sample_start_ms` / `sample_end_ms` (`<= 5,000 ms`) across canonical non-filler segments inside one SQLite transaction.
- **Preserved Invariants**:
  - Original spoken text (`transcript_segments.text`) is never modified.
  - Segment primary keys (`transcript_segments.id`) and timestamps (`start_ms`, `end_ms`) remain unchanged, keeping all `EvidenceCitation` references valid.
  - Segment report-exclusion flags (`excluded_from_report`) remain intact.
  - Existing saved `meeting_reports` remain readable; `MainViewModel.LoadMeetingDetailAsync` recomputes `ComputeInputFingerprint(...)` and sets `IsReportStale = true` when speaker attribution changes report-included speech, without triggering automatic OpenAI regeneration.
- **WPF Workflow**: In the Transcript tab of Meeting Detail (`MainWindow.xaml`), users can either type a new speaker name into `ManualSpeakerName` or pick an existing speaker from the companion speaker selector (`SelectedManualSpeaker`), then click **Assign speaker** (`AssignSegmentSpeakerCommand`) on any segment row, alongside existing speaker rename, confirmed merge (with self-merge and cross-meeting rejection), report exclusion/restoration, speaker filtering, and bounded segment/sample playback.

## 3. Sprint 3.2 Automatic Local Diarization Feasibility Findings

During Sprint 3.1 repository evaluation (`.tmp/sherpa-example.txt`), **`org.k2fsa.sherpa.onnx`** (`Sherpa-ONNX` C# offline speaker diarization API) was inspected as the primary candidate for Sprint 3.2:

| Aspect | Findings for Sprint 3.2 Planning |
|---|---|
| Candidate engine | `Sherpa-ONNX` (`OfflineSpeakerDiarization` C# P/Invoke wrapper, Apache-2.0 license) |
| Required models | (1) Speaker segmentation ONNX model (e.g., `sherpa-onnx-pyannote-segmentation-3-0`, ~6 MB; verify model license terms carefully, as upstream `pyannote/segmentation-3.0` carries gated/MIT conditions depending on export) and (2) Speaker embedding extractor ONNX model (e.g., `3dspeaker_speech_eres2net_base_*` or `wespeaker_en_voxceleb_resnet34.onnx`, ~25–40 MB, Apache-2.0 / CC-BY-4.0) |
| Required native libraries | `sherpa-onnx-c-api.dll` and compatible `onnxruntime.dll` on `win-x64` |
| Technical blockers & risks | **ONNX Runtime version collision**: `MeetingAssistant.Core` already references `Microsoft.ML.OnnxRuntime` `1.19.2` (`runtimes/win-x64/native/onnxruntime.dll`) for `SileroVadProcessor`. Bundling `org.k2fsa.sherpa.onnx` in-process can conflict with `onnxruntime.dll` symbol versions in the same process unless ABI compatibility is verified or isolated. In addition, clustering threshold tuning (`Clustering.Threshold`) for unknown speaker counts, overlapping speech alignment against Whisper segment boundaries, and model-weight license auditing were outside Sprint 3.1 recovery scope. |
| Actual diarization inference in Sprint 3.1 | **None executed.** No diarization NuGet package or ONNX diarization model was added. |
| Recommended Sprint 3.2 approach | Prototype `Sherpa-ONNX` in an isolated test harness first to verify `onnxruntime.dll` `win-x64` coexistence with `Microsoft.ML.OnnxRuntime`, audit exact redistribution licenses for both segmentation and embedding ONNX models, add pinned SHA-256 entries to `LocalModelManager`, align diarization `(start, end, speaker_k)` intervals to Whisper tokens by maximum temporal overlap in `TranscriptPostProcessor`, and retain manual per-segment speaker attribution as an always-available override. |
