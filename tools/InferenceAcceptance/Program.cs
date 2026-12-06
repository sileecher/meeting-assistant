using System.Diagnostics;
using System.Diagnostics.Tracing;
using System.Net;
using System.Text.Json;
using MeetingAssistant.Core.Config;
using MeetingAssistant.Core.Providers;
using NAudio.Wave;

if (args.Length < 3) throw new ArgumentException("data-directory fixture.wav evidence.json [cpu|auto|gpu] [tr|en|auto]");
var settings = new AppSettings { DataDirectory = Path.GetFullPath(args[0]), LocalModelId = "base", LocalRuntime = args.ElementAtOrDefault(3) ?? "cpu", LocalThreads = 2 };
using var handler = new DenyNetwork();
using var http = new HttpClient(handler);
using var provider = new WhisperLocalProvider(settings, new LocalModelManager(settings, http));
using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
using var networkEvents = new NetworkEvents();
using var reader = new WaveFileReader(args[1]);
var watch = Stopwatch.StartNew();
var result = await provider.TranscribeAsync(args[1], new AsyncSttOptions { Language = args.ElementAtOrDefault(4) ?? "en" }, ct: timeout.Token);
watch.Stop();
var evidence = new
{
    model = "base multilingual", revision = LocalModel.Revision,
    modelBytes = new FileInfo(Path.Combine(settings.ModelsDirectory, "ggml-base.bin")).Length,
    runtime = provider.ActualRuntime, native = Whisper.net.LibraryLoader.RuntimeOptions.LoadedLibrary?.ToString(),
    os = Environment.OSVersion.ToString(), architecture = System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture.ToString(),
    logicalCpus = Environment.ProcessorCount, threads = 2,
    audioSeconds = reader.TotalTime.TotalSeconds, processingSeconds = watch.Elapsed.TotalSeconds,
    realTimeFactor = watch.Elapsed.TotalSeconds / reader.TotalTime.TotalSeconds,
    peakWorkingSetBytes = Process.GetCurrentProcess().PeakWorkingSet64,
    externalHttpRequests = handler.Attempts,
    managedNetworkStarts = networkEvents.Starts,
    transcript = string.Join("", result.Tokens.Select(t => t.Text)), segments = result.Tokens
};
Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(args[2]))!);
await File.WriteAllTextAsync(args[2], JsonSerializer.Serialize(evidence, new JsonSerializerOptions { WriteIndented = true }));
Console.WriteLine(JsonSerializer.Serialize(evidence));
if (handler.Attempts != 0 || networkEvents.Starts != 0 || result.Tokens.Count == 0) return 1;
return 0;

sealed class DenyNetwork : HttpMessageHandler
{
    public int Attempts;
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    { Attempts++; throw new WebException("External HTTP forbidden in local inference acceptance."); }
}

sealed class NetworkEvents : EventListener
{
    public int Starts;
    protected override void OnEventSourceCreated(EventSource source)
    {
        if (source.Name is "System.Net.Http" or "System.Net.Sockets" or "System.Net.NameResolution")
            EnableEvents(source, EventLevel.Informational);
    }
    protected override void OnEventWritten(EventWrittenEventArgs e)
    {
        if (e.EventName is "RequestStart" or "ConnectStart" or "ResolutionStart") Interlocked.Increment(ref Starts);
    }
}
