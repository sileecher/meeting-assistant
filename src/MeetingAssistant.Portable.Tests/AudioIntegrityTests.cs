using System.Text;
using MeetingAssistant.Core.Audio;
using MeetingAssistant.Core.Models;
using MeetingAssistant.Core.Localization;
using Xunit;

namespace MeetingAssistant.Portable.Tests;

public sealed class AudioIntegrityTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "ma-integrity-" + Guid.NewGuid().ToString("N"));
    public AudioIntegrityTests() => Directory.CreateDirectory(_directory);
    public void Dispose() => Directory.Delete(_directory, true);

    [Fact]
    public void SyntheticSilentWaveHasRealDuration()
    {
        string path = Wave();
        Assert.Equal(TimeSpan.FromSeconds(1), AudioIntegrity.ValidateWave(path));
        using var exclusive = File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
    }

    [Theory]
    [InlineData("empty")]
    [InlineData("header")]
    [InlineData("truncated")]
    [InlineData("payload")]
    [InlineData("alignment")]
    public void MalformedAudioIsRejected(string fault)
    {
        string path = Wave();
        byte[] bytes = File.ReadAllBytes(path);
        switch (fault)
        {
            case "empty": bytes = []; break;
            case "header": bytes[0] = 0; break;
            case "truncated": Array.Resize(ref bytes, bytes.Length - 1); break;
            case "payload": BitConverter.GetBytes(uint.MaxValue).CopyTo(bytes, 40); break;
            case "alignment": bytes[32] = 3; break;
        }
        File.WriteAllBytes(path, bytes);
        Assert.Throws<InvalidDataException>(() => AudioIntegrity.ValidateWave(path));
    }

    [Fact]
    public void MissingAndUnsupportedAudioAreDistinct()
    {
        Assert.Throws<FileNotFoundException>(() => AudioIntegrity.ValidateWave(Path.Combine(_directory, "missing.wav")));
        string path = Wave(); var bytes = File.ReadAllBytes(path); bytes[20] = 6;
        File.WriteAllBytes(path, bytes);
        Assert.Throws<NotSupportedException>(() => AudioIntegrity.ValidateWave(path));
    }

    [Fact]
    public void PcmValidationChecksMeetingAssociationAndCompleteSamples()
    {
        var folder = Path.Combine(_directory, "meeting"); Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, "single.pcm"); File.WriteAllBytes(path, new byte[32000]);
        var meta = Path.Combine(folder, "single.meta.json");
        File.WriteAllText(meta, """{"Channel":"Single","SampleRate":16000,"Channels":1,"BitsPerSample":16,"StartQpcTicks":0}""");
        var track = new RecordedTrackMetadata(AudioChannelKind.Single, path, meta, null, 16000, 1, 16, 0, 16000);
        AudioIntegrity.ValidateAssociation(_directory, "meeting", track);
        AudioIntegrity.ValidatePcm(track);
        Assert.Throws<InvalidDataException>(() => AudioIntegrity.ValidateAssociation(_directory, "other", track));
        Assert.Throws<InvalidDataException>(() => AudioIntegrity.ValidateAssociation(_directory, "..", track));
        File.WriteAllBytes(path, new byte[3]);
        Assert.Throws<InvalidDataException>(() => AudioIntegrity.ValidatePcm(track));
    }

    [Theory]
    [InlineData("tr-TR")]
    [InlineData("en-US")]
    public void RecordingErrorsRelocalizeWithoutDamagingTurkishCharacters(string language)
    {
        var previous = AppText.Language;
        try
        {
            AppText.SetLanguage(language);
            string other = AppText.Get("Recording.Recovered", language == "tr-TR" ? "en-US" : "tr-TR");
            Assert.Equal(AppText.Get("Recording.Recovered"), AppText.TranslateMessage(other));
            Assert.Contains("\u011f", AppText.Get("Recording.Recovered", "tr-TR"));
            Assert.DoesNotContain("?", AppText.Get("Recording.StartFailed", "tr-TR"));
            string largeDiagnostic = new('x', 16384);
            Assert.Same(largeDiagnostic, AppText.TranslateMessage(largeDiagnostic));
        }
        finally { AppText.SetLanguage(previous); }
    }

    private string Wave()
    {
        var path = Path.Combine(_directory, "silent.wav");
        using var writer = new BinaryWriter(File.Create(path));
        writer.Write(Encoding.ASCII.GetBytes("RIFF")); writer.Write(32036);
        writer.Write(Encoding.ASCII.GetBytes("WAVEfmt ")); writer.Write(16);
        writer.Write((ushort)1); writer.Write((ushort)1); writer.Write(16000); writer.Write(32000);
        writer.Write((ushort)2); writer.Write((ushort)16);
        writer.Write(Encoding.ASCII.GetBytes("data")); writer.Write(32000); writer.Write(new byte[32000]);
        return path;
    }
}
