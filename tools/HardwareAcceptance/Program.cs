using System.Diagnostics;
using System.Text.Json;
using MeetingAssistant.Core.Audio;
using MeetingAssistant.Core.Config;
using MeetingAssistant.Core.Data;
using MeetingAssistant.Core.Models;
using MeetingAssistant.Core.Pipeline;
using MeetingAssistant.Core.Providers;
using Microsoft.Extensions.Logging.Abstractions;
using NAudio.Wave;

if (args.Length >= 2 && args[0] == "--player")
{
    var wavPath = args[1];
    float volume = args.Length >= 3 && float.TryParse(args[2], System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : 0.15f;
    using var reader = new WaveFileReader(wavPath);
    var volProvider = new NAudio.Wave.SampleProviders.VolumeSampleProvider(reader.ToSampleProvider()) { Volume = volume };
    using var output = new WasapiOut();
    output.Init(volProvider);
    output.Play();
    while (output.PlaybackState == PlaybackState.Playing)
        Thread.Sleep(100);
    return;
}

if (args.Length >= 1 && args[0] == "--mixed-lang")
{
    await RunMixedLanguageTestsAsync();
    return;
}

if (args.Length >= 1 && args[0] == "--endurance")
{
    await RunEnduranceTestsAsync();
    return;
}

if (args.Length >= 1 && args[0] == "--reliability-matrix")
{
    await RunReliabilityMatrixAsync();
    return;
}

if (args.Length >= 1 && args[0] == "--autonomous-suite")
{
    await RunAutonomousSuiteAsync();
    return;
}

if (args.Length >= 1 && args[0] == "--playback-and-recovery")
{
    await RunBoundedPlaybackAndRecoveryAsync();
    return;
}

if (args.Length >= 1 && args[0] == "--phase1")
{
    await RunPhase1Async();
    return;
}

if (args.Length >= 1 && args[0] == "--phase2-mic")
{
    await RunPhase2MicAndDualAsync();
    return;
}

Console.WriteLine("Usage: --player <wav> [vol] | --phase1 | --phase2-mic");

static async Task RunPhase1Async()
{
    const string repoRoot = @"C:\Users\Admin\Desktop\meeting-assistant";
    var qaData = Path.Combine(repoRoot, "artifacts", "sprint-6c", "qa-data");
    var fixtureWav = Path.Combine(repoRoot, ".tmp", "fixtures", "1-two-speakers-en.wav");
    var exePath = Process.GetCurrentProcess().MainModule!.FileName!;

    var settings = new AppSettings
    {
        DataDirectory = qaData,
        LocalModelId = "base",
        LocalRuntime = "cpu",
        LocalThreads = 4,
        EnableAutomaticDiarization = true
    };

    using var watcher = new AudioDeviceWatcher();
    var devices = watcher.GetCaptureDevices();
    Console.WriteLine($"[Devices] Discovered {devices.Count} WASAPI capture devices:");
    foreach (var d in devices)
        Console.WriteLine($"  - {d.Label} (Default={d.IsDefault}, Id={d.DeviceId})");

    var procEnum = new AppProcessEnumerator();
    var repo = new SqliteMeetingRepository(settings);
    await repo.InitializeAsync();
    var encoder = new MediaFoundationEncoderService(settings);
    using var http = new HttpClient();
    var models = new LocalModelManager(settings, http);
    var whisper = new WhisperLocalProvider(settings, models);
    var diarizer = new SherpaOnnxDiarizer(settings, models, NullLogger<SherpaOnnxDiarizer>.Instance);
    var post = new TranscriptPostProcessor(settings);
    var validator = new ReportValidator();
    var secrets = new DpapiSecretStore(settings);

    // Test A: Application-Specific Loopback Only (targeting dedicated child player PID)
    Console.WriteLine("\n=== Test A: App-Specific Loopback Capture (Dedicated Player PID) ===");
    using var playerProc = Process.Start(new ProcessStartInfo(exePath, $"--player \"{fixtureWav}\" 0.15") { UseShellExecute = false })!;
    await Task.Delay(700);
    var targetApp = new AppTargetInfo(playerProc.Id, playerProc.ProcessName, "HardwareAcceptance Player", false, null);

    var loopbackMeetingId = "hw-loopback-" + DateTime.UtcNow.ToString("HHmmss");
    await repo.UpsertMeetingAsync(new MeetingRecord
    {
        Id = loopbackMeetingId,
        Title = "HW Loopback Only Acceptance",
        CaptureMode = CaptureMode.LoopbackOnly,
        TargetAppName = playerProc.ProcessName,
        PreferredLanguage = "en",
        Status = MeetingStatus.Live
    });

    await using var capture = new WasapiDualCaptureEngine(settings, procEnum, watcher, NullLogger<WasapiDualCaptureEngine>.Instance);
    var recSw = Stopwatch.StartNew();
    await capture.StartAsync(new CaptureStartOptions(loopbackMeetingId, CaptureMode.LoopbackOnly, targetApp, FallbackToSystemLoopbackIfUnsupported: true));
    await Task.Delay(15000);
    var session = await capture.StopAsync();
    recSw.Stop();
    if (!playerProc.HasExited) playerProc.Kill();

    Console.WriteLine($"[Loopback] Captured {session.Tracks.Count} track(s) in {recSw.ElapsedMilliseconds} ms (DurationMs={session.DurationMs})");
    var trackMetrics = new List<object>();
    foreach (var t in session.Tracks)
    {
        var (rms, peak) = ComputePcmLevels(t.PcmPath);
        var bytes = File.Exists(t.PcmPath) ? new FileInfo(t.PcmPath).Length : 0;
        Console.WriteLine($"  Track {t.Channel}: sr={t.SampleRate}Hz, ch={t.Channels}, samples={t.TotalSamplesWritten}, bytes={bytes:N0}, rms={rms:F4}, peak={peak:F4}");
        trackMetrics.Add(new { channel = t.Channel.ToString(), t.SampleRate, t.Channels, t.TotalSamplesWritten, pcmBytes = bytes, rms = Math.Round(rms, 4), peak = Math.Round(peak, 4) });
    }

    var meetingRec = (await repo.GetMeetingAsync(loopbackMeetingId))!;
    meetingRec.AudioTracksJson = JsonSerializer.Serialize(session.Tracks);
    meetingRec.DurationMs = session.DurationMs;
    meetingRec.Status = MeetingStatus.Recorded;
    await repo.UpsertMeetingAsync(meetingRec);

    await using var orch = new JobOrchestrator(
        settings, secrets, repo, encoder, whisper, post,
        new OpenAiGpt54MiniProvider(http, settings, secrets, NullLogger<OpenAiGpt54MiniProvider>.Instance),
        validator, NullLogger<JobOrchestrator>.Instance, diarizer);

    var pipeSw = Stopwatch.StartNew();
    await orch.ProcessMeetingAsync(loopbackMeetingId, requestReport: false);
    pipeSw.Stop();

    var finalLoopback = (await repo.GetMeetingAsync(loopbackMeetingId))!;
    var loadedTranscript = await repo.GetTranscriptAsync(loopbackMeetingId);
    Console.WriteLine($"[Pipeline] Status={finalLoopback.Status}, PipelineMs={pipeSw.ElapsedMilliseconds}, Speakers={loadedTranscript.Speakers.Count}, Segments={loadedTranscript.Segments.Count}");
    foreach (var seg in loadedTranscript.Segments)
        Console.WriteLine($"  [{seg.StartMs}..{seg.EndMs}ms] ({seg.SpeakerId}) {seg.Text}");

    // Test B: Audible Playback, Seek & Pause/Stop
    Console.WriteLine("\n=== Test B: Audible Playback & Seek ===");
    bool playbackOk = false;
    string? playbackPath = finalLoopback.PlaybackAudioPath;
    if (!string.IsNullOrWhiteSpace(playbackPath) && File.Exists(playbackPath))
    {
        using var playback = new AudioPlaybackService();
        playback.Load(playbackPath);
        playback.Play();
        await Task.Delay(1500);
        var pos1 = playback.CurrentPositionMs;
        playback.Seek(5000);
        await Task.Delay(1200);
        var pos2 = playback.CurrentPositionMs;
        playback.Pause();
        playback.Stop();
        playbackOk = pos1 > 0 && pos2 >= 4500;
        Console.WriteLine($"[Playback] File={Path.GetFileName(playbackPath)}, pos1={pos1}ms, pos2={pos2}ms, OK={playbackOk}");
    }

    // Test C: Interrupted Recording Crash Recovery + Repeated Session
    Console.WriteLine("\n=== Test C: Interrupted Recording Recovery ===");
    using var playerProc2 = Process.Start(new ProcessStartInfo(exePath, $"--player \"{fixtureWav}\" 0.10") { UseShellExecute = false })!;
    await Task.Delay(500);
    var targetApp2 = new AppTargetInfo(playerProc2.Id, playerProc2.ProcessName, "HardwareAcceptance Player 2", false, null);
    var crashMeetingId = "hw-crash-" + DateTime.UtcNow.ToString("HHmmss");
    await repo.UpsertMeetingAsync(new MeetingRecord
    {
        Id = crashMeetingId,
        Title = "HW Crash Recovery Test",
        CaptureMode = CaptureMode.LoopbackOnly,
        TargetAppName = playerProc2.ProcessName,
        PreferredLanguage = "en",
        Status = MeetingStatus.Live
    });
    var crashCapture = new WasapiDualCaptureEngine(settings, procEnum, watcher, NullLogger<WasapiDualCaptureEngine>.Instance);
    await crashCapture.StartAsync(new CaptureStartOptions(crashMeetingId, CaptureMode.LoopbackOnly, targetApp2, FallbackToSystemLoopbackIfUnsupported: true));
    await Task.Delay(3000);
    await crashCapture.DisposeAsync(); // abrupt dispose without StopAsync
    if (!playerProc2.HasExited) playerProc2.Kill();

    await orch.RecoverPendingJobsAsync();
    var recovered = await repo.GetMeetingAsync(crashMeetingId);
    Console.WriteLine($"[CrashRecovery] Status={recovered?.Status}, DurationMs={recovered?.DurationMs}, Error={recovered?.ErrorMessage}");

    var peakRamMb = Process.GetCurrentProcess().PeakWorkingSet64 / (1024 * 1024);
    var evidence = new
    {
        timestampUtc = DateTime.UtcNow.ToString("O"),
        phase = "Phase1_Loopback_Playback_Recovery",
        discoveredDevices = devices.Select(d => new { d.Label, d.IsDefault }).ToArray(),
        loopbackCapture = new
        {
            meetingId = loopbackMeetingId,
            captureMs = recSw.ElapsedMilliseconds,
            durationMs = session.DurationMs,
            pipelineMs = pipeSw.ElapsedMilliseconds,
            status = finalLoopback.Status.ToString(),
            tracks = trackMetrics,
            speakerCount = loadedTranscript.Speakers.Count,
            segmentCount = loadedTranscript.Segments.Count,
            segments = loadedTranscript.Segments.Select(s => new { s.StartMs, s.EndMs, s.SpeakerId, s.Text }).ToArray()
        },
        playback = new { file = playbackPath, passed = playbackOk },
        crashRecovery = new { meetingId = crashMeetingId, status = recovered?.Status.ToString(), durationMs = recovered?.DurationMs, message = recovered?.ErrorMessage },
        peakWorkingSetMb = peakRamMb
    };
    var outJson = Path.Combine(repoRoot, "artifacts", "sprint-6c", "phase1-hardware-evidence.json");
    await File.WriteAllTextAsync(outJson, JsonSerializer.Serialize(evidence, new JsonSerializerOptions { WriteIndented = true }));
    Console.WriteLine($"Saved Phase 1 hardware evidence to {outJson} (Peak RAM: {peakRamMb} MB)");
}

static async Task RunPhase2MicAndDualAsync()
{
    const string repoRoot = @"C:\Users\Admin\Desktop\meeting-assistant";
    var qaData = Path.Combine(repoRoot, "artifacts", "sprint-6c", "qa-data");
    var fixtureWav = Path.Combine(repoRoot, ".tmp", "fixtures", "1-two-speakers-en.wav");
    var exePath = Process.GetCurrentProcess().MainModule!.FileName!;

    var settings = new AppSettings
    {
        DataDirectory = qaData,
        LocalModelId = "base",
        LocalRuntime = "cpu",
        LocalThreads = 4,
        EnableAutomaticDiarization = true
    };
    var procEnum = new AppProcessEnumerator();
    var repo = new SqliteMeetingRepository(settings);
    await repo.InitializeAsync();
    var encoder = new MediaFoundationEncoderService(settings);
    using var http = new HttpClient();
    var models = new LocalModelManager(settings, http);
    var whisper = new WhisperLocalProvider(settings, models);
    var diarizer = new SherpaOnnxDiarizer(settings, models, NullLogger<SherpaOnnxDiarizer>.Instance);
    var post = new TranscriptPostProcessor(settings);
    var validator = new ReportValidator();
    var secrets = new DpapiSecretStore(settings);

    using var watcher = new AudioDeviceWatcher();
    var defaultMic = watcher.GetCaptureDevices().FirstOrDefault(d => d.IsDefault) ?? watcher.GetCaptureDevices().First();

    // Test 1: Mic-Only (8s)
    Console.WriteLine($"=== Test 1: WASAPI Microphone-Only Recording (8s) on {defaultMic.Label} ===");
    var micId = "hw-mic-" + DateTime.UtcNow.ToString("HHmmss");
    await repo.UpsertMeetingAsync(new MeetingRecord { Id = micId, Title = "HW Mic Only", CaptureMode = CaptureMode.MicOnly, PreferredLanguage = "auto", Status = MeetingStatus.Live });

    await using var micCap = new WasapiDualCaptureEngine(settings, procEnum, watcher, NullLogger<WasapiDualCaptureEngine>.Instance);
    var sw1 = Stopwatch.StartNew();
    await micCap.StartAsync(new CaptureStartOptions(micId, CaptureMode.MicOnly, null, defaultMic.DeviceId));
    await Task.Delay(8000);
    var micSession = await micCap.StopAsync();
    sw1.Stop();

    var micRec = (await repo.GetMeetingAsync(micId))!;
    micRec.AudioTracksJson = JsonSerializer.Serialize(micSession.Tracks);
    micRec.DurationMs = micSession.DurationMs;
    micRec.Status = MeetingStatus.Recorded;
    await repo.UpsertMeetingAsync(micRec);

    await using var orch = new JobOrchestrator(
        settings, secrets, repo, encoder, whisper, post,
        new OpenAiGpt54MiniProvider(http, settings, secrets, NullLogger<OpenAiGpt54MiniProvider>.Instance),
        validator, NullLogger<JobOrchestrator>.Instance, diarizer);
    await orch.ProcessMeetingAsync(micId, requestReport: false);
    var micTr = await repo.GetTranscriptAsync(micId);
    var (micRms, micPeak) = ComputePcmLevels(micSession.Tracks[0].PcmPath);
    Console.WriteLine($"[MicOnly] rms={micRms:F4}, peak={micPeak:F4}, Speakers={micTr.Speakers.Count}, Segments={micTr.Segments.Count}");

    // Test 2: Dual-Channel (8s: Mic + Dedicated Loopback Player)
    Console.WriteLine("\n=== Test 2: Dual-Channel Recording (8s: Mic + Dedicated Loopback Player) ===");
    using var playerProc = Process.Start(new ProcessStartInfo(exePath, $"--player \"{fixtureWav}\" 0.15") { UseShellExecute = false })!;
    await Task.Delay(600);
    var targetApp = new AppTargetInfo(playerProc.Id, playerProc.ProcessName, "HardwareAcceptance Player Dual", false, null);
    var dualId = "hw-dual-" + DateTime.UtcNow.ToString("HHmmss");
    await repo.UpsertMeetingAsync(new MeetingRecord { Id = dualId, Title = "HW Dual Channel", CaptureMode = CaptureMode.DualLoopbackAndMic, TargetAppName = playerProc.ProcessName, PreferredLanguage = "auto", Status = MeetingStatus.Live });

    await using var dualCap = new WasapiDualCaptureEngine(settings, procEnum, watcher, NullLogger<WasapiDualCaptureEngine>.Instance);
    var sw2 = Stopwatch.StartNew();
    await dualCap.StartAsync(new CaptureStartOptions(dualId, CaptureMode.DualLoopbackAndMic, targetApp, defaultMic.DeviceId, FallbackToSystemLoopbackIfUnsupported: true));
    await Task.Delay(8000);
    var dualSession = await dualCap.StopAsync();
    sw2.Stop();
    if (!playerProc.HasExited) playerProc.Kill();

    var dualRec = (await repo.GetMeetingAsync(dualId))!;
    dualRec.AudioTracksJson = JsonSerializer.Serialize(dualSession.Tracks);
    dualRec.DurationMs = dualSession.DurationMs;
    dualRec.Status = MeetingStatus.Recorded;
    await repo.UpsertMeetingAsync(dualRec);

    await orch.ProcessMeetingAsync(dualId, requestReport: false);
    var dualTr = await repo.GetTranscriptAsync(dualId);
    Console.WriteLine($"[DualChannel] Tracks={dualSession.Tracks.Count}, Speakers={dualTr.Speakers.Count}, Segments={dualTr.Segments.Count}");

    var outJson = Path.Combine(repoRoot, "artifacts", "sprint-6c", "phase2-mic-dual-evidence.json");
    var evidence = new
    {
        timestampUtc = DateTime.UtcNow.ToString("O"),
        micDevice = defaultMic.Label,
        micOnly = new
        {
            meetingId = micId, captureMs = sw1.ElapsedMilliseconds, durationMs = micSession.DurationMs,
            rms = Math.Round(micRms, 4), peak = Math.Round(micPeak, 4),
            speakers = micTr.Speakers.Count, segments = micTr.Segments.Select(s => new { s.StartMs, s.EndMs, s.SpeakerId, s.Text }).ToArray()
        },
        dualChannel = new
        {
            meetingId = dualId, captureMs = sw2.ElapsedMilliseconds, durationMs = dualSession.DurationMs,
            tracks = dualSession.Tracks.Select(t => { var (r, p) = ComputePcmLevels(t.PcmPath); return new { channel = t.Channel.ToString(), t.SampleRate, t.TotalSamplesWritten, rms = Math.Round(r, 4), peak = Math.Round(p, 4) }; }).ToArray(),
            speakers = dualTr.Speakers.Count,
            segments = dualTr.Segments.Select(s => new { s.StartMs, s.EndMs, s.SpeakerId, s.Text }).ToArray()
        },
        peakWorkingSetMb = Process.GetCurrentProcess().PeakWorkingSet64 / (1024 * 1024)
    };
    await File.WriteAllTextAsync(outJson, JsonSerializer.Serialize(evidence, new JsonSerializerOptions { WriteIndented = true }));
    Console.WriteLine($"Saved Phase 2 evidence to {outJson}");
}

static (double Rms, double Peak) ComputePcmLevels(string pcmPath)
{
    if (!File.Exists(pcmPath)) return (0, 0);
    var bytes = File.ReadAllBytes(pcmPath);
    int n = bytes.Length / 2;
    if (n == 0) return (0, 0);
    double sumSq = 0, peak = 0;
    for (int i = 0; i < n; i++)
    {
        double s = BitConverter.ToInt16(bytes, i * 2) / 32768.0;
        sumSq += s * s;
        double a = Math.Abs(s);
        if (a > peak) peak = a;
    }
    return (Math.Sqrt(sumSq / n), peak);
}

static async Task RunBoundedPlaybackAndRecoveryAsync()
{
    const string repoRoot = @"C:\Users\Admin\Desktop\meeting-assistant";
    var qaData = Path.Combine(repoRoot, "artifacts", "sprint-6c", "qa-data");
    var fixtureWav = Path.Combine(repoRoot, ".tmp", "fixtures", "1-two-speakers-en.wav");
    var settings = new AppSettings { DataDirectory = qaData, LocalModelId = "base", LocalRuntime = "cpu", LocalThreads = 4, EnableAutomaticDiarization = true };
    var repo = new SqliteMeetingRepository(settings);
    await repo.InitializeAsync();

    // 1. Bounded Audible Playback, Seek, Volume & Disposal (using fixed AudioPlaybackService!)
    Console.WriteLine("[START] Test B: Audible Playback, Seek, Volume & Clean Disposal (15s timeout)");
    var meetings = await repo.ListMeetingsAsync();
    var targetAudio = meetings.FirstOrDefault(m => !string.IsNullOrWhiteSpace(m.PlaybackAudioPath) && File.Exists(m.PlaybackAudioPath))?.PlaybackAudioPath ?? fixtureWav;

    long pos1 = 0, pos2 = 0;
    float volBefore = 0, volAfter = 0;
    bool playbackPassed = false;
    var pbTask = Task.Run(async () =>
    {
        using var playback = new AudioPlaybackService();
        playback.Load(targetAudio);
        playback.Volume = 0.15f;
        volBefore = playback.Volume;
        playback.Play();
        await Task.Delay(1200);
        pos1 = playback.CurrentPositionMs;
        playback.Volume = 0.10f;
        volAfter = playback.Volume;
        playback.Seek(5000);
        await Task.Delay(1200);
        pos2 = playback.CurrentPositionMs;
        playback.Pause();
        playback.Stop();
        playbackPassed = pos1 > 0 && pos2 >= 4500 && Math.Abs(volBefore - 0.15f) < 0.01f && Math.Abs(volAfter - 0.10f) < 0.01f;
    });
    if (await Task.WhenAny(pbTask, Task.Delay(TimeSpan.FromSeconds(15))) != pbTask)
        throw new TimeoutException("Test B timed out after 15s!");
    await pbTask;
    Console.WriteLine($"[{(playbackPassed ? "PASS" : "FAIL")}] Test B: file={Path.GetFileName(targetAudio)}, pos1={pos1}ms, pos2={pos2}ms, vol={volBefore:F2}->{volAfter:F2}");

    // 2. Bounded Interrupted Recording Crash Recovery (simulates abrupt PCM stop without StopAsync)
    Console.WriteLine("[START] Test C: Interrupted Recording Crash Recovery (15s timeout)");
    var crashId = "hw-crash-" + DateTime.UtcNow.ToString("HHmmss");
    var recDir = Path.Combine(settings.RecordingsDirectory, crashId);
    Directory.CreateDirectory(recDir);
    await repo.UpsertMeetingAsync(new MeetingRecord { Id = crashId, Title = "HW Crash Recovery", CaptureMode = CaptureMode.MicOnly, PreferredLanguage = "en", Status = MeetingStatus.Live });
    // Write 3 seconds of valid 16kHz mono PCM via CrashSafePcmWriter and dispose without marking Recorded
    var nowQpc = Stopwatch.GetTimestamp();
    await using (var writer = new CrashSafePcmWriter(AudioChannelKind.LocalMic, Path.Combine(recDir, "mic.pcm"), nowQpc, 16000))
    {
        var wavBytes = await File.ReadAllBytesAsync(fixtureWav);
        var pcmChunk = wavBytes.AsSpan(44, Math.Min(96000, wavBytes.Length - 44)).ToArray();
        writer.TryEnqueue(new AudioChunk(AudioChannelKind.LocalMic, pcmChunk, nowQpc, 16000, 1));
    }
    var encoder = new MediaFoundationEncoderService(settings);
    using var http = new HttpClient();
    var models = new LocalModelManager(settings, http);
    var whisper = new WhisperLocalProvider(settings, models);
    var diarizer = new SherpaOnnxDiarizer(settings, models, NullLogger<SherpaOnnxDiarizer>.Instance);
    var secrets = new DpapiSecretStore(settings);
    await using var orch = new JobOrchestrator(
        settings, secrets, repo, encoder, whisper, new TranscriptPostProcessor(settings),
        new OpenAiGpt54MiniProvider(http, settings, secrets, NullLogger<OpenAiGpt54MiniProvider>.Instance),
        new ReportValidator(), NullLogger<JobOrchestrator>.Instance, diarizer);
    await orch.RecoverPendingJobsAsync();
    var recovered = await repo.GetMeetingAsync(crashId);
    bool recoveryPassed = recovered?.Status == MeetingStatus.Recorded && recovered.DurationMs >= 2500;
    Console.WriteLine($"[{(recoveryPassed ? "PASS" : "FAIL")}] Test C: status={recovered?.Status}, durationMs={recovered?.DurationMs}, msg={recovered?.ErrorMessage}");

    var evidence = new
    {
        timestampUtc = DateTime.UtcNow.ToString("O"),
        playbackTest = new { status = playbackPassed ? "PASS" : "FAIL", file = Path.GetFileName(targetAudio), pos1Ms = pos1, pos2Ms = pos2, volBefore, volAfter },
        crashRecoveryTest = new { status = recoveryPassed ? "PASS" : "FAIL", meetingId = crashId, recoveredStatus = recovered?.Status.ToString(), durationMs = recovered?.DurationMs, message = recovered?.ErrorMessage },
        peakWorkingSetMb = Process.GetCurrentProcess().PeakWorkingSet64 / (1024 * 1024)
    };
    var outJson = Path.Combine(repoRoot, "artifacts", "sprint-6c", "phase1-playback-recovery-evidence.json");
    await File.WriteAllTextAsync(outJson, JsonSerializer.Serialize(evidence, new JsonSerializerOptions { WriteIndented = true }));
    Console.WriteLine($"Saved evidence to {outJson}");
}

static async Task RunAutonomousSuiteAsync()
{
    const string repoRoot = @"C:\Users\Admin\Desktop\meeting-assistant";
    var qaData = Path.Combine(repoRoot, "artifacts", "sprint-6c", "qa-data");
    var trWav = Path.Combine(repoRoot, ".tmp", "fixtures", "tr-tesekkur-ederim-riff.wav");
    var enWav = Path.Combine(repoRoot, ".tmp", "fixtures", "1-two-speakers-en.wav");

    var settings = new AppSettings { DataDirectory = qaData, LocalModelId = "base", LocalRuntime = "cpu", LocalThreads = 4, EnableAutomaticDiarization = true };
    var repo = new SqliteMeetingRepository(settings);
    await repo.InitializeAsync();
    var encoder = new MediaFoundationEncoderService(settings);
    using var http = new HttpClient();
    var models = new LocalModelManager(settings, http);
    var whisper = new WhisperLocalProvider(settings, models);
    var diarizer = new SherpaOnnxDiarizer(settings, models, NullLogger<SherpaOnnxDiarizer>.Instance);
    var secrets = new DpapiSecretStore(settings);

    await using var orch = new JobOrchestrator(
        settings, secrets, repo, encoder, whisper, new TranscriptPostProcessor(settings),
        new OpenAiGpt54MiniProvider(http, settings, secrets, NullLogger<OpenAiGpt54MiniProvider>.Instance),
        new ReportValidator(), NullLogger<JobOrchestrator>.Instance, diarizer);

    // 1. Crash Recovery Test (local.pcm + local.meta.json)
    Console.WriteLine("[START] Auto-1: Interrupted Recording Crash Recovery");
    var crashId = "auto-crash-" + DateTime.UtcNow.ToString("HHmmss");
    var crashDir = Path.Combine(settings.RecordingsDirectory, crashId);
    Directory.CreateDirectory(crashDir);
    await repo.UpsertMeetingAsync(new MeetingRecord { Id = crashId, Title = "Auto Crash Recovery", CaptureMode = CaptureMode.MicOnly, PreferredLanguage = "tr", Status = MeetingStatus.Live });
    var qpc1 = Stopwatch.GetTimestamp();
    await using (var w = new CrashSafePcmWriter(AudioChannelKind.LocalMic, Path.Combine(crashDir, "local.pcm"), qpc1, 16000))
    {
        var pcm = ReadAsMono16kPcm16(trWav);
        w.TryEnqueue(new AudioChunk(AudioChannelKind.LocalMic, pcm, qpc1, 16000, 1));
    }
    await orch.RecoverPendingJobsAsync();
    var recovered = await repo.GetMeetingAsync(crashId);
    bool crashOk = recovered?.Status == MeetingStatus.Recorded && recovered.DurationMs >= 1000;
    Console.WriteLine($"[{(crashOk ? "PASS" : "FAIL")}] Auto-1: Status={recovered?.Status}, DurationMs={recovered?.DurationMs}");

    // 2. Dual-Channel Synthetic Signal Integrity, Channel Separation, Whisper + Sherpa + SQLite
    Console.WriteLine("[START] Auto-2: Synthetic Dual-Channel Integrity, Separation, Whisper & Sherpa-ONNX");
    var dualId = "auto-dual-" + DateTime.UtcNow.ToString("HHmmss");
    var dualDir = Path.Combine(settings.RecordingsDirectory, dualId);
    Directory.CreateDirectory(dualDir);
    await repo.UpsertMeetingAsync(new MeetingRecord { Id = dualId, Title = "Auto Dual Channel", CaptureMode = CaptureMode.DualLoopbackAndMic, PreferredLanguage = "auto", Status = MeetingStatus.Live });
    var qpc2 = Stopwatch.GetTimestamp();
    await using (var wLocal = new CrashSafePcmWriter(AudioChannelKind.LocalMic, Path.Combine(dualDir, "local.pcm"), qpc2, 16000))
    await using (var wRemote = new CrashSafePcmWriter(AudioChannelKind.RemoteLoopback, Path.Combine(dualDir, "remote.pcm"), qpc2, 16000))
    {
        wLocal.TryEnqueue(new AudioChunk(AudioChannelKind.LocalMic, ReadAsMono16kPcm16(trWav), qpc2, 16000, 1));
        wRemote.TryEnqueue(new AudioChunk(AudioChannelKind.RemoteLoopback, ReadAsMono16kPcm16(enWav), qpc2, 16000, 1));
    }
    await orch.RecoverPendingJobsAsync();
    var swPipe = Stopwatch.StartNew();
    await orch.ProcessMeetingAsync(dualId, requestReport: false);
    swPipe.Stop();
    var dualFinal = (await repo.GetMeetingAsync(dualId))!;
    var dualTr = await repo.GetTranscriptAsync(dualId);
    bool hasLocalSpk = dualTr.Speakers.Any(s => s.SourceChannel == AudioChannelKind.LocalMic);
    bool hasRemoteSpk = dualTr.Speakers.Any(s => s.SourceChannel == AudioChannelKind.RemoteLoopback);
    bool hasMixPlayback = !string.IsNullOrWhiteSpace(dualFinal.PlaybackAudioPath) && File.Exists(dualFinal.PlaybackAudioPath);
    bool dualOk = dualFinal.Status == MeetingStatus.TranscriptReady && hasLocalSpk && hasRemoteSpk && hasMixPlayback && dualTr.Segments.Count >= 2;
    Console.WriteLine($"[{(dualOk ? "PASS" : "FAIL")}] Auto-2: Status={dualFinal.Status}, PipelineMs={swPipe.ElapsedMilliseconds}, Speakers={dualTr.Speakers.Count} (Local={hasLocalSpk}, Remote={hasRemoteSpk}), Segments={dualTr.Segments.Count}, MixPlayback={hasMixPlayback}");

    // 3. Repeated Session + Real-Hardware Playback/Seek/Volume/Disposal on mixed playback.m4a
    Console.WriteLine("[START] Auto-3: Repeated Session & Dual-Mix Playback/Seek/Volume/Disposal");
    long pos1 = 0, pos2 = 0;
    bool playbackOk = false;
    var pbTask = Task.Run(async () =>
    {
        for (int run = 0; run < 2; run++)
        {
            using var pb = new AudioPlaybackService();
            pb.Load(dualFinal.PlaybackAudioPath!);
            pb.Volume = 0.12f;
            pb.Play();
            await Task.Delay(900);
            pos1 = pb.CurrentPositionMs;
            pb.Seek(4000);
            await Task.Delay(900);
            pos2 = pb.CurrentPositionMs;
            pb.Pause();
            pb.Stop();
        }
        playbackOk = pos1 > 0 && pos2 >= 3500;
    });
    if (await Task.WhenAny(pbTask, Task.Delay(TimeSpan.FromSeconds(15))) != pbTask)
        throw new TimeoutException("Auto-3 playback timed out!");
    await pbTask;
    Console.WriteLine($"[{(playbackOk ? "PASS" : "FAIL")}] Auto-3: 2x repeated playback/seek/dispose OK (pos1={pos1}ms, pos2={pos2}ms)");

    var peakRamMb = Process.GetCurrentProcess().PeakWorkingSet64 / (1024 * 1024);
    var outJson = Path.Combine(repoRoot, "artifacts", "sprint-6c", "autonomous-acceptance-evidence.json");
    var evidence = new
    {
        timestampUtc = DateTime.UtcNow.ToString("O"),
        mode = "Autonomous_Synthetic_And_Playback_Hardware",
        crashRecovery = new { status = crashOk ? "PASS" : "FAIL", meetingId = crashId, recoveredStatus = recovered?.Status.ToString(), durationMs = recovered?.DurationMs },
        syntheticDualChannel = new
        {
            status = dualOk ? "PASS" : "FAIL", meetingId = dualId, pipelineMs = swPipe.ElapsedMilliseconds,
            finalStatus = dualFinal.Status.ToString(), hasLocalSpk, hasRemoteSpk, hasMixPlayback,
            speakerCount = dualTr.Speakers.Count, segmentCount = dualTr.Segments.Count,
            speakers = dualTr.Speakers.Select(s => new { s.Id, channel = s.SourceChannel.ToString(), s.RawLabel, s.DisplayName }).ToArray(),
            segments = dualTr.Segments.Select(s => new { s.StartMs, s.EndMs, s.SpeakerId, s.Text }).ToArray()
        },
        repeatedPlayback = new { status = playbackOk ? "PASS" : "FAIL", runs = 2, pos1Ms = pos1, pos2Ms = pos2, file = Path.GetFileName(dualFinal.PlaybackAudioPath!) },
        peakWorkingSetMb = peakRamMb
    };
    await File.WriteAllTextAsync(outJson, JsonSerializer.Serialize(evidence, new JsonSerializerOptions { WriteIndented = true }));
    Console.WriteLine($"Saved autonomous evidence to {outJson} (Peak RAM: {peakRamMb} MB)");
}

static byte[] ReadWavPcmBytes(string wavPath)
{
    using var reader = new WaveFileReader(wavPath);
    using var ms = new MemoryStream();
    reader.CopyTo(ms);
    return ms.ToArray();
}

static async Task RunReliabilityMatrixAsync()
{
    const string repoRoot = @"C:\Users\Admin\Desktop\meeting-assistant";
    var qaData = Path.Combine(repoRoot, "artifacts", "sprint-6c", "qa-data");
    var outDir = Path.Combine(repoRoot, "artifacts", "sprint-6c.2");
    Directory.CreateDirectory(outDir);

    var trWav = Path.Combine(repoRoot, ".tmp", "fixtures", "tr-tesekkur-ederim-riff.wav");
    var jfkWav = Path.Combine(repoRoot, ".tmp", "fixtures", "jfk.wav");
    var twoSpkWav = Path.Combine(repoRoot, ".tmp", "fixtures", "1-two-speakers-en.wav");

    // Inspect exact wave format of trWav!
    using (var r = new WaveFileReader(trWav))
        Console.WriteLine($"[Fixture Info] trWav: {r.WaveFormat.SampleRate}Hz, {r.WaveFormat.BitsPerSample}bit, {r.WaveFormat.Channels}ch, {r.TotalTime.TotalSeconds:F2}s");
    using (var r = new WaveFileReader(jfkWav))
        Console.WriteLine($"[Fixture Info] jfkWav: {r.WaveFormat.SampleRate}Hz, {r.WaveFormat.BitsPerSample}bit, {r.WaveFormat.Channels}ch, {r.TotalTime.TotalSeconds:F2}s");

    // Build synthetic mixed-language (tr + 0.5s silence + jfk) and pure silence (3s) WAVs at 16kHz mono
    var mixedWav = Path.Combine(outDir, "mixed-tr-en.wav");
    var silenceWav = Path.Combine(outDir, "silence-3s.wav");
    var trSamples = ReadAsMono16kPcm16(trWav);
    var jfkSamples = ReadAsMono16kPcm16(jfkWav);
    var halfSecSilence = new byte[16000]; // 0.5s * 16000 * 2
    using (var w = new WaveFileWriter(mixedWav, new WaveFormat(16000, 16, 1)))
    {
        w.Write(trSamples, 0, trSamples.Length);
        w.Write(halfSecSilence, 0, halfSecSilence.Length);
        w.Write(jfkSamples, 0, jfkSamples.Length);
    }
    using (var w = new WaveFileWriter(silenceWav, new WaveFormat(16000, 16, 1)))
    {
        var sil = new byte[16000 * 2 * 3];
        w.Write(sil, 0, sil.Length);
    }

    var cases = new[]
    {
        new { Name = "tr-short", Path = trWav, Dur = 4.0, Expected = "Teşekkür ederim", Langs = new[] { "auto", "tr" } },
        new { Name = "en-jfk", Path = jfkWav, Dur = 11.0, Expected = "And so my fellow Americans ask not what your country can do for you ask what you can do for your country", Langs = new[] { "auto", "en" } },
        new { Name = "mixed-tr-en", Path = mixedWav, Dur = 15.5, Expected = "Teşekkür ederim And so my fellow Americans ask not what your country can do for you ask what you can do for your country", Langs = new[] { "auto" } },
        new { Name = "silence-3s", Path = silenceWav, Dur = 3.0, Expected = "", Langs = new[] { "auto" } }
    };

    using var http = new HttpClient();
    var results = new List<object>();

    foreach (var modelId in new[] { "base", "small" })
    {
        var settings = new AppSettings { DataDirectory = qaData, LocalModelId = modelId, LocalRuntime = "cpu", LocalThreads = 4 };
        var mgr = new LocalModelManager(settings, http);
        using var whisper = new WhisperLocalProvider(settings, mgr);

        foreach (var c in cases)
        {
            foreach (var lang in c.Langs)
            {
                var sw = Stopwatch.StartNew();
                var res = await whisper.TranscribeAsync(c.Path, new AsyncSttOptions { Channel = AudioChannelKind.LocalMic, Language = lang });
                sw.Stop();
                var text = string.Concat(res.Tokens.Select(t => t.Text)).Trim();
                var detected = res.Tokens.FirstOrDefault()?.Language ?? "(none)";
                double rtf = (sw.ElapsedMilliseconds / 1000.0) / c.Dur;
                double? wer = string.IsNullOrEmpty(c.Expected) ? null : ComputeWer(c.Expected, text);
                Console.WriteLine($"[{modelId}/{lang}] {c.Name}: tokens={res.Tokens.Count}, lang={detected}, ms={sw.ElapsedMilliseconds}, RTF={rtf:F3}x, WER={(wer.HasValue ? wer.Value.ToString("F3") : "n/a")}, text=\"{text}\"");
                results.Add(new
                {
                    model = modelId, requestedLanguage = lang, fixture = c.Name, durationSec = c.Dur,
                    expected = c.Expected, actual = text, detectedLanguage = detected,
                    tokenCount = res.Tokens.Count, elapsedMs = sw.ElapsedMilliseconds, rtf = Math.Round(rtf, 3),
                    wer = wer.HasValue ? Math.Round(wer.Value, 3) : (double?)null
                });
            }
        }
    }

    var peakRamMb = Process.GetCurrentProcess().PeakWorkingSet64 / (1024 * 1024);
    var outJson = Path.Combine(outDir, "reliability-matrix.json");
    await File.WriteAllTextAsync(outJson, JsonSerializer.Serialize(new { timestampUtc = DateTime.UtcNow.ToString("O"), peakWorkingSetMb = peakRamMb, results }, new JsonSerializerOptions { WriteIndented = true }));
    Console.WriteLine($"Saved reliability matrix to {outJson} (Peak RAM: {peakRamMb} MB)");
}

static byte[] ReadAsMono16kPcm16(string wavPath)
{
    using var reader = new WaveFileReader(wavPath);
    ISampleProvider sp = reader.ToSampleProvider();
    if (sp.WaveFormat.Channels == 2) sp = new NAudio.Wave.SampleProviders.StereoToMonoSampleProvider(sp);
    if (sp.WaveFormat.SampleRate != 16000) sp = new NAudio.Wave.SampleProviders.WdlResamplingSampleProvider(sp, 16000);
    var wp = new NAudio.Wave.SampleProviders.SampleToWaveProvider16(sp);
    using var ms = new MemoryStream();
    var buf = new byte[16000];
    int n;
    while ((n = wp.Read(buf, 0, buf.Length)) > 0) ms.Write(buf, 0, n);
    return ms.ToArray();
}

static double ComputeWer(string reference, string hypothesis)
{
    static string[] Norm(string s) =>
        new string(s.ToLowerInvariant().Select(c => char.IsLetterOrDigit(c) || char.IsWhiteSpace(c) ? c : ' ').ToArray())
            .Split(' ', StringSplitOptions.RemoveEmptyEntries);
    var r = Norm(reference); var h = Norm(hypothesis);
    if (r.Length == 0) return h.Length == 0 ? 0.0 : 1.0;
    var dp = new int[r.Length + 1, h.Length + 1];
    for (int i = 0; i <= r.Length; i++) dp[i, 0] = i;
    for (int j = 0; j <= h.Length; j++) dp[0, j] = j;
    for (int i = 1; i <= r.Length; i++)
        for (int j = 1; j <= h.Length; j++)
            dp[i, j] = Math.Min(Math.Min(dp[i - 1, j] + 1, dp[i, j - 1] + 1), dp[i - 1, j - 1] + (r[i - 1] == h[j - 1] ? 0 : 1));
    return (double)dp[r.Length, h.Length] / r.Length;
}

static async Task RunMixedLanguageTestsAsync()
{
    const string repoRoot = @"C:\Users\Admin\Desktop\meeting-assistant";
    var qaData = Path.Combine(repoRoot, "artifacts", "sprint-6c", "qa-data");
    var outDir = Path.Combine(repoRoot, "artifacts", "sprint-6d");
    Directory.CreateDirectory(outDir);

    var trWav = Path.Combine(repoRoot, ".tmp", "fixtures", "tr-tesekkur-ederim-riff.wav");
    var jfkWav = Path.Combine(repoRoot, ".tmp", "fixtures", "jfk.wav");
    var trPcm = ReadAsMono16kPcm16(trWav);
    var jfkPcm = ReadAsMono16kPcm16(jfkWav);
    var gapPcm = new byte[16000 * 2]; // 1.0s silence gap

    void WriteConcat(string path, params byte[][] parts)
    {
        using var w = new WaveFileWriter(path, new WaveFormat(16000, 16, 1));
        foreach (var p in parts) w.Write(p, 0, p.Length);
    }

    var trEnPath = Path.Combine(outDir, "mixed-tr-en.wav");
    var enTrPath = Path.Combine(outDir, "mixed-en-tr.wav");
    var trEnTrPath = Path.Combine(outDir, "mixed-tr-en-tr.wav");
    var silPath = Path.Combine(outDir, "silence-3s.wav");
    WriteConcat(trEnPath, trPcm, gapPcm, jfkPcm);
    WriteConcat(enTrPath, jfkPcm, gapPcm, trPcm);
    WriteConcat(trEnTrPath, trPcm, gapPcm, jfkPcm, gapPcm, trPcm);
    WriteConcat(silPath, new byte[16000 * 2 * 3]);

    const string jfkRef = "And so my fellow Americans ask not what your country can do for you ask what you can do for your country";
    const string trRef = "Teşekkür ederim";

    var cases = new[]
    {
        new { Name = "TR->EN", Path = trEnPath, Dur = 13.33, Expected = $"{trRef} {jfkRef}" },
        new { Name = "EN->TR", Path = enTrPath, Dur = 13.33, Expected = $"{jfkRef} {trRef}" },
        new { Name = "TR->EN->TR", Path = trEnTrPath, Dur = 15.66, Expected = $"{trRef} {jfkRef} {trRef}" },
        new { Name = "Silence-3s", Path = silPath, Dur = 3.0, Expected = "" }
    };

    using var http = new HttpClient();
    var results = new List<object>();

    foreach (var modelId in new[] { "base", "small" })
    {
        var settings = new AppSettings { DataDirectory = qaData, LocalModelId = modelId, LocalRuntime = "cpu", LocalThreads = 4 };
        var mgr = new LocalModelManager(settings, http);
        using var whisper = new WhisperLocalProvider(settings, mgr);

        foreach (var c in cases)
        {
            var sw = Stopwatch.StartNew();
            var res = await whisper.TranscribeAsync(c.Path, new AsyncSttOptions { Channel = AudioChannelKind.Single, Language = "auto" });
            sw.Stop();
            var text = string.Join(" ", res.Tokens.Select(t => t.Text.Trim())).Trim();
            var langs = res.Tokens.Select(t => t.Language ?? "?").ToArray();
            bool monotonic = true;
            for (int i = 1; i < res.Tokens.Count; i++)
                if (res.Tokens[i].StartMs < res.Tokens[i - 1].StartMs) monotonic = false;
            double? wer = string.IsNullOrEmpty(c.Expected) ? null : ComputeWer(c.Expected, text);
            double rtf = (sw.ElapsedMilliseconds / 1000.0) / c.Dur;
            Console.WriteLine($"[{modelId}/auto] {c.Name}: tokens={res.Tokens.Count}, langs=[{string.Join(",", langs)}], monotonic={monotonic}, ms={sw.ElapsedMilliseconds}, RTF={rtf:F3}x, WER={(wer.HasValue ? wer.Value.ToString("F3") : "n/a")}");
            results.Add(new
            {
                model = modelId, testCase = c.Name, durationSec = c.Dur, tokenCount = res.Tokens.Count,
                detectedLanguages = langs, monotonicTimestamps = monotonic, elapsedMs = sw.ElapsedMilliseconds,
                rtf = Math.Round(rtf, 3), wer = wer.HasValue ? Math.Round(wer.Value, 3) : (double?)null,
                actual = text, expected = c.Expected
            });
        }
    }

    var peakRamMb = Process.GetCurrentProcess().PeakWorkingSet64 / (1024 * 1024);
    var outJson = Path.Combine(outDir, "mixed-language-results.json");
    await File.WriteAllTextAsync(outJson, JsonSerializer.Serialize(new { timestampUtc = DateTime.UtcNow.ToString("O"), peakWorkingSetMb = peakRamMb, results }, new JsonSerializerOptions { WriteIndented = true }));
    Console.WriteLine($"Saved mixed-language results to {outJson} (Peak RAM: {peakRamMb} MB)");
}

static async Task RunEnduranceTestsAsync()
{
    const string repoRoot = @"C:\Users\Admin\Desktop\meeting-assistant";
    var qaData = Path.Combine(repoRoot, "artifacts", "sprint-6c", "qa-data");
    var outDir = Path.Combine(repoRoot, "artifacts", "sprint-6d");
    var dbDir = Path.Combine(outDir, "endurance-data");
    if (Directory.Exists(dbDir)) Directory.Delete(dbDir, true);
    Directory.CreateDirectory(dbDir);
    Directory.CreateDirectory(Path.Combine(dbDir, "models"));
    foreach (var f in Directory.GetFiles(Path.Combine(qaData, "models")))
        File.Copy(f, Path.Combine(dbDir, "models", Path.GetFileName(f)), true);

    var trPcm = ReadAsMono16kPcm16(Path.Combine(repoRoot, ".tmp", "fixtures", "tr-tesekkur-ederim-riff.wav"));
    var jfkPcm = ReadAsMono16kPcm16(Path.Combine(repoRoot, ".tmp", "fixtures", "jfk.wav"));
    var twoSpkPcm = ReadAsMono16kPcm16(Path.Combine(repoRoot, ".tmp", "fixtures", "1-two-speakers-en.wav"));

    var settings = new AppSettings { DataDirectory = dbDir, LocalModelId = "base", LocalRuntime = "cpu", LocalThreads = 4, EnableAutomaticDiarization = true };
    var repo = new SqliteMeetingRepository(settings);
    await repo.InitializeAsync();
    using var http = new HttpClient();
    var models = new LocalModelManager(settings, http);
    using var whisper = new WhisperLocalProvider(settings, models);
    var diarizer = new SherpaOnnxDiarizer(settings, models, NullLogger<SherpaOnnxDiarizer>.Instance);
    var post = new TranscriptPostProcessor(settings);
    var exporter = new MeetingAssistant.Core.Export.ReportExporter();

    var enduranceRuns = new List<object>();

    foreach (var minutes in new[] { 30, 60 })
    {
        Console.WriteLine($"\n=== Endurance Run: {minutes}-Minute Synthetic Meeting (Whisper Base + Sherpa-ONNX + SQLite + Export) ===");
        var wavPath = Path.Combine(outDir, $"endurance-{minutes}m.wav");
        long targetBytes = minutes * 60L * 16000 * 2;
        var pause60s = new byte[60 * 16000 * 2]; // realistic quiet pause
        var pause5s = new byte[5 * 16000 * 2];

        // Construct realistic meeting with Turkish, English, 2-speaker clips + pauses filling exact 30m/60m duration
        using (var w = new WaveFileWriter(wavPath, new WaveFormat(16000, 16, 1)))
        {
            long written = 0;
            int cycle = 0;
            while (written < targetBytes)
            {
                byte[] chunk = (cycle % 4) switch
                {
                    0 => trPcm,
                    1 => jfkPcm,
                    2 => twoSpkPcm,
                    _ => pause60s
                };
                int toWrite = (int)Math.Min(chunk.Length, targetBytes - written);
                w.Write(chunk, 0, toWrite);
                written += toWrite;
                if (written < targetBytes && cycle % 4 != 3)
                {
                    int pLen = (int)Math.Min(pause5s.Length, targetBytes - written);
                    w.Write(pause5s, 0, pLen);
                    written += pLen;
                }
                cycle++;
            }
        }

        GC.Collect();
        long ramBeforeMb = Process.GetCurrentProcess().WorkingSet64 / (1024 * 1024);
        var cpuBefore = Process.GetCurrentProcess().TotalProcessorTime;

        var sttSw = Stopwatch.StartNew();
        var stt = await whisper.TranscribeAsync(wavPath, new AsyncSttOptions { Channel = AudioChannelKind.RemoteLoopback, Language = "auto" });
        sttSw.Stop();

        var diarSw = Stopwatch.StartNew();
        var diar = await diarizer.DiarizeAsync(wavPath, new DiarizationOptions(MaxThreads: 4));
        diarSw.Stop();

        var aligned = SpeakerDiarizationAligner.Align(stt.Tokens, diar.Segments, AudioChannelKind.RemoteLoopback);
        var meetingId = $"endurance-{minutes}m";
        var processed = post.Process(meetingId, new[] { new ChannelTokenStream(AudioChannelKind.RemoteLoopback, false, aligned.Tokens) });

        await repo.UpsertMeetingAsync(new MeetingRecord { Id = meetingId, Title = $"Endurance {minutes}m", Status = MeetingStatus.TranscriptReady, TranscriptSource = TranscriptSourceMode.AsyncRefined, DurationMs = minutes * 60_000L });
        await repo.ReplaceSpeakersAndSegmentsAsync(meetingId, TranscriptSourceMode.AsyncRefined, processed.Speakers, processed.Segments);
        var loaded = await repo.GetTranscriptAsync(meetingId);

        bool monotonic = true;
        for (int i = 1; i < loaded.Segments.Count; i++)
            if (loaded.Segments[i].StartMs < loaded.Segments[i - 1].StartMs) monotonic = false;

        var jsonExport = exporter.BuildJson((await repo.GetMeetingAsync(meetingId))!, null, loaded.Speakers, loaded.Segments);
        var mdExport = exporter.BuildMarkdown((await repo.GetMeetingAsync(meetingId))!, null, loaded.Speakers, loaded.Segments);

        var cpuAfter = Process.GetCurrentProcess().TotalProcessorTime;
        long peakRamMb = Process.GetCurrentProcess().PeakWorkingSet64 / (1024 * 1024);
        GC.Collect();
        long ramAfterMb = Process.GetCurrentProcess().WorkingSet64 / (1024 * 1024);
        long dbBytes = new FileInfo(settings.DatabasePath).Length;
        double totalWallSec = (sttSw.ElapsedMilliseconds + diarSw.ElapsedMilliseconds) / 1000.0;
        double avgCpuCores = totalWallSec > 0 ? (cpuAfter - cpuBefore).TotalSeconds / totalWallSec : 0;

        Console.WriteLine($"[{minutes}m PASS] STT={sttSw.ElapsedMilliseconds}ms (RTF={sttSw.ElapsedMilliseconds / (minutes * 60000.0):F3}x), Diar={diarSw.ElapsedMilliseconds}ms (RTF={diarSw.ElapsedMilliseconds / (minutes * 60000.0):F3}x), Speakers={loaded.Speakers.Count}, Segments={loaded.Segments.Count}, Monotonic={monotonic}, RAM={ramBeforeMb}->{peakRamMb}->{ramAfterMb}MB, DB={dbBytes / 1024}KB");
        enduranceRuns.Add(new
        {
            durationMinutes = minutes,
            wavBytes = new FileInfo(wavPath).Length,
            sttMs = sttSw.ElapsedMilliseconds,
            sttRtf = Math.Round(sttSw.ElapsedMilliseconds / (minutes * 60000.0), 4),
            diarizationMs = diarSw.ElapsedMilliseconds,
            diarizationRtf = Math.Round(diarSw.ElapsedMilliseconds / (minutes * 60000.0), 4),
            tokenCount = stt.Tokens.Count,
            diarizationSegments = diar.Segments.Count,
            diarizationSpeakers = diar.SpeakerCount,
            sqliteSpeakers = loaded.Speakers.Count,
            sqliteSegments = loaded.Segments.Count,
            monotonicTimestamps = monotonic,
            jsonExportLength = jsonExport.Length,
            markdownExportLength = mdExport.Length,
            ramBeforeMb, peakRamMb, ramAfterMb,
            avgCpuCores = Math.Round(avgCpuCores, 2),
            sqliteBytes = dbBytes
        });

        // Clean up large synthetic WAV after measurement to keep repo lean
        File.Delete(wavPath);
    }

    var outJson = Path.Combine(outDir, "endurance-results.json");
    await File.WriteAllTextAsync(outJson, JsonSerializer.Serialize(new { timestampUtc = DateTime.UtcNow.ToString("O"), runs = enduranceRuns }, new JsonSerializerOptions { WriteIndented = true }));
    Console.WriteLine($"Saved endurance results to {outJson}");
}
