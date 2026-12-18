using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MeetingAssistant.Core.Models;

namespace MeetingAssistant.Core.Pipeline;

/// <summary>
/// Deterministic cache keys and non-destructive selective edit carryover between transcript runs.
/// </summary>
public static class TranscriptVersionService
{
    public const string CurrentPrepVersion = "prep-v2";
    private const double UnambiguousIoUThreshold = 0.70;
    private const double CompetingIoUThreshold = 0.30;

    private static bool AreChannelsCompatible(AudioChannelKind a, AudioChannelKind b) =>
        a == b || a == AudioChannelKind.Single || b == AudioChannelKind.Single;

    public static string ComputeAudioSha256(string filePath)
    {
        using var stream = File.OpenRead(filePath);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }

    public static string ComputeRawSttCacheKey(
        string audioHash,
        AudioChannelKind channel,
        string prepVersion,
        string provider,
        string modelVersion,
        string language,
        string effectiveOptionsJson)
    {
        var payload = JsonSerializer.Serialize(new
        {
            audioHash,
            channel = channel.ToString(),
            prepVersion,
            provider,
            modelVersion,
            language = string.IsNullOrWhiteSpace(language) ? "auto" : language.Trim().ToLowerInvariant(),
            effectiveOptionsJson = string.IsNullOrWhiteSpace(effectiveOptionsJson) ? "{}" : effectiveOptionsJson
        });
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(payload))).ToLowerInvariant();
    }

    public static string ComputeDiarizationCacheKey(
        string rawTranscriptCacheKey,
        string diarizationModel,
        float clusterThreshold,
        int? expectedSpeakerCount)
    {
        var payload = JsonSerializer.Serialize(new
        {
            rawTranscriptCacheKey,
            diarizationModel,
            clusterThreshold = MathF.Round(clusterThreshold, 4),
            expectedSpeakerCount
        });
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(payload))).ToLowerInvariant();
    }

    /// <summary>
    /// Compares a candidate transcript run against the previous active transcript and selectively carries over:
    /// - User-verified speaker names ONLY on unambiguous segment matches.
    /// - Exclusion and redaction restrictions on both unambiguous AND overlapping ambiguous matches
    ///   (never silently dropping a user's hide/exclude decision when boundaries shift).
    /// </summary>
    public static TranscriptVersionComparison ApplySelectiveCarryover(
        string previousRunId,
        string candidateRunId,
        IReadOnlyList<SpeakerRecord> previousSpeakers,
        IReadOnlyList<TranscriptSegment> previousSegments,
        IList<SpeakerRecord> candidateSpeakers,
        IList<TranscriptSegment> candidateSegments)
    {
        var prevSpeakerById = previousSpeakers.ToDictionary(s => s.Id, StringComparer.Ordinal);
        var candSpeakerById = candidateSpeakers.ToDictionary(s => s.Id, StringComparer.Ordinal);
        var matchedPreviousIds = new HashSet<long>();

        int matchedCount = 0;
        int ambiguousCount = 0;
        int unmatchedCandidateCount = 0;
        int carriedSpeakerCount = 0;
        int preservedRestrictionCount = 0;

        // Track consistent verified-name votes per candidate speaker from unambiguous matches only.
        var candidateSpeakerNameVotes = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);

        foreach (var cand in candidateSegments)
        {
            var candChannel = candSpeakerById.TryGetValue(cand.SpeakerId, out var cSpk)
                ? cSpk.SourceChannel
                : AudioChannelKind.Single;

            var overlaps = new List<(TranscriptSegment Prev, double IoU, long OverlapMs)>();
            foreach (var prev in previousSegments)
            {
                var prevChannel = prevSpeakerById.TryGetValue(prev.SpeakerId, out var pSpk)
                    ? pSpk.SourceChannel
                    : AudioChannelKind.Single;
                if (!AreChannelsCompatible(candChannel, prevChannel))
                    continue;

                long overlapStart = Math.Max(cand.StartMs, prev.StartMs);
                long overlapEnd = Math.Min(cand.EndMs, prev.EndMs);
                long overlapMs = Math.Max(0, overlapEnd - overlapStart);
                if (overlapMs <= 0)
                    continue;

                long unionStart = Math.Min(cand.StartMs, prev.StartMs);
                long unionEnd = Math.Max(cand.EndMs, prev.EndMs);
                long unionMs = Math.Max(1, unionEnd - unionStart);
                double iou = (double)overlapMs / unionMs;
                overlaps.Add((prev, iou, overlapMs));
            }

            if (overlaps.Count == 0)
            {
                unmatchedCandidateCount++;
                continue;
            }

            // 1. Privacy & inclusion decisions are strictly decoupled from speaker-identity matching:
            //    apply the MOST restrictive scope across ALL positive overlaps so redacted or excluded
            //    speech can never re-enter AI report input when rows merge, split, or shift boundaries.
            bool anyPrevRedacted = overlaps.Any(o =>
                o.Prev.IsRedacted || string.Equals(o.Prev.EditedText, "[REDACTED]", StringComparison.Ordinal));
            bool anyPrevExcluded = overlaps.Any(o =>
                o.Prev.IsExcludedFromReport ||
                (prevSpeakerById.TryGetValue(o.Prev.SpeakerId, out var ps) && ps.IsFiltered));

            if (anyPrevRedacted)
            {
                string? customPlaceholder = overlaps.Count == 1 && !string.IsNullOrWhiteSpace(overlaps[0].Prev.EditedText)
                    && !string.Equals(overlaps[0].Prev.EditedText, overlaps[0].Prev.Text, StringComparison.Ordinal)
                    ? overlaps[0].Prev.EditedText
                    : "[REDACTED]";
                cand.IsRedacted = true;
                cand.IsExcludedFromReport = true;
                cand.EditedText = customPlaceholder;
                preservedRestrictionCount++;
            }
            else if (anyPrevExcluded && !cand.IsExcludedFromReport)
            {
                cand.IsExcludedFromReport = true;
                preservedRestrictionCount++;
            }

            // 2. Speaker identity carryover requires an unambiguous 1:1 temporal match.
            var ranked = overlaps.OrderByDescending(o => o.IoU).ThenByDescending(o => o.OverlapMs).ToList();
            var best = ranked[0];
            bool hasCompetingOverlap = ranked.Count > 1 && ranked[1].IoU >= CompetingIoUThreshold;
            bool isUnambiguous = best.IoU >= UnambiguousIoUThreshold && !hasCompetingOverlap;

            if (isUnambiguous)
            {
                matchedCount++;
                matchedPreviousIds.Add(best.Prev.Id);

                // Collect verified speaker name vote only when previous speaker was explicitly verified by user.
                if (prevSpeakerById.TryGetValue(best.Prev.SpeakerId, out var prevSpk) &&
                    !string.IsNullOrWhiteSpace(prevSpk.VerifiedDisplayName))
                {
                    if (!candidateSpeakerNameVotes.TryGetValue(cand.SpeakerId, out var set))
                    {
                        set = new HashSet<string>(StringComparer.Ordinal);
                        candidateSpeakerNameVotes[cand.SpeakerId] = set;
                    }
                    set.Add(prevSpk.VerifiedDisplayName!);
                }
            }
            else
            {
                ambiguousCount++;
            }
        }

        // Apply verified speaker name ONLY when all unambiguous matches for that candidate speaker agree on one name
        // and the candidate speaker is not unknown.
        foreach (var (candSpeakerId, names) in candidateSpeakerNameVotes)
        {
            if (names.Count != 1)
                continue;
            if (!candSpeakerById.TryGetValue(candSpeakerId, out var candSpk) || candSpk.IsUnknownSpeaker)
                continue;

            var verifiedName = names.First();
            candSpk.DisplayName = verifiedName;
            candSpk.VerifiedDisplayName = verifiedName;
            candSpk.NeedsReview = false;
            carriedSpeakerCount++;
        }

        int unmatchedPrev = previousSegments.Count(p => !matchedPreviousIds.Contains(p.Id));
        return new TranscriptVersionComparison(
            previousRunId,
            candidateRunId,
            matchedCount,
            ambiguousCount,
            unmatchedPrev,
            unmatchedCandidateCount,
            carriedSpeakerCount,
            preservedRestrictionCount);
    }
}
