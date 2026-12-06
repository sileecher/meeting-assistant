using System.Text.Json;
using MeetingAssistant.Core.Config;
using MeetingAssistant.Core.Data;
using MeetingAssistant.Core.Models;
using Microsoft.Data.Sqlite;
using Xunit;

namespace MeetingAssistant.Portable.Tests;

public sealed class Sprint6G4RegressionTests
{
    [Theory]
    [InlineData("1024","512",true)]
    [InlineData("64000","8000",true)]
    [InlineData("abc","512",false)]
    [InlineData("1024","-1",false)]
    [InlineData("1024","99999999999999",false)]
    [InlineData("1024","32001",false)]
    [InlineData("79000","2000",false)]
    public void InvalidAnalysisLimitsCannotBeSavedAsDifferentEffectiveBudgets(string input,string output,bool expected)
        => Assert.Equal(expected,new AppSettings().TryParseAnalysisLimits(input,output,out _,out _));

    [Fact]
    public async Task InvalidSpeakerRenamePreservesExistingIdentityAndName()
    {
        var dir=Path.Combine(Path.GetTempPath(),"qa-speaker-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(dir);
        try
        {
            var repo=new SqliteMeetingRepository(Path.Combine(dir,"test.db"));await repo.InitializeAsync();
            await repo.UpsertMeetingAsync(new(){Id="m",Status=MeetingStatus.Completed,TranscriptSource=TranscriptSourceMode.AsyncRefined});
            await repo.ReplaceSpeakersAndSegmentsAsync("m",TranscriptSourceMode.AsyncRefined,[new(){Id="s",MeetingId="m",DisplayName="Before"}],[new(){MeetingId="m",SpeakerId="s",Text="synthetic",EndMs=1000}]);
            foreach(var invalid in new[]{" ",new string('x',121)})await Assert.ThrowsAsync<ArgumentException>(()=>repo.RenameSpeakerAsync("s",invalid));
            Assert.Equal("Before",Assert.Single(await repo.GetSpeakersAsync("m")).DisplayName);
        }
        finally {SqliteConnection.ClearAllPools();Directory.Delete(dir,true);}
    }
    [Fact]
    public async Task DiagnosticMigrationPreservesBillableHistoryAndIsIdempotent()
    {
        var dir=Path.Combine(Path.GetTempPath(),"qa-diagnostics-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var path=Path.Combine(dir,"fixture.db");var repo=new SqliteMeetingRepository(path);await repo.InitializeAsync();
            await repo.UpsertMeetingAsync(new(){Id="synthetic",Title="synthetic",Status=MeetingStatus.Completed});
            await repo.RecordAnalysisAttemptAsync(new(){MeetingId="synthetic",Outcome="MalformedResponse",InputTokens=1098,OutputTokens=1415,TotalTokens=2513,EstimatedCostAmount=0.0008173m,EstimatedCostCurrency="USD",FailureCodesJson="[\"quote_not_in_segment\"]"});
            // Recreate the pre-6G.4 table shape while preserving its row.
            await using(var conn=new SqliteConnection("Data Source="+path))
            {await conn.OpenAsync();await using var cmd=conn.CreateCommand();cmd.CommandText="ALTER TABLE analysis_attempts DROP COLUMN failure_codes_json;";await cmd.ExecuteNonQueryAsync();}
            await repo.InitializeAsync();await repo.InitializeAsync();
            var old=Assert.Single(await repo.GetAnalysisAttemptsAsync("synthetic"));Assert.Null(old.FailureCodesJson);Assert.Equal(2513,old.TotalTokens);Assert.Equal(0.0008173m,old.EstimatedCostAmount);
            await repo.RecordAnalysisAttemptAsync(new(){MeetingId="synthetic",Outcome="MalformedResponse",FailureCodesJson=JsonSerializer.Serialize(new[]{"invalid_segment_id"})});
            var current=(await repo.GetAnalysisAttemptsAsync("synthetic"))[1];Assert.Equal("[\"invalid_segment_id\"]",current.FailureCodesJson);
            Assert.Equal(2,(await repo.GetAggregateUsageSummaryAsync()).TotalAttempts);
        }
        finally {SqliteConnection.ClearAllPools();Directory.Delete(dir,true);}
    }
}
