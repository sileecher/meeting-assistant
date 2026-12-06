# Meeting Assistant v1.0.0 — Release Notes & Demonstration Checklist

## Release Artifact
- **Installer:** `MeetingAssistant-Setup-1.0.0-win-x64.exe`
- **Size:** `8.85 MB` (`9,280,697` bytes)
- **SHA-256:** `4341133a811db43a024be8dcf4e318861522026ad2a29d7b538dbad1817ffddc`
- **Publish Footprint:** `28.41 MB` (`38` files, `win-x64` only, `0` non-`win-x64` native payloads)

## System Requirements
- Windows 10 (`x64`, Build 19041+) or Windows 11 (`x64`) — *per-application process loopback requires Windows 11 or Windows 10 Build 20348+*
- .NET 10 Desktop Runtime (`x64`)
- Visual C++ 2015–2022 Redistributable (`x64`)

## Verified Highlights
- `200 / 200` native Windows tests + `120 / 120` locked portable tests passing (`0` failed, `0` NuGet vulnerabilities).
- `286` interactive Windows UI Automation checks passing (`0` failed, `7` deferred hardware/online checks).
- Live `gpt-6-luna` (`reasoning_effort = "none"`) OpenAI acceptance verified (`$0.00145805` USD across 2 live attempts + `0` API calls on cross-restart cache hit).
- 30-minute (`RTF = 0.448x` STT / `0.160x` diarization) and 60-minute (`RTF = 0.334x` STT / `0.091x` diarization) synthetic endurance runs verified on CPU.
- `399 / 399` matching Turkish (`tr-TR`) and English (`en-US`) localization keys.

## Known Limitations
1. **Unsigned Installer:** Windows SmartScreen may display an unrecognized-publisher warning until signed with an Authenticode certificate.
2. **Windows 10 Build `< 20348`:** Per-application loopback capture is unavailable; microphone capture and audio file import are fully supported.
3. **Manual Acceptance Items:** Physical human-spoken microphone capture, Windows 11/20348+ process-specific loopback, and separate clean-machine VM deployment remain manual release checks.
4. **Same-Sentence Code-Switching:** Per-region language detection resolves inter-utterance switches across `>= 400 ms` pauses; same-sentence mid-clause code-switching without pauses is not certified.

## Demonstration Checklist
1. Launch `Meeting Assistant` from Start Menu (verify Turkish / English language toggle in Settings).
2. Show local Whisper & Sherpa-ONNX model readiness status in **Settings -> Transcription**.
3. Import an audio fixture (`.wav` / `.m4a`) and run local CPU transcription + anonymous speaker diarization.
4. Rename/merge a speaker, edit meeting title, search/filter in **History**, and play back with seek/volume controls.
5. Generate an explicit bilingual report via `gpt-6-luna`, demonstrate instant persistent cache reuse (`0` additional API calls), and export UTF-8 Markdown & `meeting-export-v1` JSON.
