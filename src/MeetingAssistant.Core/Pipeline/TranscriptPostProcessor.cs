using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using MeetingAssistant.Core.Config;
using MeetingAssistant.Core.Localization;
using MeetingAssistant.Core.Models;
using MeetingAssistant.Core.Providers;

namespace MeetingAssistant.Core.Pipeline;

public sealed record ChannelTokenStream(
    AudioChannelKind Channel,
    bool IsSingleLocalUser,
    IReadOnlyList<AsyncSttToken> Tokens);

public sealed record PostProcessedTranscript(
    IReadOnlyList<SpeakerRecord> Speakers,
    IReadOnlyList<TranscriptSegment> Segments);

/// <summary>
/// Common transcript turn builder and normalizer shared by local Whisper+Sherpa and Soniox Async paths.
/// Normalizes speaker labels through a single point, separates non-speech cues, flags review reasons,
/// preserves meaningful short votes/objections, and selects audio review excerpts.
/// </summary>
public sealed class TranscriptPostProcessor
{
    private const long MaxSegmentDurationMs = 28_000;
    private const long SentencePauseSplitMs = 1_500;
    private const long QuestionResponsePauseSplitMs = 600;
    private const long MissingSpeakerContinuationGapMs = 400;
    private const long IdealSampleMinMs = 3_000;
    private const long IdealSampleMaxMs = 5_000;

    private static readonly HashSet<string> PureFillerWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "ıı", "ııı", "ee", "eee", "aa", "aaa", "hm", "hmm", "hmmm", "mm", "mmm",
        "uh", "uhh", "um", "umm", "er", "err", "ah", "ahh", "öhö", "öhm"
    };

    private static readonly Regex StripPunctRegex = new(@"[^\p{L}\p{N}\s]", RegexOptions.Compiled);

    // Matches pure non-speech markers such as [MUSIC], [SILENCE], (applause), [BLANK_AUDIO], ♪ ... ♪.
    private static readonly Regex PureNonSpeechMarkerRegex = new(
        @"^\s*(?:(?:\[|\()\s*(?:music|müzik|silence|sessizlik|blank_audio|applause|alkış|laughter|gülme|noise|gürültü|inaudible|crosstalk|beep|tone)\s*(?:\]|\))|♪+[^♪]*♪+)\s*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex PurePunctuationRegex = new(@"^[\s\p{P}\p{S}]+$", RegexOptions.Compiled);

    private readonly AppSettings _settings;

    public TranscriptPostProcessor(AppSettings settings)
    {
        _settings = settings;
    }

    public PostProcessedTranscript Process(
        string meetingId,
        IReadOnlyList<ChannelTokenStream> channelStreams,
        double? overrideMinSpeakerTotalSec = null,
        string? runId = null)
    {
        double minSpeakerTotalMs = (overrideMinSpeakerTotalSec ?? _settings.MinSpeakerTotalSec) * 1000.0;
        var speakersByKey = new Dictionary<string, SpeakerRecord>(StringComparer.Ordinal);
        var speakerOrdinalsByChannel = new Dictionary<AudioChannelKind, int>();
        var allSegments = new List<TranscriptSegment>();

        foreach (var stream in channelStreams.OrderBy(s => s.Channel))
        {
            var rawBlocks = GroupTokensIntoSegments(meetingId, runId, stream, speakersByKey, speakerOrdinalsByChannel);
            allSegments.AddRange(rawBlocks);
        }

        // Unified chronological sort across dual channels (Remote + Local)
        allSegments = allSegments
            .OrderBy(s => s.StartMs)
            .ThenBy(s => s.EndMs)
            .ToList();

        for (int i = 0; i < allSegments.Count; i++)
        {
            allSegments[i].SeqNo = i + 1;
            if (string.IsNullOrWhiteSpace(allSegments[i].StableSegmentKey))
            {
                var keySeed = runId is null
                    ? JsonSerializer.Serialize(new object[] { meetingId, allSegments[i].SeqNo, allSegments[i].StartMs, allSegments[i].EndMs })
                    : JsonSerializer.Serialize(new object[] { meetingId, runId, allSegments[i].SeqNo, allSegments[i].StartMs, allSegments[i].EndMs });
                allSegments[i].StableSegmentKey = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(keySeed))).ToLowerInvariant()[..16];
            }
        }

        // Flag isolated fillers and pure non-speech cues without altering source text.
        // Meaningful brief votes ("Evet", "Hayır", "Katılmıyorum", "Yes", "No") are never fillers.
        foreach (var seg in allSegments)
        {
            long durMs = Math.Max(0, seg.EndMs - seg.StartMs);
            if (IsNonSpeechMarker(seg.Text))
            {
                seg.IsFiller = false;
                seg.IsExcludedFromReport = true;
                AddReviewReason(seg, SegmentReviewReason.NonSpeech);
            }
            else
            {
                seg.IsFiller = durMs <= _settings.MaxFillerDurationMs && IsPureFillerText(seg.Text);
            }
        }

        // Compute speaker stats & cleanest 3-5s voice sample
        var segmentsBySpeaker = allSegments.GroupBy(s => s.SpeakerId).ToDictionary(g => g.Key, g => g.ToList());
        foreach (var spk in speakersByKey.Values)
        {
            if (!segmentsBySpeaker.TryGetValue(spk.Id, out var spkSegs))
                continue;

            var nonFiller = spkSegs.Where(s => !s.IsFiller && !IsNonSpeechMarker(s.Text)).ToList();
            spk.SegmentCount = nonFiller.Count;
            spk.TotalDurationMs = nonFiller.Sum(s => Math.Max(0, s.EndMs - s.StartMs));

            bool isSingleLocal = spk.SourceChannel == AudioChannelKind.LocalMic
                && string.Equals(spk.RawLabel, SpeakerLabelNormalizer.LocalUserRawLabel, StringComparison.Ordinal);
            bool isUnknown = SpeakerLabelNormalizer.IsUnknownLabel(spk.RawLabel);
            bool isShortCandidate = !isSingleLocal && !isUnknown && spk.TotalDurationMs < minSpeakerTotalMs;

            // Unknown speakers ALWAYS require review regardless of total speaking time (> 8s included).
            // Short speakers are flagged for review but retained in transcript so brief votes are never lost.
            spk.NeedsReview = isUnknown || isShortCandidate;

            if (isShortCandidate)
            {
                foreach (var seg in nonFiller)
                    AddReviewReason(seg, SegmentReviewReason.BackgroundCandidate);
            }

            // Pick cleanest 3-5s continuous sample for Speaker Mapping audio preview
            var bestSample = nonFiller
                .OrderByDescending(s =>
                {
                    long d = s.EndMs - s.StartMs;
                    return d >= IdealSampleMinMs && d <= IdealSampleMaxMs ? 1_000_000L + d : d;
                })
                .FirstOrDefault();

            if (bestSample is not null)
            {
                spk.SampleStartMs = bestSample.StartMs;
                spk.SampleEndMs = Math.Min(bestSample.EndMs, bestSample.StartMs + IdealSampleMaxMs);
            }
        }

        var orderedSpeakers = speakersByKey.Values
            .OrderBy(s => s.NeedsReview)
            .ThenByDescending(s => s.TotalDurationMs)
            .ToList();

        return new PostProcessedTranscript(orderedSpeakers, allSegments);
    }

    private List<TranscriptSegment> GroupTokensIntoSegments(
        string meetingId,
        string? runId,
        ChannelTokenStream stream,
        Dictionary<string, SpeakerRecord> speakersByKey,
        Dictionary<AudioChannelKind, int> speakerOrdinalsByChannel)
    {
        var result = new List<TranscriptSegment>();
        if (stream.Tokens.Count == 0)
            return result;

        var sb = new StringBuilder();
        var langCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var segmentReasons = new SortedSet<SegmentReviewReason>();
        var segmentSourceTokens = new List<object>();
        string? currentNormalizedSpeaker = null;
        bool currentIsNonSpeech = false;
        bool currentHasSpeakerChangeHint = false;
        long segStartMs = 0;
        long segEndMs = 0;

        void Flush()
        {
            var text = sb.ToString().Trim();
            if (string.IsNullOrEmpty(text))
            {
                sb.Clear();
                langCounts.Clear();
                segmentReasons.Clear();
                segmentSourceTokens.Clear();
                currentHasSpeakerChangeHint = false;
                return;
            }

            var rawLabel = SpeakerLabelNormalizer.NormalizeRawLabel(currentNormalizedSpeaker, stream.IsSingleLocalUser);
            var spkKey = $"{stream.Channel}:{rawLabel}";
            if (!speakersByKey.TryGetValue(spkKey, out var spk))
            {
                int ordinal = 0;
                if (!stream.IsSingleLocalUser && !SpeakerLabelNormalizer.IsUnknownLabel(rawLabel))
                {
                    speakerOrdinalsByChannel.TryGetValue(stream.Channel, out int currentOrd);
                    ordinal = currentOrd + 1;
                    speakerOrdinalsByChannel[stream.Channel] = ordinal;
                }

                var idSeed = runId is null
                    ? JsonSerializer.Serialize(new[] { meetingId, spkKey })
                    : JsonSerializer.Serialize(new[] { meetingId, runId, spkKey });

                spk = new SpeakerRecord
                {
                    Id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(idSeed))).ToLowerInvariant(),
                    MeetingId = meetingId,
                    SourceChannel = stream.Channel,
                    RawLabel = rawLabel,
                    AutomaticRawLabel = rawLabel,
                    RunId = runId,
                    DisplayName = SpeakerLabelNormalizer.BuildDisplayName(
                        rawLabel,
                        stream.Channel,
                        ordinal,
                        stream.IsSingleLocalUser,
                        _settings.LocalUserDisplayName,
                        _settings.ApplicationLanguage)
                };
                speakersByKey[spkKey] = spk;
            }

            if (SpeakerLabelNormalizer.IsUnknownLabel(rawLabel))
                segmentReasons.Add(SegmentReviewReason.UnknownSpeaker);

            var primaryLang = langCounts.OrderByDescending(kv => kv.Value).Select(kv => kv.Key).FirstOrDefault() ?? "und";
            var langsJson = JsonSerializer.Serialize(langCounts.Keys.Distinct(StringComparer.OrdinalIgnoreCase).ToList());
            var reasonsJson = segmentReasons.Count == 0
                ? "[]"
                : JsonSerializer.Serialize(segmentReasons.ToArray());
            var sourceTokensJson = segmentSourceTokens.Count == 0
                ? "[]"
                : JsonSerializer.Serialize(segmentSourceTokens);

            result.Add(new TranscriptSegment
            {
                MeetingId = meetingId,
                SpeakerId = spk.Id,
                SourceMode = TranscriptSourceMode.AsyncRefined,
                StartMs = segStartMs,
                EndMs = Math.Max(segStartMs, segEndMs),
                PrimaryLanguage = primaryLang,
                LanguagesJson = langsJson,
                Text = text,
                RunId = runId,
                ReviewReasonsJson = reasonsJson,
                SourceTokensJson = sourceTokensJson
            });

            sb.Clear();
            langCounts.Clear();
            segmentReasons.Clear();
            segmentSourceTokens.Clear();
            currentHasSpeakerChangeHint = false;
        }

        var seen = new HashSet<(string Text, long StartMs, long EndMs, string? Speaker, string? Language)>();
        var orderedTokens = stream.Tokens
            .Select((t, idx) => (Token: t with
            {
                StartMs = Math.Max(0, t.StartMs),
                EndMs = Math.Max(Math.Max(0, t.StartMs), t.EndMs)
            }, OriginalIndex: idx))
            .OrderBy(x => x.Token.StartMs)
            .ThenBy(x => x.Token.EndMs)
            .ThenBy(x => x.Token.Sequence ?? int.MaxValue)
            .ThenBy(x => x.OriginalIndex)
            .Select(x => x.Token);

        int emittedSeq = 0;
        foreach (var rawTok in orderedTokens)
        {
            // Do not deduplicate untimed punctuation/whitespace: repeated subwords
            // with no timing can be meaningful. Exact timed repeats are safe to drop.
            if (rawTok.EndMs > rawTok.StartMs && !seen.Add((rawTok.Text, rawTok.StartMs, rawTok.EndMs, rawTok.Speaker, rawTok.Language)))
                continue;
            var tok = rawTok.Sequence.HasValue ? rawTok : rawTok with { Sequence = emittedSeq };
            emittedSeq++;

            bool tokIsNonSpeech = IsNonSpeechMarker(tok.Text);
            bool tokIsPurePunct = PurePunctuationRegex.IsMatch(tok.Text);
            long pauseSincePrev = sb.Length > 0 ? tok.StartMs - segEndMs : 0;
            bool prevEndsWithSentencePunct = sb.Length > 0 && EndsWithSentencePunctuation(sb);
            bool prevEndsWithQuestion = sb.Length > 0 && EndsWithQuestionMark(sb);

            string tokSpeaker;
            if (stream.IsSingleLocalUser)
            {
                tokSpeaker = SpeakerLabelNormalizer.LocalUserRawLabel;
            }
            else if (string.IsNullOrWhiteSpace(tok.Speaker))
            {
                // Attach missing-speaker punctuation/continuation subwords to the ongoing utterance,
                // but NEVER silently glue a new sentence with missing speaker onto the previous speaker.
                bool canInherit = sb.Length > 0
                    && !currentIsNonSpeech
                    && !tokIsNonSpeech
                    && (tokIsPurePunct || (!prevEndsWithSentencePunct && pauseSincePrev < MissingSpeakerContinuationGapMs));

                tokSpeaker = canInherit
                    ? (currentNormalizedSpeaker ?? SpeakerLabelNormalizer.UnknownRawLabel)
                    : SpeakerLabelNormalizer.UnknownRawLabel;
            }
            else
            {
                tokSpeaker = SpeakerLabelNormalizer.NormalizeRawLabel(tok.Speaker, isSingleLocalUser: false);
            }

            bool tokHasSpeakerChangeHint = tok.ReviewHints?.Contains(SegmentReviewReason.PossibleSpeakerChange) == true
                || tok.ReviewHints?.Contains(SegmentReviewReason.OverlappingSpeech) == true;

            if (sb.Length == 0)
            {
                currentNormalizedSpeaker = tokSpeaker;
                currentIsNonSpeech = tokIsNonSpeech;
                segStartMs = tok.StartMs;
                segEndMs = tok.EndMs;
            }
            else
            {
                bool speakerChanged = !string.Equals(tokSpeaker, currentNormalizedSpeaker, StringComparison.Ordinal);
                bool nonSpeechBoundary = tokIsNonSpeech != currentIsNonSpeech;
                long currentDurMs = tok.EndMs - segStartMs;

                // Split question -> response boundary when diarization signals a possible change or there is a clear turn pause.
                // Do NOT force-split a single consistent speaker saying "Neden? Çünkü..." back-to-back with no diarization cue.
                bool questionTurnBoundary = prevEndsWithQuestion
                    && !tokIsPurePunct
                    && (tokHasSpeakerChangeHint || currentHasSpeakerChangeHint || pauseSincePrev >= QuestionResponsePauseSplitMs);

                // Never break inside a word (explicit Subword token with no leading whitespace and tiny gap)
                // or immediately before standalone punctuation when speaker and speech-type are unchanged.
                bool isMidWordContinuation = tok.TimingPrecision == TokenTimingPrecision.Subword
                    && pauseSincePrev < 250
                    && tok.Text.Length > 0
                    && !char.IsWhiteSpace(tok.Text[0])
                    && sb.Length > 0
                    && !char.IsWhiteSpace(sb[^1]);
                bool allowSoftBoundarySplit = !tokIsPurePunct && !isMidWordContinuation;

                if (speakerChanged ||
                    nonSpeechBoundary ||
                    (allowSoftBoundarySplit && (
                        questionTurnBoundary ||
                        pauseSincePrev >= SentencePauseSplitMs ||
                        (prevEndsWithSentencePunct && currentDurMs >= MaxSegmentDurationMs) ||
                        currentDurMs >= MaxSegmentDurationMs + 6_000)))
                {
                    Flush();
                    currentNormalizedSpeaker = tokSpeaker;
                    currentIsNonSpeech = tokIsNonSpeech;
                    segStartMs = tok.StartMs;
                    segEndMs = tok.EndMs;

                    if (questionTurnBoundary && !speakerChanged)
                        segmentReasons.Add(SegmentReviewReason.PossibleSpeakerChange);
                }
            }

            // Preserve source whitespace and subwords verbatim.
            sb.Append(tok.Text);
            segEndMs = Math.Max(segEndMs, tok.EndMs);

            if (tok.ReviewHints is { Count: > 0 })
            {
                foreach (var hint in tok.ReviewHints)
                    segmentReasons.Add(hint);
            }
            if (tok.TimingPrecision is TokenTimingPrecision.Approximate or TokenTimingPrecision.Unknown)
                segmentReasons.Add(SegmentReviewReason.ApproximateTiming);
            if (tokHasSpeakerChangeHint)
                currentHasSpeakerChangeHint = true;

            segmentSourceTokens.Add(new
            {
                seq = tok.Sequence,
                startMs = tok.StartMs,
                endMs = tok.EndMs,
                precision = tok.TimingPrecision.ToString(),
                rawSpeaker = tok.Speaker,
                confidence = tok.Confidence
            });

            if (!string.IsNullOrWhiteSpace(tok.Language))
            {
                langCounts.TryGetValue(tok.Language, out int c);
                langCounts[tok.Language] = c + 1;
            }
        }

        Flush();
        return result;
    }

    private static void AddReviewReason(TranscriptSegment seg, SegmentReviewReason reason)
    {
        var current = new SortedSet<SegmentReviewReason>(seg.GetReviewReasons());
        if (current.Add(reason))
            seg.ReviewReasonsJson = JsonSerializer.Serialize(current.ToArray());
    }

    private static bool EndsWithSentencePunctuation(StringBuilder sb)
    {
        for (int i = sb.Length - 1; i >= 0; i--)
        {
            char c = sb[i];
            if (char.IsWhiteSpace(c))
                continue;
            return c is '.' or '?' or '!';
        }
        return false;
    }

    private static bool EndsWithQuestionMark(StringBuilder sb)
    {
        for (int i = sb.Length - 1; i >= 0; i--)
        {
            char c = sb[i];
            if (char.IsWhiteSpace(c))
                continue;
            return c == '?';
        }
        return false;
    }

    public static bool IsNonSpeechMarker(string? text) =>
        !string.IsNullOrWhiteSpace(text) && PureNonSpeechMarkerRegex.IsMatch(text);

    public static bool IsPureFillerText(string text)
    {
        var cleaned = StripPunctRegex.Replace(text, " ").Trim();
        if (string.IsNullOrWhiteSpace(cleaned))
            return true;

        var words = cleaned.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return words.Length > 0 && words.All(w => PureFillerWords.Contains(w));
    }
}
