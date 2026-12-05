using System.Text;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using MeetingAssistant.Core.Config;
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
/// Merges time-aligned STT channels, flags possible fillers and short speakers,
/// and chooses a playback excerpt for manual speaker review.
/// </summary>
public sealed class TranscriptPostProcessor
{
    private const long MaxSegmentDurationMs = 28_000;
    private const long SentencePauseSplitMs = 1_500;
    private const long IdealSampleMinMs = 3_000;
    private const long IdealSampleMaxMs = 5_000;

    private static readonly HashSet<string> PureFillerWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "ıı", "ııı", "ee", "eee", "aa", "aaa", "hm", "hmm", "hmmm", "mm", "mmm",
        "uh", "uhh", "um", "umm", "er", "err", "ah", "ahh", "öhö", "öhm"
    };

    private static readonly Regex StripPunctRegex = new(@"[^\p{L}\p{N}\s]", RegexOptions.Compiled);

    private readonly AppSettings _settings;

    public TranscriptPostProcessor(AppSettings settings)
    {
        _settings = settings;
    }

    public PostProcessedTranscript Process(
        string meetingId,
        IReadOnlyList<ChannelTokenStream> channelStreams,
        double? overrideMinSpeakerTotalSec = null)
    {
        double minSpeakerTotalMs = (overrideMinSpeakerTotalSec ?? _settings.MinSpeakerTotalSec) * 1000.0;
        var speakersByKey = new Dictionary<string, SpeakerRecord>(StringComparer.Ordinal);
        var allSegments = new List<TranscriptSegment>();

        foreach (var stream in channelStreams.OrderBy(s => s.Channel))
        {
            var rawBlocks = GroupTokensIntoSegments(meetingId, stream, speakersByKey);
            allSegments.AddRange(rawBlocks);
        }

        // Unified chronological sort across dual channels (Remote + Local)
        allSegments = allSegments
            .OrderBy(s => s.StartMs)
            .ThenBy(s => s.EndMs)
            .ToList();

        for (int i = 0; i < allSegments.Count; i++)
            allSegments[i].SeqNo = i + 1;

        // Flag isolated fillers without changing the source transcript.
        foreach (var seg in allSegments)
        {
            long durMs = Math.Max(0, seg.EndMs - seg.StartMs);
            seg.IsFiller = durMs <= _settings.MaxFillerDurationMs && IsPureFillerText(seg.Text);
        }

        // Compute speaker stats & cleanest 3-5s voice sample
        var segmentsBySpeaker = allSegments.GroupBy(s => s.SpeakerId).ToDictionary(g => g.Key, g => g.ToList());
        foreach (var spk in speakersByKey.Values)
        {
            if (!segmentsBySpeaker.TryGetValue(spk.Id, out var spkSegs))
                continue;

            var nonFiller = spkSegs.Where(s => !s.IsFiller).ToList();
            spk.SegmentCount = nonFiller.Count;
            spk.TotalDurationMs = nonFiller.Sum(s => Math.Max(0, s.EndMs - s.StartMs));

            // A short turn may be a vote, correction or decision. Leave it in the transcript and report.
            bool isSingleLocal = spk.SourceChannel == AudioChannelKind.LocalMic && spk.RawLabel == "local_user";
            spk.NeedsReview = !isSingleLocal &&
                (spk.TotalDurationMs < minSpeakerTotalMs || spk.RawLabel == "speaker_unknown");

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
        ChannelTokenStream stream,
        Dictionary<string, SpeakerRecord> speakersByKey)
    {
        var result = new List<TranscriptSegment>();
        if (stream.Tokens.Count == 0)
            return result;

        var sb = new StringBuilder();
        var langCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        string? currentRawSpeaker = null;
        long segStartMs = 0;
        long segEndMs = 0;

        void Flush()
        {
            var text = sb.ToString().Trim();
            if (string.IsNullOrEmpty(text))
                return;

            var rawLabel = stream.IsSingleLocalUser ? "local_user" : $"speaker_{currentRawSpeaker ?? "unknown"}";
            var spkKey = $"{stream.Channel}:{rawLabel}";
            if (!speakersByKey.TryGetValue(spkKey, out var spk))
            {
                spk = new SpeakerRecord
                {
                    Id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
                        JsonSerializer.Serialize(new[] { meetingId, spkKey })))).ToLowerInvariant(),
                    MeetingId = meetingId,
                    SourceChannel = stream.Channel,
                    RawLabel = rawLabel,
                    DisplayName = stream.IsSingleLocalUser
                        ? _settings.LocalUserDisplayName
                        : currentRawSpeaker == "unknown"
                            ? AppText.Get("Message055", "tr-TR")
                            : stream.Channel == AudioChannelKind.RemoteLoopback
                                ? AppText.FormatFor("tr-TR", "Message056", (currentRawSpeaker))
                                : AppText.FormatFor("tr-TR", "Message057", (currentRawSpeaker))
                };
                speakersByKey[spkKey] = spk;
            }

            var primaryLang = langCounts.OrderByDescending(kv => kv.Value).Select(kv => kv.Key).FirstOrDefault() ?? "und";
            var langsJson = JsonSerializer.Serialize(langCounts.Keys.Distinct(StringComparer.OrdinalIgnoreCase).ToList());

            result.Add(new TranscriptSegment
            {
                MeetingId = meetingId,
                SpeakerId = spk.Id,
                SourceMode = TranscriptSourceMode.AsyncRefined,
                StartMs = segStartMs,
                EndMs = Math.Max(segStartMs, segEndMs),
                PrimaryLanguage = primaryLang,
                LanguagesJson = langsJson,
                Text = text
            });

            sb.Clear();
            langCounts.Clear();
        }

        var seen = new HashSet<AsyncSttToken>();
        foreach (var tok in stream.Tokens
            .Select(t => t with { StartMs = Math.Max(0, t.StartMs), EndMs = Math.Max(Math.Max(0, t.StartMs), t.EndMs) })
            .OrderBy(t => t.StartMs).ThenBy(t => t.EndMs))
        {
            // Do not deduplicate untimed punctuation/whitespace: repeated subwords
            // with no timing can be meaningful. Exact timed repeats are safe to drop.
            if (tok.EndMs > tok.StartMs && !seen.Add(tok))
                continue;
            string inheritedSpeaker = tok.StartMs - segEndMs < SentencePauseSplitMs ? currentRawSpeaker ?? "unknown" : "unknown";
            var tokSpeaker = stream.IsSingleLocalUser ? "local_user" : string.IsNullOrWhiteSpace(tok.Speaker) ? inheritedSpeaker : tok.Speaker;

            if (sb.Length == 0)
            {
                currentRawSpeaker = tokSpeaker;
                segStartMs = tok.StartMs;
                segEndMs = tok.EndMs;
            }
            else
            {
                bool speakerChanged = !string.Equals(tokSpeaker, currentRawSpeaker, StringComparison.Ordinal);
                long pauseMs = tok.StartMs - segEndMs;
                long currentDurMs = tok.EndMs - segStartMs;
                bool endsWithSentencePunct = EndsWithSentencePunctuation(sb);

                if (speakerChanged ||
                    pauseMs >= SentencePauseSplitMs ||
                    (endsWithSentencePunct && currentDurMs >= MaxSegmentDurationMs) ||
                    currentDurMs >= MaxSegmentDurationMs + 6_000)
                {
                    Flush();
                    currentRawSpeaker = tokSpeaker;
                    segStartMs = tok.StartMs;
                    segEndMs = tok.EndMs;
                }
            }

            // Soniox returns subwords and whitespace in the text itself.
            sb.Append(tok.Text);
            segEndMs = Math.Max(segEndMs, tok.EndMs);

            if (!string.IsNullOrWhiteSpace(tok.Language))
            {
                langCounts.TryGetValue(tok.Language, out int c);
                langCounts[tok.Language] = c + 1;
            }
        }

        Flush();
        return result;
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

    public static bool IsPureFillerText(string text)
    {
        var cleaned = StripPunctRegex.Replace(text, " ").Trim();
        if (string.IsNullOrWhiteSpace(cleaned))
            return true;

        var words = cleaned.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return words.Length > 0 && words.All(w => PureFillerWords.Contains(w));
    }
}
