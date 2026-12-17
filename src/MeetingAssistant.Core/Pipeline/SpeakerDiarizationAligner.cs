using MeetingAssistant.Core.Models;
using MeetingAssistant.Core.Providers;

namespace MeetingAssistant.Core.Pipeline;

public sealed record AlignmentSummary(
    IReadOnlyList<AsyncSttToken> Tokens,
    int AssignedTokenCount,
    int UncertainTokenCount,
    int DistinctSpeakerCount,
    int FlaggedTokenCount = 0);

/// <summary>
/// Deterministically aligns anonymous speaker diarization intervals with local STT token timestamps
/// using maximum temporal overlap. Distinguishes sequential speaker transitions from simultaneous
/// overlapping speech and never duplicates, drops, or modifies transcript text.
/// </summary>
public static class SpeakerDiarizationAligner
{
    private const long MaxNearestGapMs = 250;
    private const double OverlapAmbiguityRatio = 0.80;
    internal const long MultiSpeakerReviewThresholdMs = 350;
    private const long SimultaneousOverlapThresholdMs = 100;

    public static AlignmentSummary Align(
        IReadOnlyList<AsyncSttToken> tokens,
        IReadOnlyList<DiarizationSegment> diarizationSegments,
        AudioChannelKind channel)
    {
        if (tokens.Count == 0)
            return new AlignmentSummary(tokens, 0, 0, 0, 0);

        var validSegments = diarizationSegments
            .Where(s => s.StartMs >= 0 && s.EndMs > s.StartMs && s.SpeakerIndex >= 0)
            .OrderBy(s => s.StartMs)
            .ThenBy(s => s.EndMs)
            .ThenBy(s => s.SpeakerIndex)
            .ToList();

        if (validSegments.Count == 0)
        {
            var fallback = tokens.Select(t => WithAlignment(t, SpeakerLabelNormalizer.UnknownRawLabel,
                BuildHints(t, SegmentReviewReason.UnknownSpeaker))).ToList();
            return new AlignmentSummary(fallback, 0, fallback.Count, 0, fallback.Count);
        }

        // Normalize speaker indices deterministically by order of first appearance within this channel.
        var canonicalIndex = new Dictionary<int, int>();
        int nextOrdinal = 1;
        foreach (var seg in validSegments)
        {
            if (!canonicalIndex.ContainsKey(seg.SpeakerIndex))
                canonicalIndex[seg.SpeakerIndex] = nextOrdinal++;
        }

        string channelPrefix = channel switch
        {
            AudioChannelKind.LocalMic => "mic",
            AudioChannelKind.RemoteLoopback => "remote",
            _ => "ch"
        };

        var aligned = new List<AsyncSttToken>(tokens.Count);
        var assignedSpeakers = new HashSet<string>(StringComparer.Ordinal);
        int assignedCount = 0;
        int uncertainCount = 0;
        int flaggedCount = 0;

        foreach (var token in tokens)
        {
            if (token.StartMs < 0 || token.EndMs < token.StartMs)
            {
                var hints = BuildHints(token, SegmentReviewReason.UnknownSpeaker, SegmentReviewReason.ApproximateTiming);
                aligned.Add(WithAlignment(token, SpeakerLabelNormalizer.UnknownRawLabel, hints));
                uncertainCount++;
                flaggedCount++;
                continue;
            }

            long tokenStart = token.StartMs;
            long tokenEnd = token.EndMs > token.StartMs ? token.EndMs : token.StartMs + 1;

            // Compute total overlap and overlapping intervals per canonical speaker.
            var overlapBySpeaker = new Dictionary<int, long>();
            var intervalsBySpeaker = new Dictionary<int, List<(long Start, long End)>>();
            foreach (var seg in validSegments)
            {
                if (seg.EndMs <= tokenStart)
                    continue;
                if (seg.StartMs >= tokenEnd)
                    break;

                long overlapStart = Math.Max(tokenStart, seg.StartMs);
                long overlapEnd = Math.Min(tokenEnd, seg.EndMs);
                long overlap = overlapEnd - overlapStart;
                if (overlap > 0)
                {
                    int ord = canonicalIndex[seg.SpeakerIndex];
                    overlapBySpeaker[ord] = overlapBySpeaker.TryGetValue(ord, out var cur) ? cur + overlap : overlap;
                    if (!intervalsBySpeaker.TryGetValue(ord, out var list))
                    {
                        list = new List<(long Start, long End)>();
                        intervalsBySpeaker[ord] = list;
                    }
                    list.Add((overlapStart, overlapEnd));
                }
            }

            if (overlapBySpeaker.Count > 0)
            {
                var ranked = overlapBySpeaker
                    .OrderByDescending(kv => kv.Value)
                    .ThenBy(kv => kv.Key)
                    .ToList();

                var best = ranked[0];
                bool hasMultipleSpeakers = ranked.Count > 1;
                bool ambiguousOverlap = hasMultipleSpeakers &&
                    ranked[1].Value >= best.Value * OverlapAmbiguityRatio;

                long tokenDuration = tokenEnd - tokenStart;
                long secondaryThreshold = tokenDuration < MultiSpeakerReviewThresholdMs * 2
                    ? Math.Max(120, (long)(tokenDuration * 0.30))
                    : MultiSpeakerReviewThresholdMs;
                bool secondarySignificant = hasMultipleSpeakers && ranked[1].Value >= secondaryThreshold;

                SegmentReviewReason? multiSpeakerReason = null;
                if (hasMultipleSpeakers && (ambiguousOverlap || secondarySignificant))
                {
                    bool simultaneous = HasSimultaneousOverlap(
                        intervalsBySpeaker[best.Key],
                        intervalsBySpeaker[ranked[1].Key]);
                    multiSpeakerReason = simultaneous
                        ? SegmentReviewReason.OverlappingSpeech
                        : SegmentReviewReason.PossibleSpeakerChange;
                }

                if (ambiguousOverlap)
                {
                    var hints = multiSpeakerReason.HasValue
                        ? BuildHints(token, SegmentReviewReason.UnknownSpeaker, multiSpeakerReason.Value)
                        : BuildHints(token, SegmentReviewReason.UnknownSpeaker);
                    aligned.Add(WithAlignment(token, SpeakerLabelNormalizer.UnknownRawLabel, hints));
                    uncertainCount++;
                    flaggedCount++;
                }
                else
                {
                    string label = $"diar_{channelPrefix}_{best.Key}";
                    var hints = multiSpeakerReason.HasValue
                        ? BuildHints(token, multiSpeakerReason.Value)
                        : BuildHints(token);
                    aligned.Add(WithAlignment(token, label, hints));
                    assignedSpeakers.Add(label);
                    assignedCount++;
                    if (hints is { Count: > 0 })
                        flaggedCount++;
                }
                continue;
            }

            // No direct overlap: check if a single unambiguous diarization segment is within MaxNearestGapMs
            long bestGap = long.MaxValue;
            int? bestSpeaker = null;
            bool tieGap = false;
            foreach (var seg in validSegments)
            {
                long gap = seg.EndMs <= tokenStart
                    ? tokenStart - seg.EndMs
                    : seg.StartMs - tokenEnd;
                if (gap > MaxNearestGapMs)
                    continue;

                int ord = canonicalIndex[seg.SpeakerIndex];
                if (gap < bestGap)
                {
                    bestGap = gap;
                    bestSpeaker = ord;
                    tieGap = false;
                }
                else if (gap == bestGap && bestSpeaker != ord)
                {
                    tieGap = true;
                }
            }

            if (bestSpeaker.HasValue && !tieGap)
            {
                string label = $"diar_{channelPrefix}_{bestSpeaker.Value}";
                var hints = BuildHints(token);
                aligned.Add(WithAlignment(token, label, hints));
                assignedSpeakers.Add(label);
                assignedCount++;
                if (hints is { Count: > 0 })
                    flaggedCount++;
            }
            else
            {
                var hints = tieGap
                    ? BuildHints(token, SegmentReviewReason.UnknownSpeaker, SegmentReviewReason.PossibleSpeakerChange)
                    : BuildHints(token, SegmentReviewReason.UnknownSpeaker);
                aligned.Add(WithAlignment(token, SpeakerLabelNormalizer.UnknownRawLabel, hints));
                uncertainCount++;
                flaggedCount++;
            }
        }

        return new AlignmentSummary(aligned, assignedCount, uncertainCount, assignedSpeakers.Count, flaggedCount);
    }

    private static bool HasSimultaneousOverlap(
        IReadOnlyList<(long Start, long End)> first,
        IReadOnlyList<(long Start, long End)> second)
    {
        long totalSimultaneous = 0;
        foreach (var a in first)
        {
            foreach (var b in second)
            {
                long s = Math.Max(a.Start, b.Start);
                long e = Math.Min(a.End, b.End);
                if (e > s)
                    totalSimultaneous += (e - s);
            }
        }
        return totalSimultaneous >= SimultaneousOverlapThresholdMs;
    }

    private static IReadOnlyList<SegmentReviewReason>? BuildHints(
        AsyncSttToken token,
        params SegmentReviewReason[] extra)
    {
        var set = new SortedSet<SegmentReviewReason>();
        if (token.ReviewHints is { Count: > 0 })
        {
            foreach (var existing in token.ReviewHints)
                set.Add(existing);
        }
        if (token.TimingPrecision is TokenTimingPrecision.Approximate or TokenTimingPrecision.Unknown)
            set.Add(SegmentReviewReason.ApproximateTiming);
        foreach (var reason in extra)
            set.Add(reason);

        return set.Count == 0 ? null : set.ToArray();
    }

    private static AsyncSttToken WithAlignment(
        AsyncSttToken token,
        string speaker,
        IReadOnlyList<SegmentReviewReason>? hints) =>
        token with { Speaker = speaker, ReviewHints = hints };
}
