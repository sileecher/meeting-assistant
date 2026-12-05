using System.Net.WebSockets;
using System.Text;
using System.Threading.Channels;
using MeetingAssistant.Core.Audio;
using MeetingAssistant.Core.Config;
using MeetingAssistant.Core.Data;
using MeetingAssistant.Core.Models;
using MeetingAssistant.Core.Pipeline;
using MeetingAssistant.Core.Providers;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace MeetingAssistant.Tests;

public sealed class LiveTranscriptionTests
{
    [Fact]
    public async Task RepeatedPartialAndTimedFinalEventsPersistEachUtteranceOnce()
    {
        var settings = new AppSettings { DataDirectory = Path.Combine(Path.GetTempPath(),"ma-live-"+Guid.NewGuid().ToString("N")) };
        try
        {
            var repo = new SqliteMeetingRepository(settings); await repo.InitializeAsync();
            var meeting = new MeetingRecord { CaptureMode = CaptureMode.MicOnly }; await repo.UpsertMeetingAsync(meeting);
            var fake = new FakeProvider();
            using var vad = new SileroVadProcessor((string?)null);
            await using var live = new LiveSessionCoordinator(settings,repo,()=>fake,vad,NullLogger<LiveSessionCoordinator>.Instance);
            await live.StartAsync(meeting,null);
            var draft = new RealtimeToken("Temporary",false,TranslationTokenStatus.Original,"en","1",0,100,false);
            fake.Emit([draft]); fake.Emit([draft]);
            Assert.Empty(await repo.GetSegmentsAsync(meeting.Id));
            var a = new RealtimeToken("Merhaba.",true,TranslationTokenStatus.Original,"tr","1",100,400,false);
            var endpoint = new RealtimeToken("",true,TranslationTokenStatus.None,null,null,null,null,true);
            var b = new RealtimeToken("Hello.",true,TranslationTokenStatus.Original,"en","2",500,800,false);
            fake.Emit([a,endpoint,b,endpoint]);
            fake.Emit([a,endpoint,b,endpoint]);
            // Out-of-order event: preserve its timestamps and order it in the saved view.
            fake.Emit([new("Earlier",true,TranslationTokenStatus.Original,"en","1",0,50,false),endpoint]);
            await live.StopAsync();
            var transcript = await repo.GetTranscriptAsync(meeting.Id);
            Assert.Equal(new[] { "Earlier", "Merhaba.", "Hello." },transcript.Segments.Select(s=>s.Text));
            Assert.Equal(3,transcript.Segments.Select(s=>s.Id).Distinct().Count());
            Assert.DoesNotContain(transcript.Segments,s=>s.Text.Contains("Temporary"));
            Assert.True(fake.Disposed);
        }
        finally { SqliteConnection.ClearAllPools(); Directory.Delete(settings.DataDirectory,true); }
    }

    [Fact]
    public async Task InterruptedSocketDoesNotReconnectOrSendMoreConfiguration()
    {
        var socket = new Socket(); int connections=0;
        await using var client = new SonioxRealtimeV6Client(new AppSettings(),new Secrets(),NullLogger<SonioxRealtimeV6Client>.Instance,
            (_,_)=> { connections++; return Task.FromResult<WebSocket>(socket); });
        var interrupted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        client.ErrorOccurred += (_,_)=>interrupted.TrySetResult();
        await client.ConnectAsync(new());
        await client.SendAudioAsync(new byte[32]);
        socket.Frames.Writer.TryWrite(null);
        await interrupted.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal(RealtimeConnectionState.Faulted,client.ConnectionState);
        Assert.Equal(1,connections); Assert.Equal(1,socket.TextSends);
        await client.DisconnectAsync(); Assert.True(socket.Disposed);
        await client.DisposeAsync();
    }

    [Fact]
    public async Task EndOfAudioDrainsFinalMessageAndCancellationDisposesSocket()
    {
        var socket = new Socket { FinishOnEmpty = true };
        await using var client = new SonioxRealtimeV6Client(new AppSettings(),new Secrets(),NullLogger<SonioxRealtimeV6Client>.Instance,
            (_,_)=>Task.FromResult<WebSocket>(socket));
        var final = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        client.TokenBatchReceived += (_,batch)=> { if(batch.Finished) final.TrySetResult(); };
        await client.ConnectAsync(new());
        await Assert.ThrowsAsync<InvalidOperationException>(()=>client.ConnectAsync(new()));
        await client.DisconnectAsync();
        Assert.True(final.Task.IsCompletedSuccessfully); Assert.True(socket.Disposed);
        using var cancel = new CancellationTokenSource(); cancel.Cancel();
        var failed = new SonioxRealtimeV6Client(new AppSettings(),new Secrets(),NullLogger<SonioxRealtimeV6Client>.Instance,
            (_,ct)=>Task.FromCanceled<WebSocket>(ct));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>failed.ConnectAsync(new(),cancel.Token));
        await failed.DisposeAsync();
    }

    private sealed class Secrets : ISecretStore
    { public ApiSecrets Load()=>new("synthetic-key",null); public void Save(ApiSecrets secrets)=>throw new NotSupportedException(); }

    private sealed class Socket : WebSocket
    {
        public Channel<string?> Frames = Channel.CreateUnbounded<string?>();
        public bool Disposed, FinishOnEmpty;
        public int TextSends;
        public override WebSocketCloseStatus? CloseStatus=>null;
        public override string? CloseStatusDescription=>null;
        public override WebSocketState State=>Disposed?WebSocketState.Closed:WebSocketState.Open;
        public override string? SubProtocol=>null;
        public override void Abort()=>Dispose();
        public override Task CloseAsync(WebSocketCloseStatus status,string? description,CancellationToken ct)=>Task.CompletedTask;
        public override Task CloseOutputAsync(WebSocketCloseStatus status,string? description,CancellationToken ct)=>Task.CompletedTask;
        public override void Dispose()=>Disposed=true;
        public override async Task<WebSocketReceiveResult> ReceiveAsync(ArraySegment<byte> buffer,CancellationToken ct)
        {
            var frame=await Frames.Reader.ReadAsync(ct);
            if(frame is null) throw new WebSocketException("Synthetic interruption");
            var bytes=Encoding.UTF8.GetBytes(frame); bytes.CopyTo(buffer.Array!,buffer.Offset);
            return new(bytes.Length,WebSocketMessageType.Text,true);
        }
        public override Task SendAsync(ArraySegment<byte> buffer,WebSocketMessageType type,bool end,CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if(type==WebSocketMessageType.Text) TextSends++;
            if(type==WebSocketMessageType.Binary && buffer.Count==0 && FinishOnEmpty)
                Frames.Writer.TryWrite("{\"tokens\":[{\"text\":\"Final\",\"is_final\":true}],\"finished\":true}");
            return Task.CompletedTask;
        }
    }

    private sealed class FakeProvider : IRealtimeTranslationProvider
    {
        public bool Disposed;
        public RealtimeConnectionState ConnectionState=>RealtimeConnectionState.Connected;
        public event EventHandler<RealtimeTokenBatch>? TokenBatchReceived;
        public event EventHandler<RealtimeConnectionState>? ConnectionStateChanged {add{} remove{}}
        public event EventHandler<string>? ErrorOccurred {add{} remove{}}
        public void Emit(IReadOnlyList<RealtimeToken> tokens)=>TokenBatchReceived?.Invoke(this,new(AudioChannelKind.Single,tokens,false));
        public Task ConnectAsync(RealtimeSessionOptions options,CancellationToken ct=default)=>Task.CompletedTask;
        public Task SendAudioAsync(ReadOnlyMemory<byte> audio,CancellationToken ct=default)=>Task.CompletedTask;
        public Task SendFinalizeAsync(CancellationToken ct=default)=>Task.CompletedTask;
        public Task SendKeepAliveAsync(CancellationToken ct=default)=>Task.CompletedTask;
        public Task DisconnectAsync(CancellationToken ct=default)=>Task.CompletedTask;
        public ValueTask DisposeAsync(){Disposed=true;return ValueTask.CompletedTask;}
    }
}
