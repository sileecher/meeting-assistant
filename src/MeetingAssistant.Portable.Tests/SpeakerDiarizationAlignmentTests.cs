using MeetingAssistant.Core.Models;
using MeetingAssistant.Core.Pipeline;
using MeetingAssistant.Core.Providers;
using Xunit;

namespace MeetingAssistant.Portable.Tests;

public sealed class SpeakerDiarizationAlignmentTests
{
    [Fact]
    public void Align_AssignsMultiSpeakerTokensByMaxOverlap_WithoutModifyingText()
    {
        var tokens = new[]
        {
            new AsyncSttToken("Hello ", 1000, 1800, "speaker_unknown", "en", 1.0),
            new AsyncSttToken("world.", 1800, 2600, "speaker_unknown", "en", 1.0),
            new AsyncSttToken("Merhaba ", 5000, 5800, "speaker_unknown", "tr", 1.0),
            new AsyncSttToken("dunya.", 5800, 6700, "speaker_unknown", "tr", 1.0)
        };
        var diar = new[]
        {
            new DiarizationSegment(900, 2700, 7),
            new DiarizationSegment(4900, 6800, 2)
        };

        var summary = SpeakerDiarizationAligner.Align(tokens, diar, AudioChannelKind.RemoteLoopback);

        Assert.Equal(4, summary.Tokens.Count);
        Assert.Equal(4, summary.AssignedTokenCount);
        Assert.Equal(0, summary.UncertainTokenCount);
        Assert.Equal(2, summary.DistinctSpeakerCount);
        // Normalized by order of first appearance: speaker 7 -> 1, speaker 2 -> 2
        Assert.Equal("diar_remote_1", summary.Tokens[0].Speaker);
        Assert.Equal("diar_remote_1", summary.Tokens[1].Speaker);
        Assert.Equal("diar_remote_2", summary.Tokens[2].Speaker);
        Assert.Equal("diar_remote_2", summary.Tokens[3].Speaker);
        Assert.Equal(tokens.Select(t => t.Text), summary.Tokens.Select(t => t.Text));
    }

    [Fact]
    public void Align_MarksAmbiguousOverlapAsUnknown()
    {
        var tokens = new[]
        {
            new AsyncSttToken("Overlap", 2000, 3000, "speaker_unknown", "en", 1.0)
        };
        var diar = new[]
        {
            new DiarizationSegment(1500, 3000, 0),
            new DiarizationSegment(2000, 3500, 1)
        };

        var summary = SpeakerDiarizationAligner.Align(tokens, diar, AudioChannelKind.LocalMic);

        Assert.Single(summary.Tokens);
        Assert.Equal("speaker_unknown", summary.Tokens[0].Speaker);
        Assert.Equal(0, summary.AssignedTokenCount);
        Assert.Equal(1, summary.UncertainTokenCount);
    }

    [Fact]
    public void Align_HandlesShortUtteranceNearBoundary_AndFarUnassignedSilence()
    {
        var tokens = new[]
        {
            new AsyncSttToken("Evet", 2100, 2250, "speaker_unknown", "tr", 1.0),
            new AsyncSttToken("Isolated", 10000, 10500, "speaker_unknown", "en", 1.0)
        };
        var diar = new[]
        {
            new DiarizationSegment(1000, 2000, 0)
        };

        var summary = SpeakerDiarizationAligner.Align(tokens, diar, AudioChannelKind.LocalMic);

        Assert.Equal("diar_mic_1", summary.Tokens[0].Speaker);
        Assert.Equal("speaker_unknown", summary.Tokens[1].Speaker);
        Assert.Equal(1, summary.AssignedTokenCount);
        Assert.Equal(1, summary.UncertainTokenCount);
    }

    [Fact]
    public void Align_HandlesInvalidTimestampsAndEmptyDiarizationGracefully()
    {
        var tokens = new[]
        {
            new AsyncSttToken("Bad", -100, -50, "speaker_unknown", "en", 1.0),
            new AsyncSttToken("Reversed", 500, 200, "speaker_unknown", "en", 1.0)
        };
        var diar = new[]
        {
            new DiarizationSegment(0, 1000, 0)
        };

        var summary = SpeakerDiarizationAligner.Align(tokens, diar, AudioChannelKind.RemoteLoopback);
        Assert.All(summary.Tokens, t => Assert.Equal("speaker_unknown", t.Speaker));
        Assert.Equal(2, summary.UncertainTokenCount);

        var emptySummary = SpeakerDiarizationAligner.Align(tokens, Array.Empty<DiarizationSegment>(), AudioChannelKind.RemoteLoopback);
        Assert.All(emptySummary.Tokens, t => Assert.Equal("speaker_unknown", t.Speaker));
    }

    [Fact]
    public void Align_KeepsSeparateChannelsDistinct()
    {
        var tokens = new[] { new AsyncSttToken("Hi", 1000, 1500, "speaker_unknown", "en", 1.0) };
        var diar = new[] { new DiarizationSegment(900, 1600, 0) };

        var mic = SpeakerDiarizationAligner.Align(tokens, diar, AudioChannelKind.LocalMic);
        var remote = SpeakerDiarizationAligner.Align(tokens, diar, AudioChannelKind.RemoteLoopback);

        Assert.NotEqual(mic.Tokens[0].Speaker, remote.Tokens[0].Speaker);
        Assert.Equal("diar_mic_1", mic.Tokens[0].Speaker);
        Assert.Equal("diar_remote_1", remote.Tokens[0].Speaker);
    }
}
