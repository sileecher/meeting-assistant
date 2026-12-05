using System.Text;
using System.Text.Json;
using MeetingAssistant.Core.Models;

namespace MeetingAssistant.Core.Audio;

/// <summary>Local structural checks only; silence is valid audio.</summary>
public static class AudioIntegrity
{
    public static void ValidateAssociation(string recordingsDirectory, string meetingId, RecordedTrackMetadata track)
    {
        if (string.IsNullOrWhiteSpace(meetingId) || Path.GetFileName(meetingId) != meetingId || meetingId is "." or "..")
            throw new InvalidDataException(AppText.Get("Recording.InvalidAudio"));
        var root = Path.GetFullPath(Path.Combine(recordingsDirectory, meetingId)) + Path.DirectorySeparatorChar;
        foreach (var path in new[] { track.PcmPath, track.MetaPath, track.EncodedM4aPath }.Where(p => !string.IsNullOrEmpty(p)))
            if (!Path.GetFullPath(path!).StartsWith(root, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
                throw new InvalidDataException(AppText.Get("Recording.InvalidAudio"));
    }

    public static void ValidatePcm(RecordedTrackMetadata track)
    {
        try
        {
            using var meta = JsonDocument.Parse(File.ReadAllText(track.MetaPath));
            var root = meta.RootElement;
            if (root.GetProperty("SampleRate").GetInt32() != track.SampleRate ||
                root.GetProperty("Channels").GetInt32() != track.Channels ||
                root.GetProperty("BitsPerSample").GetInt32() != track.BitsPerSample ||
                root.GetProperty("StartQpcTicks").GetInt64() != track.StartQpcTicks ||
                root.GetProperty("Channel").GetString() != track.Channel.ToString()) throw Invalid();
        }
        catch (Exception error) when (error is JsonException or KeyNotFoundException or InvalidOperationException)
        { throw Invalid(); }
        using var stream = File.Open(track.PcmPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length == 0) throw new InvalidDataException(AppText.Get("Recording.EmptyAudio"));
        if (track.SampleRate <= 0 || track.Channels != 1 || track.BitsPerSample != 16 ||
            stream.Length % 2 != 0 || stream.Length / 2 != track.TotalSamplesWritten)
            throw new InvalidDataException(AppText.Get("Recording.InvalidAudio"));
    }

    public static TimeSpan ValidateWave(string path)
    {
        using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length == 0) throw new InvalidDataException(AppText.Get("Recording.EmptyAudio"));
        using var reader = new BinaryReader(stream, Encoding.ASCII);
        if (stream.Length < 12 || new string(reader.ReadChars(4)) != "RIFF") throw Invalid();
        long end = reader.ReadUInt32() + 8L;
        if (end != stream.Length || new string(reader.ReadChars(4)) != "WAVE") throw Invalid();
        uint rate = 0; ushort align = 0; long payload = 0;
        while (stream.Position + 8 <= end)
        {
            var id = new string(reader.ReadChars(4));
            long size = reader.ReadUInt32(); long next = stream.Position + size + (size & 1);
            if (next > end) throw Invalid();
            if (id == "fmt ")
            {
                if (size < 16) throw Invalid();
                ushort format = reader.ReadUInt16(), channels = reader.ReadUInt16();
                uint sampleRate = reader.ReadUInt32(); rate = reader.ReadUInt32();
                align = reader.ReadUInt16(); ushort bits = reader.ReadUInt16();
                if (format is not (1 or 3)) throw new NotSupportedException(AppText.Get("Recording.Unsupported"));
                if (channels == 0 || sampleRate == 0 || bits == 0 || bits % 8 != 0 ||
                    align != channels * (bits / 8) || rate != (long)sampleRate * align) throw Invalid();
            }
            else if (id == "data") payload += size;
            stream.Position = next;
        }
        if (stream.Position != end || rate == 0 || align == 0 || payload % align != 0) throw Invalid();
        if (payload == 0) throw new InvalidDataException(AppText.Get("Recording.EmptyAudio"));
        return TimeSpan.FromSeconds(payload / (double)rate);
    }

    private static InvalidDataException Invalid() => new(AppText.Get("Recording.InvalidAudio"));
}
