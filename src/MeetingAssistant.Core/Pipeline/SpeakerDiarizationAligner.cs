using MeetingAssistant.Core.Models;
using MeetingAssistant.Core.Providers;

namespace MeetingAssistant.Core.Pipeline;

public sealed record AlignmentSummary(
    IReadOnlyList<AsyncSttToken> Tokens,
    int AssignedTokenCount,
    int UncertainTokenCount,
    int DistinctSpeakerCount);

/// <summary>
/// Deterministically aligns anonymous speaker diarization intervals with Whisper token timestamps
/// using maximum temporal overlap. Never duplicates, drops, or modifies transcript text.
/// </summary>
public static class SpeakerDiarizationAligner
{
    private const long MaxNearestGapMs = 250;
    private const double OverlapAmbiguityRatio = 0.80;

    public static AlignmentSummary Align(
        IReadOnlyList<AsyncSttToken> tokens,
        IReadOnlyList<DiarizationSegment> diarizationSegments,
        AudioChannelKind channel)
    {
        if (tokens.Count == 0)
            return new AlignmentSummary(tokens, 0, 0, 0);

        var validSegments = diarizationSegments
            .Where(s => s.StartMs >= 0 && s.EndMs > s.StartMs && s.SpeakerIndex >= 0)
            .OrderBy(s => s.StartMs)
            .ThenBy(s => s.EndMs)
            .ThenBy(s => s.SpeakerIndex)
            .ToList();

        if (validSegments.Count == 0)
        {
            var fallback = tokens.Select(t => t with { Speaker = "speaker_unknown" }).ToList();
            return new AlignmentSummary(fallback, 0, fallback.Count, 0);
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

        foreach (var token in tokens)
        {
            if (token.StartMs < 0 || token.EndMs < token.StartMs)
            {
                aligned.Add(token with { Speaker = "speaker_unknown" });
                uncertainCount++;
                continue;
            }

            long tokenStart = token.StartMs;
            long tokenEnd = token.EndMs > token.StartMs ? token.EndMs : token.StartMs + 1;

            // Compute total overlap per canonical speaker
            var overlapBySpeaker = new Dictionary<int, long>();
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
                }
            }

            if (overlapBySpeaker.Count > 0)
            {
                var ranked = overlapBySpeaker
                    .OrderByDescending(kv => kv.Value)
                    .ThenBy(kv => kv.Key)
                    .ToList();

                var best = ranked[0];
                bool ambiguousOverlap = ranked.Count > 1 &&
                    ranked[1].Value >= best.Value * OverlapAmbiguityRatio;

                if (ambiguousOverlap)
                {
                    aligned.Add(token with { Speaker = "speaker_unknown" });
                    uncertainCount++;
                }
                else
                {
                    string label = $"diar_{channelPrefix}_{best.Key}";
                    aligned.Add(token with { Speaker = label });
                    assignedSpeakers.Add(label);
                    assignedCount++;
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
                aligned.Add(token with { Speaker = label });
                assignedSpeakers.Add(label);
                assignedCount++;
            }
            else
            {
                aligned.Add(token with { Speaker = "speaker_unknown" });
                uncertainCount++;
            }
        }

        return new AlignmentSummary(aligned, assignedCount, uncertainCount, assignedSpeakers.Count);
    }
}
