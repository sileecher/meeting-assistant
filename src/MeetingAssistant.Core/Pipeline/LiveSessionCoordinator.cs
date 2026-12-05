using System.Collections.Concurrent;
using System.Text;
using MeetingAssistant.Core.Audio;
using MeetingAssistant.Core.Config;
using MeetingAssistant.Core.Data;
using MeetingAssistant.Core.Models;
using MeetingAssistant.Core.Providers;
using Microsoft.Extensions.Logging;

namespace MeetingAssistant.Core.Pipeline;

public sealed record LiveCaptionDraftEvent(
    AudioChannelKind Channel,
    string SpeakerLabel,
    string OriginalLanguage,
    string DraftOriginalText,
    string DraftTranslatedText);

public sealed record LiveCaptionFinalEvent(
    long SegmentId,
    AudioChannelKind Channel,
    string SpeakerName,
    long StartMs,
    long EndMs,
    string OriginalLanguage,
    string OriginalText,
    string? TranslatedText);

/// <summary>
/// Coordinates 1 or 2 real-time Soniox stt-rt-v6 streams during a live meeting.
/// Strictly separates ephemeral provisional tokens (is_final=false) from committed utterances
/// (is_final=true / endpoint) so SOV/SVO Turkish-English captions never corrupt SQLite or TTS.
/// </summary>
public sealed class LiveSessionCoordinator : IAsyncDisposable
{
    private readonly AppSettings _settings;
    private readonly IMeetingRepository _repository;
    private readonly Func<IRealtimeTranslationProvider> _providerFactory;
    private readonly SileroVadProcessor _vadProcessor;
    private readonly ILogger<LiveSessionCoordinator> _logger;

    private readonly ConcurrentDictionary<AudioChannelKind, IRealtimeTranslationProvider> _streams = new();
    private readonly ConcurrentDictionary<AudioChannelKind, ChannelBufferState> _buffers = new();
    private readonly ConcurrentDictionary<string, SpeakerRecord> _speakers = new();

    private LiveMicVadGate? _localMicVadGate;
    private string? _meetingId;
    private bool _localMultiSpeaker;
    private int _seqCounter;
    private readonly object _pendingLock = new();
    private readonly HashSet<Task> _pendingCommits = new();
    private bool _acceptTokens;

    public event EventHandler<LiveCaptionDraftEvent>? DraftUpdated;
    public event EventHandler<LiveCaptionFinalEvent>? FinalCommitted;
    public event EventHandler<string>? StatusMessage;

    public LiveSessionCoordinator(
        AppSettings settings,
        IMeetingRepository repository,
        Func<IRealtimeTranslationProvider> providerFactory,
        SileroVadProcessor vadProcessor,
        ILogger<LiveSessionCoordinator> logger)
    {
        _settings = settings;
        _repository = repository;
        _providerFactory = providerFactory;
        _vadProcessor = vadProcessor;
        _logger = logger;
    }

    public async Task StartAsync(
        MeetingRecord meeting,
        StructuredGlossary? glossary,
        CancellationToken ct = default)
    {
        _meetingId = meeting.Id;
        lock (_pendingLock) _acceptTokens = true;
        _lastCommit = Task.CompletedTask;
        _localMultiSpeaker = meeting.LocalMultiSpeaker;
        _seqCounter = 0;
        _speakers.Clear();
        _buffers.Clear();

        if (_settings.EnableLiveMicVadGate)
        {
            _localMicVadGate = new LiveMicVadGate(
                _vadProcessor,
                _settings.LiveVadThreshold,
                chunkDurationMs: 100,
                preRollMs: _settings.LiveVadPreRollMs,
                hangoverMs: _settings.LiveVadHangoverMs);
        }

        if (meeting.CaptureMode is CaptureMode.DualLoopbackAndMic or CaptureMode.LoopbackOnly)
        {
            await StartStreamAsync(AudioChannelKind.RemoteLoopback, diarization: true, meeting, glossary, ct)
                .ConfigureAwait(false);
        }

        if (meeting.CaptureMode is CaptureMode.DualLoopbackAndMic or CaptureMode.MicOnly)
        {
            var ch = meeting.CaptureMode == CaptureMode.MicOnly ? AudioChannelKind.Single : AudioChannelKind.LocalMic;
            bool enableDiarization = meeting.CaptureMode == CaptureMode.MicOnly || meeting.LocalMultiSpeaker;
            await StartStreamAsync(ch, diarization: enableDiarization, meeting, glossary, ct)
                .ConfigureAwait(false);
        }
    }

    private async Task StartStreamAsync(
        AudioChannelKind channel,
        bool diarization,
        MeetingRecord meeting,
        StructuredGlossary? glossary,
        CancellationToken ct)
    {
        var client = _providerFactory();
        _buffers[channel] = new ChannelBufferState();
        _streams[channel] = client;

        client.TokenBatchReceived += OnTokenBatchReceived;
        client.ConnectionStateChanged += (_, st) => StatusMessage?.Invoke(this,
            AppText.Format("LiveConnectionState", AppText.Channel(channel), AppText.Get("Connection" + st)));
        client.ErrorOccurred += (_, err) => StatusMessage?.Invoke(this, AppText.Format("LiveConnectionError", AppText.Channel(channel), err));

        var opts = new RealtimeSessionOptions
        {
            Channel = channel,
            EnableSpeakerDiarization = diarization,
            EnableLanguageIdentification = true,
            EnableEndpointDetection = true,
            MaxEndpointDelayMs = _settings.MaxEndpointDelayMs,
            EnableTwoWayTranslation = meeting.LiveTranslationEnabled,
            LanguageA = "tr",
            LanguageB = "en",
            Glossary = glossary
        };

        await client.ConnectAsync(opts, ct).ConfigureAwait(false);
    }

    public async Task FeedAudioChunkAsync(AudioChunk chunk, CancellationToken ct = default)
    {
        if (!_streams.TryGetValue(chunk.Channel, out var client))
            return;

        if (chunk.Channel == AudioChannelKind.LocalMic && _localMicVadGate is not null)
        {
            var decision = _localMicVadGate.ProcessChunk(chunk.Pcm16kMonoBytes);
            if (!decision.ShouldSendAudio)
                return;

            foreach (var frame in decision.FramesToEmit)
                await client.SendAudioAsync(frame, ct).ConfigureAwait(false);

            if (decision.SpeechJustEnded)
                await client.SendFinalizeAsync(ct).ConfigureAwait(false);

            return;
        }

        await client.SendAudioAsync(chunk.Pcm16kMonoBytes, ct).ConfigureAwait(false);
    }

    private void OnTokenBatchReceived(object? sender, RealtimeTokenBatch batch)
    {
        if (!_buffers.TryGetValue(batch.Channel, out var state))
            return;

        LiveCaptionDraftEvent? draftToEmit = null;
        var commits = new List<CommittedDraft>();

        lock (state.Sync)
        {
            var draftOrig = new StringBuilder();
            var draftTrans = new StringBuilder();

            foreach (var tok in batch.Tokens)
            {
                if (tok.IsFinal && !tok.IsEndpoint && tok.StartMs.HasValue && tok.EndMs.HasValue &&
                    !state.SeenFinalTokens.Add(tok))
                    continue;
                if (tok.IsFinal && !tok.IsEndpoint && tok.TranslationStatus != TranslationTokenStatus.Translation &&
                    state.HasFinalContent && !string.IsNullOrWhiteSpace(tok.Speaker) &&
                    !string.Equals(tok.Speaker, state.CurrentSpeaker, StringComparison.Ordinal))
                {
                    if (state.FlushFinal(batch.Channel) is { } turn) commits.Add(turn);
                }
                if (!string.IsNullOrWhiteSpace(tok.Speaker))
                    state.CurrentSpeaker = tok.Speaker;
                if (!string.IsNullOrWhiteSpace(tok.Language) && tok.TranslationStatus != TranslationTokenStatus.Translation)
                    state.OriginalLanguage = tok.Language;

                if (tok.IsEndpoint)
                {
                    if (state.FlushFinal(batch.Channel) is { } utterance) commits.Add(utterance);
                    continue;
                }

                if (tok.IsFinal)
                {
                    if (tok.TranslationStatus == TranslationTokenStatus.Translation)
                    {
                        state.FinalTranslation.Append(tok.Text);
                    }
                    else
                    {
                        state.OriginalTokens.Add(tok with
                        {
                            StartMs = Math.Max(0, tok.StartMs ?? state.EndMs ?? 0),
                            EndMs = Math.Max(0, tok.EndMs ?? tok.StartMs ?? state.EndMs ?? 0)
                        });
                        if (tok.StartMs.HasValue)
                            state.StartMs = Math.Min(state.StartMs ?? long.MaxValue, Math.Max(0, tok.StartMs.Value));
                        if (tok.EndMs.HasValue)
                            state.EndMs = Math.Max(state.EndMs ?? 0, tok.EndMs.Value);
                        state.FinalOriginal.Append(tok.Text);
                    }
                }
                else
                {
                    if (tok.TranslationStatus == TranslationTokenStatus.Translation)
                        draftTrans.Append(tok.Text);
                    else
                        draftOrig.Append(tok.Text);
                }
            }

            if (batch.Finished && state.HasFinalContent)
            {
                if (state.FlushFinal(batch.Channel) is { } last) commits.Add(last);
            }

            var speakerLabel = ResolveDisplaySpeakerName(batch.Channel, state.CurrentSpeaker);
            var combinedOrig = (state.FinalOriginal.ToString() + draftOrig.ToString()).Trim();
            var combinedTrans = (state.FinalTranslation.ToString() + draftTrans.ToString()).Trim();

            if (!string.IsNullOrEmpty(combinedOrig) || !string.IsNullOrEmpty(combinedTrans))
            {
                draftToEmit = new LiveCaptionDraftEvent(
                    batch.Channel,
                    speakerLabel,
                    state.OriginalLanguage,
                    combinedOrig,
                    combinedTrans);
            }
        }

        if (draftToEmit is not null)
            DraftUpdated?.Invoke(this, draftToEmit);

        foreach (var toCommit in commits)
        {
            lock (_pendingLock)
            {
                if (!_acceptTokens || _meetingId is null) return;
                // Serialize durable commits so speaker statistics and sequence IDs
                // cannot race when several utterances arrive in the same frame.
                var task = PersistAfterAsync(_lastCommit, toCommit, _meetingId);
                _lastCommit = task;
                _pendingCommits.Add(task);
                _ = task.ContinueWith(completed =>
                {
                    lock (_pendingLock) _pendingCommits.Remove(completed);
                }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            }
        }
    }

    private Task _lastCommit = Task.CompletedTask;

    private async Task PersistAfterAsync(Task previous, CommittedDraft committed, string meetingId)
    {
        await previous.ConfigureAwait(false);
        await PersistAndEmitFinalAsync(committed, meetingId).ConfigureAwait(false);
    }

    private async Task PersistAndEmitFinalAsync(CommittedDraft committed, string meetingId)
    {
        if (string.IsNullOrWhiteSpace(meetingId) || string.IsNullOrWhiteSpace(committed.OriginalText))
            return;

        try
        {
            var rawLabel = committed.Channel == AudioChannelKind.LocalMic && !_localMultiSpeaker
                ? "local_user"
                : $"speaker_{committed.RawSpeaker ?? "1"}";

            var speakerKey = $"{committed.Channel}:{rawLabel}";
            var speaker = _speakers.GetOrAdd(speakerKey, _ => new SpeakerRecord
            {
                Id = Guid.NewGuid().ToString("N"),
                MeetingId = meetingId,
                SourceChannel = committed.Channel,
                RawLabel = rawLabel,
                DisplayName = ResolveDisplaySpeakerName(committed.Channel, committed.RawSpeaker)
            });

            speaker.SegmentCount++;
            speaker.TotalDurationMs += Math.Max(0, committed.EndMs - committed.StartMs);

            var seg = new TranscriptSegment
            {
                MeetingId = meetingId,
                SpeakerId = speaker.Id,
                SourceMode = TranscriptSourceMode.Realtime,
                SeqNo = Interlocked.Increment(ref _seqCounter),
                StartMs = committed.StartMs,
                EndMs = committed.EndMs,
                PrimaryLanguage = committed.OriginalLanguage,
                LanguagesJson = $"[\"{committed.OriginalLanguage}\"]",
                Text = committed.OriginalText
            };

            SegmentTranslation? trans = null;
            if (!string.IsNullOrWhiteSpace(committed.TranslatedText))
            {
                var targetLang = string.Equals(committed.OriginalLanguage, "tr", StringComparison.OrdinalIgnoreCase) ? "en" : "tr";
                trans = new SegmentTranslation
                {
                    TargetLang = targetLang,
                    TranslatedText = committed.TranslatedText,
                    Provider = "soniox_rt_v6"
                };
            }

            long segId = await _repository.InsertRealtimeSegmentAsync(speaker, seg, trans).ConfigureAwait(false);

            FinalCommitted?.Invoke(this, new LiveCaptionFinalEvent(
                segId,
                committed.Channel,
                speaker.DisplayName,
                seg.StartMs,
                seg.EndMs,
                seg.PrimaryLanguage,
                seg.Text,
                trans?.TranslatedText));
        }
        catch (Exception ex)
        {
            _logger.LogError("Failed to persist live finalized caption ({FailureType}).", ex.GetType().Name);
            StatusMessage?.Invoke(this, AppText.Get("Transcription.ServiceFailure"));
        }
    }

    private string ResolveDisplaySpeakerName(AudioChannelKind channel, string? rawSpeaker)
    {
        if (channel == AudioChannelKind.LocalMic && !_localMultiSpeaker)
            return _settings.LocalUserDisplayName;

        var label = string.IsNullOrWhiteSpace(rawSpeaker) ? "1" : rawSpeaker;
        return channel == AudioChannelKind.RemoteLoopback ? AppText.FormatFor("tr-TR", "Message053", (label)) : AppText.FormatFor("tr-TR", "Message054", (label));
    }

    public async Task StopAsync()
    {
        foreach (var (channel, client) in _streams)
        {
            try { await client.DisconnectAsync().ConfigureAwait(false); }
            catch (Exception ex) { _logger.LogWarning(ex, "Live disconnect failed"); }
            // Preserve final speech even if the endpoint/finished frame was lost.
            OnTokenBatchReceived(this, new RealtimeTokenBatch(channel, [], true));
            client.TokenBatchReceived -= OnTokenBatchReceived;
            try { await client.DisposeAsync().ConfigureAwait(false); }
            catch (Exception ex) { _logger.LogWarning(ex, "Live stream disposal failed"); }
        }
        lock (_pendingLock) _acceptTokens = false;
        _streams.Clear();
        Task[] pending;
        lock (_pendingLock) pending = _pendingCommits.ToArray();
        await Task.WhenAll(pending).ConfigureAwait(false);
        _meetingId = null;
        _localMicVadGate?.Reset();
    }

    public ValueTask DisposeAsync() => new(StopAsync());

    private sealed record CommittedDraft(
        AudioChannelKind Channel,
        string? RawSpeaker,
        string OriginalLanguage,
        long StartMs,
        long EndMs,
        string OriginalText,
        string TranslatedText);

    private sealed class ChannelBufferState
    {
        public object Sync { get; } = new();
        public HashSet<RealtimeToken> SeenFinalTokens { get; } = new();
        public StringBuilder FinalOriginal { get; } = new();
        public List<RealtimeToken> OriginalTokens { get; } = new();
        public StringBuilder FinalTranslation { get; } = new();
        public string? CurrentSpeaker { get; set; }
        public string OriginalLanguage { get; set; } = "tr";
        public long? StartMs { get; set; }
        public long? EndMs { get; set; }

        public bool HasFinalContent => FinalOriginal.Length > 0;

        public CommittedDraft? FlushFinal(AudioChannelKind channel)
        {
            var orig = string.Concat(OriginalTokens.OrderBy(t => t.StartMs).ThenBy(t => t.EndMs).Select(t => t.Text)).Trim();
            var trans = FinalTranslation.ToString().Trim();
            var st = StartMs ?? 0;
            var en = Math.Max(st, EndMs ?? st);
            var spk = CurrentSpeaker;
            var lang = OriginalLanguage;

            FinalOriginal.Clear();
            OriginalTokens.Clear();
            FinalTranslation.Clear();
            StartMs = null;
            EndMs = null;

            return string.IsNullOrEmpty(orig) ? null : new CommittedDraft(channel, spk, lang, st, en, orig, trans);
        }
    }
}
