using MeetingAssistant.Core.Config;
using Xunit;

namespace MeetingAssistant.Tests;

public sealed class Sprint6G4IsolationTests
{
    [Fact]
    public async Task OfflineModelSetupRefusesBeforeAnyHttpRequest()
    {
        var previous=Environment.GetEnvironmentVariable("MEETING_ASSISTANT_OFFLINE");
        using var handler=new RejectNetwork();using var http=new System.Net.Http.HttpClient(handler);
        try
        {
            Environment.SetEnvironmentVariable("MEETING_ASSISTANT_OFFLINE","1");
            var manager=new MeetingAssistant.Core.Providers.LocalModelManager(new AppSettings(),http);
            await Assert.ThrowsAsync<InvalidOperationException>(()=>manager.DownloadAsync(MeetingAssistant.Core.Providers.LocalModelManager.Catalog[0]));
            await Assert.ThrowsAsync<InvalidOperationException>(()=>manager.DownloadDiarizationModelsAsync());
            Assert.Equal(0,handler.Calls);
        }
        finally {Environment.SetEnvironmentVariable("MEETING_ASSISTANT_OFFLINE",previous);}
    }
    private sealed class RejectNetwork : System.Net.Http.HttpMessageHandler
    {
        public int Calls;
        protected override Task<System.Net.Http.HttpResponseMessage> SendAsync(System.Net.Http.HttpRequestMessage request,CancellationToken ct)
        {Calls++;throw new InvalidOperationException("Network must not be called.");}
    }
    [Fact]
    public void ExplicitDataDirectoryOverridesStoredLocationAndSurvivesSave()
    {
        var previous=Environment.GetEnvironmentVariable("MEETING_ASSISTANT_DATA_DIRECTORY");
        var dir=Path.Combine(Path.GetTempPath(),"qa-isolation-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir,"settings.json"),"{\"DataDirectory\":\"C:\\\\stale-path\",\"LocalUserDisplayName\":\"QA\"}");
            Environment.SetEnvironmentVariable("MEETING_ASSISTANT_DATA_DIRECTORY",dir);
            var settings=AppSettings.LoadOrDefault();Assert.Equal(dir,settings.DataDirectory);Assert.Equal("QA",settings.LocalUserDisplayName);
            settings.Save();Assert.Equal(Path.Combine(dir,"settings.json"),settings.SettingsJsonPath);
            Assert.Equal(dir,AppSettings.LoadOrDefault().DataDirectory);
            Environment.SetEnvironmentVariable("MEETING_ASSISTANT_DATA_DIRECTORY","relative-qa");
            Assert.Throws<ArgumentException>(()=>AppSettings.LoadOrDefault());
        }
        finally {Environment.SetEnvironmentVariable("MEETING_ASSISTANT_DATA_DIRECTORY",previous);Directory.Delete(dir,true);}
    }

    [Fact]
    public void ExplicitOfflineSessionSuppressesAllCredentialDiscovery()
    {
        var previous=Environment.GetEnvironmentVariable("MEETING_ASSISTANT_OFFLINE");
        var dir=Path.Combine(Path.GetTempPath(),"qa-offline-"+Guid.NewGuid().ToString("N"));
        try
        {
            var store=new DpapiSecretStore(new(){DataDirectory=dir});store.Save(new("synthetic-not-a-key"));
            Environment.SetEnvironmentVariable("MEETING_ASSISTANT_OFFLINE","1");Assert.Null(store.Load().OpenAiApiKey);
            Assert.True(File.Exists(Path.Combine(dir,"secrets.dpapi")));
        }
        finally {Environment.SetEnvironmentVariable("MEETING_ASSISTANT_OFFLINE",previous);if(Directory.Exists(dir))Directory.Delete(dir,true);}
    }
}
