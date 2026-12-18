using System.Text.Json;
using MeetingAssistant.Core.Config;
using MeetingAssistant.Core.Models;
using MeetingAssistant.Core.Providers;
using Microsoft.Data.Sqlite;

namespace MeetingAssistant.Core.Data;

public sealed record MeetingTranscript(IReadOnlyList<SpeakerRecord> Speakers, IReadOnlyList<TranscriptSegment> Segments);

public interface IMeetingRepository
{
    Task AssignSegmentSpeakerAsync(string meetingId, long segmentId, string displayName, CancellationToken ct = default);
    Task InitializeAsync(CancellationToken ct = default);
    Task UpsertMeetingAsync(MeetingRecord meeting, CancellationToken ct = default);
    Task UpdateMeetingStatusAsync(string meetingId, MeetingStatus status, string? errorMessage = null, CancellationToken ct = default);
    Task UpdateExternalJobsJsonAsync(string meetingId, string externalJobsJson, CancellationToken ct = default);
    Task<MeetingRecord?> GetMeetingAsync(string meetingId, CancellationToken ct = default);
    Task<IReadOnlyList<MeetingRecord>> ListMeetingsAsync(CancellationToken ct = default);
    Task<IReadOnlyList<MeetingRecord>> SearchMeetingsAsync(
        string? query = null,
        MeetingStatus? statusFilter = null,
        MeetingTypeKind? meetingTypeFilter = null,
        bool sortAscending = false,
        CancellationToken ct = default) => ListMeetingsAsync(ct);
    Task RenameMeetingAsync(string meetingId, string newTitle, CancellationToken ct = default)
        => Task.CompletedTask;
    Task<bool> DeleteMeetingAsync(string meetingId, bool deleteRecordingDirectory = false, CancellationToken ct = default)
        => Task.FromResult(false);
    Task<IReadOnlyList<MeetingRecord>> GetRecoverableMeetingsAsync(CancellationToken ct = default);
    Task<AsyncSttTranscriptResult?> GetTrackTranscriptAsync(string meetingId, AudioChannelKind channel, CancellationToken ct = default);
    Task SaveTrackTranscriptAsync(string meetingId, AudioChannelKind channel, AsyncSttTranscriptResult transcript, CancellationToken ct = default);

    Task ReplaceSpeakersAndSegmentsAsync(
        string meetingId,
        TranscriptSourceMode mode,
        IReadOnlyList<SpeakerRecord> speakers,
        IReadOnlyList<TranscriptSegment> segments,
        CancellationToken ct = default);

    Task<long> InsertRealtimeSegmentAsync(
        SpeakerRecord speaker,
        TranscriptSegment segment,
        SegmentTranslation? translation,
        CancellationToken ct = default);

    Task<IReadOnlyList<SpeakerRecord>> GetSpeakersAsync(string meetingId, CancellationToken ct = default);
    Task<IReadOnlyList<TranscriptSegment>> GetSegmentsAsync(string meetingId, CancellationToken ct = default);
    Task<MeetingTranscript> GetTranscriptAsync(string meetingId, CancellationToken ct = default);
    Task<Dictionary<long, string>> GetTranslationsBySegmentAsync(string meetingId, CancellationToken ct = default);
    Task RenameSpeakerAsync(string speakerId, string newDisplayName, CancellationToken ct = default);
    Task MergeSpeakerAsync(string sourceSpeakerId, string targetSpeakerId, CancellationToken ct = default);
    Task SetSpeakerFilteredAsync(string speakerId, bool isFiltered, CancellationToken ct = default);
    Task SetSegmentExcludedAsync(string meetingId, long segmentId, bool excluded, CancellationToken ct = default);
    Task SaveReportAsync(MeetingReportRecord report, CancellationToken ct = default);
    Task<MeetingReportRecord?> GetLatestReportAsync(string meetingId, CancellationToken ct = default);
    Task<MeetingReportRecord?> GetReportByAnalysisIdentityAsync(string meetingId, string analysisIdentity, CancellationToken ct = default)
        => Task.FromResult<MeetingReportRecord?>(null);
    Task RecordAnalysisAttemptAsync(AnalysisAttemptRecord attempt, CancellationToken ct = default)
        => Task.CompletedTask;
    Task<IReadOnlyList<AnalysisAttemptRecord>> GetAnalysisAttemptsAsync(string meetingId, CancellationToken ct = default)
        => Task.FromResult<IReadOnlyList<AnalysisAttemptRecord>>(Array.Empty<AnalysisAttemptRecord>());
    Task<AggregateUsageSummary> GetAggregateUsageSummaryAsync(CancellationToken ct = default)
        => Task.FromResult(new AggregateUsageSummary(0, 0, 0, 0, 0, 0, 0, 0, 0, null, null));

    // Phase 2: Manual editing, undo, versioned runs, and content-addressed caches
    Task<(long FirstId, long SecondId)> SplitSegmentAsync(string meetingId, long segmentId, int splitTextIndex, long? splitTimeMs = null, CancellationToken ct = default)
        => throw new NotSupportedException();
    Task<long> MergeSegmentsAsync(string meetingId, long firstSegmentId, long secondSegmentId, CancellationToken ct = default)
        => throw new NotSupportedException();
    Task SetSegmentRedactedAsync(string meetingId, long segmentId, bool redacted, string? redactedText = null, CancellationToken ct = default)
        => Task.CompletedTask;
    Task<bool> UndoLastTranscriptEditAsync(string meetingId, CancellationToken ct = default)
        => Task.FromResult(false);
    Task<bool> HasUndoableTranscriptEditAsync(string meetingId, CancellationToken ct = default)
        => Task.FromResult(false);

    Task CreateTranscriptRunAsync(TranscriptRunRecord run, CancellationToken ct = default)
        => Task.CompletedTask;
    Task UpdateTranscriptRunStatusAsync(string runId, string status, bool? isActive = null, CancellationToken ct = default)
        => Task.CompletedTask;
    Task<IReadOnlyList<TranscriptRunRecord>> GetTranscriptRunsAsync(string meetingId, CancellationToken ct = default)
        => Task.FromResult<IReadOnlyList<TranscriptRunRecord>>(Array.Empty<TranscriptRunRecord>());
    Task SaveTranscriptVersionSnapshotAsync(string runId, string meetingId, IReadOnlyList<SpeakerRecord> speakers, IReadOnlyList<TranscriptSegment> segments, CancellationToken ct = default)
        => Task.CompletedTask;
    Task<MeetingTranscript?> GetTranscriptVersionSnapshotAsync(string runId, CancellationToken ct = default)
        => Task.FromResult<MeetingTranscript?>(null);
    Task PromoteTranscriptRunAsync(string meetingId, string runId, IReadOnlyList<SpeakerRecord> speakers, IReadOnlyList<TranscriptSegment> segments, CancellationToken ct = default, string? sttProvider = null)
        => ReplaceSpeakersAndSegmentsAsync(meetingId, TranscriptSourceMode.AsyncRefined, speakers, segments, ct);
    Task<bool> RollbackToTranscriptRunAsync(string meetingId, string targetRunId, CancellationToken ct = default)
        => Task.FromResult(false);

    Task<RawTrackTranscriptCacheEntry?> GetRawTrackTranscriptCacheAsync(string cacheKey, CancellationToken ct = default)
        => Task.FromResult<RawTrackTranscriptCacheEntry?>(null);
    Task<RawTrackTranscriptCacheEntry?> GetLatestRawTrackTranscriptCacheAsync(string meetingId, AudioChannelKind channel, string? provider = null, CancellationToken ct = default)
        => Task.FromResult<RawTrackTranscriptCacheEntry?>(null);
    Task SaveRawTrackTranscriptCacheAsync(RawTrackTranscriptCacheEntry entry, CancellationToken ct = default)
        => Task.CompletedTask;
    Task<DiarizationCacheEntry?> GetDiarizationCacheAsync(string cacheKey, CancellationToken ct = default)
        => Task.FromResult<DiarizationCacheEntry?>(null);
    Task SaveDiarizationCacheAsync(DiarizationCacheEntry entry, CancellationToken ct = default)
        => Task.CompletedTask;

    // Phase 3: Persistent remote job lifecycle & cleanup tracking (survives local meeting deletion)
    Task UpsertRemoteJobAsync(RemoteJobRecord job, CancellationToken ct = default)
        => Task.CompletedTask;
    Task<RemoteJobRecord?> GetRemoteJobAsync(string jobId, CancellationToken ct = default)
        => Task.FromResult<RemoteJobRecord?>(null);
    Task<IReadOnlyList<RemoteJobRecord>> GetRemoteJobsForMeetingAsync(string meetingId, CancellationToken ct = default)
        => Task.FromResult<IReadOnlyList<RemoteJobRecord>>(Array.Empty<RemoteJobRecord>());
    Task<IReadOnlyList<RemoteJobRecord>> GetPendingRemoteJobsAsync(CancellationToken ct = default)
        => Task.FromResult<IReadOnlyList<RemoteJobRecord>>(Array.Empty<RemoteJobRecord>());

    // Phase 5: Opt-in local voice profile encrypted storage and safe speaker suggestion lifecycle
    Task UpsertVoiceProfileAsync(StoredVoiceProfileRow profile, CancellationToken ct = default)
        => Task.CompletedTask;
    Task<IReadOnlyList<StoredVoiceProfileRow>> ListVoiceProfilesAsync(CancellationToken ct = default)
        => Task.FromResult<IReadOnlyList<StoredVoiceProfileRow>>(Array.Empty<StoredVoiceProfileRow>());
    Task SetVoiceProfileEnabledAsync(string profileId, bool enabled, CancellationToken ct = default)
        => Task.CompletedTask;
    Task DeleteVoiceProfileAsync(string profileId, CancellationToken ct = default)
        => Task.CompletedTask;
    Task SetSpeakerProfileSuggestionAsync(string meetingId, string speakerId, string profileId, string suggestedName, CancellationToken ct = default)
        => Task.CompletedTask;
    Task AcceptSpeakerProfileSuggestionAsync(string meetingId, string speakerId, string profileId, string displayName, CancellationToken ct = default)
        => Task.CompletedTask;
    Task RejectSpeakerProfileSuggestionAsync(string meetingId, string speakerId, CancellationToken ct = default)
        => Task.CompletedTask;
}

/// <summary>
/// Lightweight SQLite WAL repository matching the architecture schema.
/// </summary>
public sealed class SqliteMeetingRepository : IMeetingRepository
{
    /// <summary>Manual attribution keeps segment/evidence IDs, text, exclusions and reports intact.</summary>
    public async Task AssignSegmentSpeakerAsync(string meetingId, long segmentId, string displayName, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(displayName)) throw new ArgumentException(AppText.Get("Local.SpeakerName"));
        displayName = displayName.Trim();
        if (displayName.Length > 120) throw new ArgumentException(AppText.Get("Local.SpeakerName"));
        await using var conn = await OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync(ct).ConfigureAwait(false);
        await using var lookup = conn.CreateCommand(); lookup.Transaction = tx;
        lookup.CommandText = $"""
            SELECT s.source_channel FROM transcript_segments t
            JOIN speakers s ON s.id = t.speaker_id JOIN meetings ON meetings.id = t.meeting_id
            WHERE t.id = $sid AND t.meeting_id = $mid AND t.source_mode = {CanonicalSource};
            """;
        lookup.Parameters.AddWithValue("$sid", segmentId); lookup.Parameters.AddWithValue("$mid", meetingId);
        var channel = await lookup.ExecuteScalarAsync(ct).ConfigureAwait(false) as string
            ?? throw new InvalidOperationException(AppText.Get("Local.SpeakerName"));
        await using var find = conn.CreateCommand(); find.Transaction = tx;
        find.CommandText = "SELECT id FROM speakers WHERE meeting_id = $mid AND display_name = $name AND source_channel = $channel AND merged_into_speaker_id IS NULL LIMIT 1;";
        find.Parameters.AddWithValue("$mid", meetingId); find.Parameters.AddWithValue("$name", displayName); find.Parameters.AddWithValue("$channel", channel);
        var speakerId = await find.ExecuteScalarAsync(ct).ConfigureAwait(false) as string;
        await RecordUndoSnapshotInternalAsync(conn, tx, meetingId, "AssignSegmentSpeaker", ct).ConfigureAwait(false);
        if (speakerId is null)
        {
            speakerId = Guid.NewGuid().ToString("N");
            await UpsertSpeakerInternalAsync(conn, tx, new SpeakerRecord { Id = speakerId, MeetingId = meetingId,
                SourceChannel = Enum.Parse<AudioChannelKind>(channel), RawLabel = "manual_" + speakerId,
                AutomaticRawLabel = "manual_" + speakerId,
                DisplayName = displayName, VerifiedDisplayName = displayName, NeedsReview = false }, ct).ConfigureAwait(false);
        }
        else
        {
            await using var verifyCmd = conn.CreateCommand(); verifyCmd.Transaction = tx;
            verifyCmd.CommandText = "UPDATE speakers SET verified_display_name = $name, needs_review = 0 WHERE id = $sid;";
            verifyCmd.Parameters.AddWithValue("$name", displayName); verifyCmd.Parameters.AddWithValue("$sid", speakerId);
            await verifyCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
        await using var update = conn.CreateCommand(); update.Transaction = tx;
        update.CommandText = "UPDATE transcript_segments SET speaker_id = $speaker WHERE id = $sid AND meeting_id = $mid;";
        update.Parameters.AddWithValue("$speaker", speakerId); update.Parameters.AddWithValue("$sid", segmentId); update.Parameters.AddWithValue("$mid", meetingId);
        await update.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        await using var stats = conn.CreateCommand(); stats.Transaction = tx;
        stats.CommandText = """
            UPDATE speakers SET
              total_duration_ms = COALESCE((SELECT SUM(MAX(0, end_ms-start_ms)) FROM transcript_segments WHERE speaker_id = speakers.id AND is_filler = 0 AND source_mode = (SELECT COALESCE(transcript_source, 'Realtime') FROM meetings WHERE id = $mid)),0),
              segment_count = (SELECT COUNT(*) FROM transcript_segments WHERE speaker_id = speakers.id AND is_filler = 0 AND source_mode = (SELECT COALESCE(transcript_source, 'Realtime') FROM meetings WHERE id = $mid)),
              sample_start_ms = COALESCE((SELECT start_ms FROM transcript_segments WHERE speaker_id = speakers.id AND is_filler = 0 AND source_mode = (SELECT COALESCE(transcript_source, 'Realtime') FROM meetings WHERE id = $mid) ORDER BY start_ms, seq_no LIMIT 1),0),
              sample_end_ms = COALESCE((SELECT MIN(end_ms, start_ms + 5000) FROM transcript_segments WHERE speaker_id = speakers.id AND is_filler = 0 AND source_mode = (SELECT COALESCE(transcript_source, 'Realtime') FROM meetings WHERE id = $mid) ORDER BY start_ms, seq_no LIMIT 1),0)
            WHERE meeting_id = $mid;
            """;
        stats.Parameters.AddWithValue("$mid", meetingId); await stats.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        await tx.CommitAsync(ct).ConfigureAwait(false);
    }
    private const string CanonicalSource = "COALESCE(meetings.transcript_source, 'Realtime')";
    private readonly string _connectionString;
    private readonly string _dbPath;

    public SqliteMeetingRepository(AppSettings settings)
        : this(settings.DatabasePath)
    {
    }

    public SqliteMeetingRepository(string databasePath)
    {
        _dbPath = databasePath;
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            ForeignKeys = true,
            DefaultTimeout = 5
        }.ToString();
    }

    private async Task<SqliteConnection> OpenConnectionAsync(CancellationToken ct)
    {
        var dir = Path.GetDirectoryName(_dbPath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        var conn = new SqliteConnection(_connectionString);
        try
        {
            await conn.OpenAsync(ct).ConfigureAwait(false);
            return conn;
        }
        catch
        {
            await conn.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    public async Task InitializeAsync(CancellationToken ct = default)
    {
        await using var conn = await OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            PRAGMA journal_mode=WAL;

            CREATE TABLE IF NOT EXISTS meetings (
                id TEXT PRIMARY KEY,
                title TEXT NOT NULL,
                meeting_date TEXT NOT NULL,
                capture_mode TEXT NOT NULL,
                local_multi_speaker INTEGER NOT NULL DEFAULT 0,
                target_app_name TEXT,
                live_translation_enabled INTEGER NOT NULL DEFAULT 1,
                preferred_language TEXT NOT NULL DEFAULT 'tr',
                status TEXT NOT NULL,
                transcript_source TEXT,
                stt_provider TEXT NOT NULL,
                external_jobs_json TEXT NOT NULL DEFAULT '[]',
                audio_tracks_json TEXT NOT NULL DEFAULT '[]',
                playback_audio_path TEXT,
                duration_ms INTEGER NOT NULL DEFAULT 0,
                glossary_json TEXT NOT NULL DEFAULT '{}',
                audio_settings_json TEXT NOT NULL DEFAULT '{}',
                retry_count INTEGER NOT NULL DEFAULT 0,
                error_message TEXT,
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS voice_profiles (
                id TEXT PRIMARY KEY,
                name TEXT NOT NULL,
                embedding_vec BLOB,
                updated_at TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS speakers (
                id TEXT PRIMARY KEY,
                meeting_id TEXT NOT NULL REFERENCES meetings(id) ON DELETE CASCADE,
                source_channel TEXT NOT NULL,
                raw_label TEXT NOT NULL,
                display_name TEXT NOT NULL,
                total_duration_ms INTEGER NOT NULL DEFAULT 0,
                segment_count INTEGER NOT NULL DEFAULT 0,
                is_filtered INTEGER NOT NULL DEFAULT 0,
                needs_review INTEGER NOT NULL DEFAULT 0,
                merged_into_speaker_id TEXT,
                voice_profile_id TEXT REFERENCES voice_profiles(id),
                sample_start_ms INTEGER NOT NULL DEFAULT 0,
                sample_end_ms INTEGER NOT NULL DEFAULT 0
            );

            CREATE TABLE IF NOT EXISTS transcript_segments (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                meeting_id TEXT NOT NULL REFERENCES meetings(id) ON DELETE CASCADE,
                speaker_id TEXT NOT NULL REFERENCES speakers(id) ON DELETE CASCADE,
                source_mode TEXT NOT NULL,
                seq_no INTEGER NOT NULL,
                start_ms INTEGER NOT NULL,
                end_ms INTEGER NOT NULL,
                primary_language TEXT NOT NULL,
                languages_json TEXT NOT NULL DEFAULT '[]',
                is_filler INTEGER NOT NULL DEFAULT 0,
                excluded_from_report INTEGER NOT NULL DEFAULT 0,
                text TEXT NOT NULL,
                edited_text TEXT
            );

            CREATE TABLE IF NOT EXISTS segment_translations (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                segment_id INTEGER NOT NULL REFERENCES transcript_segments(id) ON DELETE CASCADE,
                target_lang TEXT NOT NULL,
                translated_text TEXT NOT NULL,
                provider TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS meeting_reports (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                meeting_id TEXT NOT NULL REFERENCES meetings(id) ON DELETE CASCADE,
                version INTEGER NOT NULL,
                input_fingerprint TEXT NOT NULL,
                meeting_type TEXT NOT NULL,
                report_json TEXT NOT NULL,
                unverified_count INTEGER NOT NULL DEFAULT 0,
                model_name TEXT NOT NULL,
                created_at TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS stt_track_results (
                meeting_id TEXT NOT NULL REFERENCES meetings(id) ON DELETE CASCADE,
                source_channel TEXT NOT NULL,
                result_json TEXT NOT NULL,
                PRIMARY KEY (meeting_id, source_channel)
            );

            CREATE INDEX IF NOT EXISTS idx_segments_meeting_time ON transcript_segments(meeting_id, start_ms, seq_no);
            CREATE INDEX IF NOT EXISTS idx_speakers_meeting ON speakers(meeting_id);
            """;
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);

        await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync(ct).ConfigureAwait(false);
        cmd.Transaction = tx;
        if (!await HasColumnAsync(conn, tx, "meetings", "transcript_source", ct).ConfigureAwait(false))
        {
            cmd.CommandText = """
                ALTER TABLE meetings ADD COLUMN transcript_source TEXT;
                UPDATE meetings SET transcript_source = 'AsyncRefined'
                WHERE EXISTS (
                    SELECT 1 FROM transcript_segments
                    WHERE meeting_id = meetings.id AND source_mode = 'AsyncRefined'
                );
                """;
            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        if (!await HasColumnAsync(conn, tx, "speakers", "needs_review", ct).ConfigureAwait(false))
        {
            // Existing unmerged speakers could only have been auto-filtered by duration.
            cmd.CommandText = """
                ALTER TABLE speakers ADD COLUMN needs_review INTEGER NOT NULL DEFAULT 0;
                UPDATE speakers SET needs_review = 1, is_filtered = 0
                WHERE is_filtered = 1 AND COALESCE(merged_into_speaker_id, '') = '';
                """;
            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
        if (!await HasColumnAsync(conn, tx, "transcript_segments", "excluded_from_report", ct).ConfigureAwait(false))
        {
            cmd.CommandText = "ALTER TABLE transcript_segments ADD COLUMN excluded_from_report INTEGER NOT NULL DEFAULT 0;";
            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
        var reportColumns = new (string Name, string Definition)[]
        {
            ("analysis_identity", "TEXT"),
            ("input_tokens", "INTEGER"),
            ("output_tokens", "INTEGER"),
            ("total_tokens", "INTEGER"),
            ("cached_input_tokens", "INTEGER"),
            ("estimated_cost_amount", "TEXT"),
            ("estimated_cost_currency", "TEXT"),
            ("estimated_cost_basis", "TEXT")
        };
        foreach (var (colName, colDef) in reportColumns)
        {
            if (!await HasColumnAsync(conn, tx, "meeting_reports", colName, ct).ConfigureAwait(false))
            {
                cmd.CommandText = $"ALTER TABLE meeting_reports ADD COLUMN {colName} {colDef};";
                await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }
        }
        cmd.CommandText = """
            CREATE INDEX IF NOT EXISTS idx_reports_meeting_identity ON meeting_reports(meeting_id, analysis_identity);
            CREATE TABLE IF NOT EXISTS analysis_attempts (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                meeting_id TEXT NOT NULL REFERENCES meetings(id) ON DELETE CASCADE,
                analysis_identity TEXT NOT NULL,
                configured_model TEXT NOT NULL,
                provider_model TEXT,
                outcome TEXT NOT NULL,
                input_tokens INTEGER,
                output_tokens INTEGER,
                reasoning_tokens INTEGER,
                cached_input_tokens INTEGER,
                total_tokens INTEGER,
                estimated_cost_amount TEXT,
                estimated_cost_currency TEXT,
                pricing_snapshot_json TEXT,
                created_at TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS idx_attempts_meeting ON analysis_attempts(meeting_id, created_at);
            """;
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        if (!await HasColumnAsync(conn, tx, "analysis_attempts", "failure_codes_json", ct).ConfigureAwait(false))
        {
            cmd.CommandText = "ALTER TABLE analysis_attempts ADD COLUMN failure_codes_json TEXT;";
            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        // Phase 1-3 idempotent schema extensions
        var meetingExtraColumns = new (string Name, string Definition)[]
        {
            ("is_meeting_date_verified", "INTEGER NOT NULL DEFAULT 0"),
            ("active_transcript_run_id", "TEXT")
        };
        foreach (var (colName, colDef) in meetingExtraColumns)
        {
            if (!await HasColumnAsync(conn, tx, "meetings", colName, ct).ConfigureAwait(false))
            {
                cmd.CommandText = $"ALTER TABLE meetings ADD COLUMN {colName} {colDef};";
                await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }
        }

        var speakerExtraColumns = new (string Name, string Definition)[]
        {
            ("automatic_raw_label", "TEXT"),
            ("suggested_profile_name", "TEXT"),
            ("verified_display_name", "TEXT"),
            ("run_id", "TEXT")
        };
        foreach (var (colName, colDef) in speakerExtraColumns)
        {
            if (!await HasColumnAsync(conn, tx, "speakers", colName, ct).ConfigureAwait(false))
            {
                cmd.CommandText = $"ALTER TABLE speakers ADD COLUMN {colName} {colDef};";
                await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }
        }

        var segmentExtraColumns = new (string Name, string Definition)[]
        {
            ("run_id", "TEXT"),
            ("stable_segment_key", "TEXT"),
            ("source_tokens_json", "TEXT NOT NULL DEFAULT '[]'"),
            ("review_reasons_json", "TEXT NOT NULL DEFAULT '[]'"),
            ("is_redacted", "INTEGER NOT NULL DEFAULT 0")
        };
        foreach (var (colName, colDef) in segmentExtraColumns)
        {
            if (!await HasColumnAsync(conn, tx, "transcript_segments", colName, ct).ConfigureAwait(false))
            {
                cmd.CommandText = $"ALTER TABLE transcript_segments ADD COLUMN {colName} {colDef};";
                await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }
        }

        var voiceProfileExtraColumns = new (string Name, string Definition)[]
        {
            ("encrypted_payload", "BLOB"),
            ("model_version", "TEXT NOT NULL DEFAULT ''"),
            ("is_enabled", "INTEGER NOT NULL DEFAULT 1"),
            ("sample_count", "INTEGER NOT NULL DEFAULT 0"),
            ("created_at", "TEXT")
        };
        foreach (var (colName, colDef) in voiceProfileExtraColumns)
        {
            if (!await HasColumnAsync(conn, tx, "voice_profiles", colName, ct).ConfigureAwait(false))
            {
                cmd.CommandText = $"ALTER TABLE voice_profiles ADD COLUMN {colName} {colDef};";
                await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }
        }

        // Repair legacy double-prefixed unknown speakers and ensure unknown speakers always require review.
        cmd.CommandText = """
            UPDATE speakers
            SET raw_label = 'speaker_unknown',
                automatic_raw_label = COALESCE(automatic_raw_label, 'speaker_unknown'),
                needs_review = 1
            WHERE LOWER(raw_label) IN ('unknown', 'speaker_unknown', 'speaker_speaker_unknown');

            CREATE TABLE IF NOT EXISTS transcript_runs (
                run_id TEXT PRIMARY KEY,
                meeting_id TEXT NOT NULL REFERENCES meetings(id) ON DELETE CASCADE,
                version_number INTEGER NOT NULL,
                provider TEXT NOT NULL,
                model_version TEXT NOT NULL,
                source_channel TEXT NOT NULL,
                operation_kind TEXT NOT NULL,
                trigger_action TEXT NOT NULL,
                based_on_run_id TEXT,
                effective_options_json TEXT NOT NULL DEFAULT '{}',
                status TEXT NOT NULL,
                is_active INTEGER NOT NULL DEFAULT 0,
                created_at TEXT NOT NULL,
                completed_at TEXT
            );
            CREATE INDEX IF NOT EXISTS idx_runs_meeting ON transcript_runs(meeting_id, version_number DESC);

            CREATE TABLE IF NOT EXISTS transcript_version_snapshots (
                run_id TEXT PRIMARY KEY REFERENCES transcript_runs(run_id) ON DELETE CASCADE,
                meeting_id TEXT NOT NULL REFERENCES meetings(id) ON DELETE CASCADE,
                speakers_json TEXT NOT NULL,
                segments_json TEXT NOT NULL,
                created_at TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS raw_stt_cache (
                cache_key TEXT PRIMARY KEY,
                meeting_id TEXT NOT NULL REFERENCES meetings(id) ON DELETE CASCADE,
                source_channel TEXT NOT NULL,
                audio_hash TEXT NOT NULL,
                prep_version TEXT NOT NULL,
                provider TEXT NOT NULL,
                model_version TEXT NOT NULL,
                language TEXT NOT NULL,
                effective_options_json TEXT NOT NULL,
                result_json TEXT NOT NULL,
                created_at TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS idx_raw_stt_meeting_channel ON raw_stt_cache(meeting_id, source_channel, created_at DESC);

            CREATE TABLE IF NOT EXISTS meeting_raw_stt_links (
                meeting_id TEXT NOT NULL REFERENCES meetings(id) ON DELETE CASCADE,
                source_channel TEXT NOT NULL,
                provider TEXT NOT NULL,
                cache_key TEXT NOT NULL,
                audio_hash TEXT NOT NULL,
                prep_version TEXT NOT NULL,
                model_version TEXT NOT NULL,
                language TEXT NOT NULL,
                effective_options_json TEXT NOT NULL,
                result_json TEXT NOT NULL,
                created_at TEXT NOT NULL,
                PRIMARY KEY (meeting_id, source_channel, provider, cache_key)
            );
            CREATE INDEX IF NOT EXISTS idx_meeting_raw_stt_lookup ON meeting_raw_stt_links(meeting_id, source_channel, created_at DESC);
            CREATE INDEX IF NOT EXISTS idx_meeting_raw_stt_cache_key ON meeting_raw_stt_links(cache_key);

            INSERT OR IGNORE INTO meeting_raw_stt_links (
                meeting_id, source_channel, provider, cache_key, audio_hash, prep_version,
                model_version, language, effective_options_json, result_json, created_at
            )
            SELECT meeting_id, source_channel, provider, cache_key, audio_hash, prep_version,
                   model_version, language, effective_options_json, result_json, created_at
            FROM raw_stt_cache;

            CREATE TABLE IF NOT EXISTS diarization_cache (
                cache_key TEXT PRIMARY KEY,
                meeting_id TEXT NOT NULL REFERENCES meetings(id) ON DELETE CASCADE,
                source_channel TEXT NOT NULL,
                raw_transcript_cache_key TEXT NOT NULL,
                diarization_model TEXT NOT NULL,
                cluster_threshold REAL NOT NULL,
                expected_speaker_count INTEGER,
                segments_json TEXT NOT NULL,
                created_at TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS transcript_edit_history (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                meeting_id TEXT NOT NULL REFERENCES meetings(id) ON DELETE CASCADE,
                action_kind TEXT NOT NULL,
                before_speakers_json TEXT NOT NULL,
                before_segments_json TEXT NOT NULL,
                created_at TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS idx_edit_history_meeting ON transcript_edit_history(meeting_id, id DESC);

            CREATE TABLE IF NOT EXISTS remote_jobs (
                id TEXT PRIMARY KEY,
                meeting_id TEXT NOT NULL,
                run_id TEXT NOT NULL,
                source_channel TEXT NOT NULL,
                provider TEXT NOT NULL,
                state TEXT NOT NULL,
                cleanup_state TEXT NOT NULL,
                remote_file_id TEXT,
                remote_transcription_id TEXT,
                client_reference_id TEXT NOT NULL,
                consent_fingerprint TEXT NOT NULL,
                model_version TEXT NOT NULL,
                language_hints_json TEXT NOT NULL DEFAULT '[]',
                audio_duration_ms INTEGER NOT NULL DEFAULT 0,
                transcription_deleted INTEGER NOT NULL DEFAULT 0,
                file_deleted INTEGER NOT NULL DEFAULT 0,
                last_error_code TEXT,
                last_error_message TEXT,
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS idx_remote_jobs_meeting ON remote_jobs(meeting_id, updated_at DESC);
            """;
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        await tx.CommitAsync(ct).ConfigureAwait(false);
    }

    private static async Task<bool> HasColumnAsync(
        SqliteConnection conn, SqliteTransaction tx, string table, string column, CancellationToken ct)
    {
        await using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT COUNT(*) FROM pragma_table_info($table) WHERE name = $column;";
        cmd.Parameters.AddWithValue("$table", table);
        cmd.Parameters.AddWithValue("$column", column);
        return Convert.ToInt32(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false)) > 0;
    }

    public async Task UpsertMeetingAsync(MeetingRecord meeting, CancellationToken ct = default)
    {
        meeting.UpdatedAt = DateTimeOffset.UtcNow;
        await using var conn = await OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO meetings (
                id, title, meeting_date, capture_mode, local_multi_speaker, target_app_name,
                live_translation_enabled, preferred_language, status, transcript_source, stt_provider,
                external_jobs_json, audio_tracks_json, playback_audio_path, duration_ms,
                glossary_json, audio_settings_json, retry_count, error_message,
                is_meeting_date_verified, active_transcript_run_id, created_at, updated_at
            ) VALUES (
                $id, $title, $meeting_date, $capture_mode, $local_multi_speaker, $target_app_name,
                $live_translation_enabled, $preferred_language, $status, $transcript_source, $stt_provider,
                $external_jobs_json, $audio_tracks_json, $playback_audio_path, $duration_ms,
                $glossary_json, $audio_settings_json, $retry_count, $error_message,
                $is_date_verified, $active_run_id, $created_at, $updated_at
            )
            ON CONFLICT(id) DO UPDATE SET
                title = excluded.title,
                meeting_date = excluded.meeting_date,
                preferred_language = excluded.preferred_language,
                status = excluded.status,
                transcript_source = COALESCE(excluded.transcript_source, meetings.transcript_source),
                stt_provider = excluded.stt_provider,
                external_jobs_json = excluded.external_jobs_json,
                audio_tracks_json = excluded.audio_tracks_json,
                playback_audio_path = excluded.playback_audio_path,
                duration_ms = excluded.duration_ms,
                glossary_json = excluded.glossary_json,
                audio_settings_json = excluded.audio_settings_json,
                retry_count = excluded.retry_count,
                error_message = excluded.error_message,
                is_meeting_date_verified = excluded.is_meeting_date_verified,
                active_transcript_run_id = COALESCE(excluded.active_transcript_run_id, meetings.active_transcript_run_id),
                updated_at = excluded.updated_at;
            """;

        cmd.Parameters.AddWithValue("$id", meeting.Id);
        cmd.Parameters.AddWithValue("$title", meeting.Title);
        cmd.Parameters.AddWithValue("$meeting_date", meeting.MeetingDate.ToString("yyyy-MM-dd"));
        cmd.Parameters.AddWithValue("$capture_mode", meeting.CaptureMode.ToString());
        cmd.Parameters.AddWithValue("$local_multi_speaker", meeting.LocalMultiSpeaker ? 1 : 0);
        cmd.Parameters.AddWithValue("$target_app_name", (object?)meeting.TargetAppName ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$live_translation_enabled", meeting.LiveTranslationEnabled ? 1 : 0);
        cmd.Parameters.AddWithValue("$preferred_language", meeting.PreferredLanguage);
        cmd.Parameters.AddWithValue("$status", meeting.Status.ToString());
        cmd.Parameters.AddWithValue("$transcript_source", (object?)meeting.TranscriptSource?.ToString() ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$stt_provider", meeting.SttProvider);
        cmd.Parameters.AddWithValue("$external_jobs_json", meeting.ExternalJobsJson);
        cmd.Parameters.AddWithValue("$audio_tracks_json", meeting.AudioTracksJson);
        cmd.Parameters.AddWithValue("$playback_audio_path", (object?)meeting.PlaybackAudioPath ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$duration_ms", meeting.DurationMs);
        cmd.Parameters.AddWithValue("$glossary_json", meeting.GlossaryJson);
        cmd.Parameters.AddWithValue("$audio_settings_json", meeting.AudioSettingsJson);
        cmd.Parameters.AddWithValue("$retry_count", meeting.RetryCount);
        cmd.Parameters.AddWithValue("$error_message", (object?)meeting.ErrorMessage ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$is_date_verified", meeting.IsMeetingDateVerified ? 1 : 0);
        cmd.Parameters.AddWithValue("$active_run_id", (object?)meeting.ActiveTranscriptRunId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$created_at", meeting.CreatedAt.ToString("O"));
        cmd.Parameters.AddWithValue("$updated_at", meeting.UpdatedAt.ToString("O"));

        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public async Task UpdateMeetingStatusAsync(string meetingId, MeetingStatus status, string? errorMessage = null, CancellationToken ct = default)
    {
        await using var conn = await OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE meetings SET status = $status, error_message = $err, updated_at = $now WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", meetingId);
        cmd.Parameters.AddWithValue("$status", status.ToString());
        cmd.Parameters.AddWithValue("$err", (object?)errorMessage ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToString("O"));
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public async Task UpdateExternalJobsJsonAsync(string meetingId, string externalJobsJson, CancellationToken ct = default)
    {
        await using var conn = await OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE meetings SET external_jobs_json = $json, updated_at = $now WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", meetingId);
        cmd.Parameters.AddWithValue("$json", externalJobsJson);
        cmd.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToString("O"));
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public async Task<MeetingRecord?> GetMeetingAsync(string meetingId, CancellationToken ct = default)
    {
        await using var conn = await OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT * FROM meetings WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", meetingId);
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await reader.ReadAsync(ct).ConfigureAwait(false) ? ReadMeeting(reader) : null;
    }

    public async Task<IReadOnlyList<MeetingRecord>> ListMeetingsAsync(CancellationToken ct = default)
    {
        var list = new List<MeetingRecord>();
        await using var conn = await OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT * FROM meetings ORDER BY created_at DESC;";
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
            list.Add(ReadMeeting(reader));
        return list;
    }

    public async Task<IReadOnlyList<MeetingRecord>> GetRecoverableMeetingsAsync(CancellationToken ct = default)
    {
        var list = new List<MeetingRecord>();
        await using var conn = await OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT * FROM meetings
            WHERE status IN ('Live', 'Encoding', 'Transcribing', 'Summarizing')
                OR EXISTS (
                    SELECT 1 FROM stt_track_results cached
                    JOIN json_each(meetings.external_jobs_json) remote
                        ON json_extract(remote.value, '$.Channel') = cached.source_channel
                    WHERE cached.meeting_id = meetings.id AND (
                        (json_extract(remote.value, '$.ExternalFileId') IS NOT NULL
                            AND COALESCE(json_extract(remote.value, '$.RemoteFileDeleted'), 0) = 0)
                        OR (json_extract(remote.value, '$.ExternalJobId') IS NOT NULL
                            AND COALESCE(json_extract(remote.value, '$.RemoteJobDeleted'), 0) = 0)
                    )
                )
            ORDER BY created_at ASC;
            """;
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
            list.Add(ReadMeeting(reader));
        return list;
    }

    public async Task<AsyncSttTranscriptResult?> GetTrackTranscriptAsync(
        string meetingId, AudioChannelKind channel, CancellationToken ct = default)
    {
        await using var conn = await OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT result_json FROM stt_track_results WHERE meeting_id = $id AND source_channel = $channel;";
        cmd.Parameters.AddWithValue("$id", meetingId);
        cmd.Parameters.AddWithValue("$channel", channel.ToString());
        var json = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false) as string;
        return json is null ? null : JsonSerializer.Deserialize<AsyncSttTranscriptResult>(json);
    }

    public async Task SaveTrackTranscriptAsync(
        string meetingId, AudioChannelKind channel, AsyncSttTranscriptResult transcript, CancellationToken ct = default)
    {
        await using var conn = await OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO stt_track_results (meeting_id, source_channel, result_json)
            VALUES ($id, $channel, $result)
            ON CONFLICT(meeting_id, source_channel) DO UPDATE SET result_json = excluded.result_json;
            """;
        cmd.Parameters.AddWithValue("$id", meetingId);
        cmd.Parameters.AddWithValue("$channel", channel.ToString());
        cmd.Parameters.AddWithValue("$result", JsonSerializer.Serialize(transcript));
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public async Task ReplaceSpeakersAndSegmentsAsync(
        string meetingId,
        TranscriptSourceMode mode,
        IReadOnlyList<SpeakerRecord> speakers,
        IReadOnlyList<TranscriptSegment> segments,
        CancellationToken ct = default)
    {
        await using var conn = await OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync(ct).ConfigureAwait(false);

        await using (var delSeg = conn.CreateCommand())
        {
            delSeg.Transaction = tx;
            delSeg.CommandText = "DELETE FROM transcript_segments WHERE meeting_id = $mid AND source_mode = $mode;";
            delSeg.Parameters.AddWithValue("$mid", meetingId);
            delSeg.Parameters.AddWithValue("$mode", mode.ToString());
            await delSeg.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        foreach (var spk in speakers)
            await UpsertSpeakerInternalAsync(conn, tx, spk, ct).ConfigureAwait(false);

        foreach (var seg in segments)
        {
            await InsertSegmentInternalAsync(conn, tx, meetingId, mode, seg, ct).ConfigureAwait(false);
        }

        await using (var selectFinal = conn.CreateCommand())
        {
            selectFinal.Transaction = tx;
            selectFinal.CommandText = """
                UPDATE meetings
                SET transcript_source = $mode, status = $status, error_message = NULL, updated_at = $now
                WHERE id = $id;
                """;
            selectFinal.Parameters.AddWithValue("$id", meetingId);
            selectFinal.Parameters.AddWithValue("$mode", mode.ToString());
            selectFinal.Parameters.AddWithValue("$status", segments.All(s => s.IsFiller)
                ? MeetingStatus.NoSpeech.ToString() : MeetingStatus.TranscriptReady.ToString());
            selectFinal.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToString("O"));
            await selectFinal.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        await tx.CommitAsync(ct).ConfigureAwait(false);
    }

    public async Task<long> InsertRealtimeSegmentAsync(
        SpeakerRecord speaker,
        TranscriptSegment segment,
        SegmentTranslation? translation,
        CancellationToken ct = default)
    {
        await using var conn = await OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync(ct).ConfigureAwait(false);

        await UpsertSpeakerInternalAsync(conn, tx, speaker, ct).ConfigureAwait(false);

        await using var ins = conn.CreateCommand();
        ins.Transaction = tx;
        ins.CommandText = """
            INSERT INTO transcript_segments (
                meeting_id, speaker_id, source_mode, seq_no, start_ms, end_ms,
                primary_language, languages_json, is_filler, excluded_from_report, text, edited_text
            ) VALUES (
                $mid, $sid, $mode, $seq, $st, $en, $lang, $langs, $filler, $excluded, $txt, $edit
            );
            SELECT last_insert_rowid();
            """;
        ins.Parameters.AddWithValue("$mid", segment.MeetingId);
        ins.Parameters.AddWithValue("$sid", segment.SpeakerId);
        ins.Parameters.AddWithValue("$mode", segment.SourceMode.ToString());
        ins.Parameters.AddWithValue("$seq", segment.SeqNo);
        ins.Parameters.AddWithValue("$st", segment.StartMs);
        ins.Parameters.AddWithValue("$en", segment.EndMs);
        ins.Parameters.AddWithValue("$lang", segment.PrimaryLanguage);
        ins.Parameters.AddWithValue("$langs", segment.LanguagesJson);
        ins.Parameters.AddWithValue("$filler", segment.IsFiller ? 1 : 0);
        ins.Parameters.AddWithValue("$excluded", segment.IsExcludedFromReport ? 1 : 0);
        ins.Parameters.AddWithValue("$txt", segment.Text);
        ins.Parameters.AddWithValue("$edit", (object?)segment.EditedText ?? DBNull.Value);

        segment.Id = Convert.ToInt64(await ins.ExecuteScalarAsync(ct).ConfigureAwait(false));

        if (translation is not null && !string.IsNullOrWhiteSpace(translation.TranslatedText))
        {
            await using var tCmd = conn.CreateCommand();
            tCmd.Transaction = tx;
            tCmd.CommandText = """
                INSERT INTO segment_translations (segment_id, target_lang, translated_text, provider)
                VALUES ($seg_id, $lang, $txt, $prov);
                """;
            tCmd.Parameters.AddWithValue("$seg_id", segment.Id);
            tCmd.Parameters.AddWithValue("$lang", translation.TargetLang);
            tCmd.Parameters.AddWithValue("$txt", translation.TranslatedText);
            tCmd.Parameters.AddWithValue("$prov", translation.Provider);
            await tCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        await tx.CommitAsync(ct).ConfigureAwait(false);
        return segment.Id;
    }

    public async Task<IReadOnlyList<SpeakerRecord>> GetSpeakersAsync(string meetingId, CancellationToken ct = default)
    {
        await using var conn = await OpenConnectionAsync(ct).ConfigureAwait(false);
        return await ReadSpeakersAsync(conn, null, meetingId, ct).ConfigureAwait(false);
    }

    private static async Task<IReadOnlyList<SpeakerRecord>> ReadSpeakersAsync(
        SqliteConnection conn, SqliteTransaction? tx, string meetingId, CancellationToken ct)
    {
        var list = new List<SpeakerRecord>();
        await using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = $"""
            SELECT speakers.* FROM speakers JOIN meetings ON meetings.id = speakers.meeting_id
            WHERE speakers.meeting_id = $mid AND EXISTS (
                SELECT 1 FROM transcript_segments
                WHERE speaker_id = speakers.id AND source_mode = {CanonicalSource}
            )
            ORDER BY needs_review, total_duration_ms DESC, speakers.id;
            """;
        cmd.Parameters.AddWithValue("$mid", meetingId);
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false))
        {
            var rawLabel = Pipeline.SpeakerLabelNormalizer.NormalizeRawLabel(
                r.GetString(r.GetOrdinal("raw_label")),
                isSingleLocalUser: string.Equals(r.GetString(r.GetOrdinal("raw_label")), Pipeline.SpeakerLabelNormalizer.LocalUserRawLabel, StringComparison.Ordinal));
            var verifiedName = TryGetNullableString(r, "verified_display_name");
            var displayName = string.IsNullOrWhiteSpace(verifiedName)
                ? Pipeline.SpeakerLabelNormalizer.NormalizeLegacyDisplayName(
                    r.GetString(r.GetOrdinal("display_name")),
                    rawLabel,
                    Enum.Parse<AudioChannelKind>(r.GetString(r.GetOrdinal("source_channel"))),
                    list.Count + 1)
                : r.GetString(r.GetOrdinal("display_name"));
            bool needsReview = r.GetInt32(r.GetOrdinal("needs_review")) == 1
                || (Pipeline.SpeakerLabelNormalizer.IsUnknownLabel(rawLabel) && string.IsNullOrWhiteSpace(verifiedName));

            list.Add(new SpeakerRecord
            {
                Id = r.GetString(r.GetOrdinal("id")),
                MeetingId = r.GetString(r.GetOrdinal("meeting_id")),
                SourceChannel = Enum.Parse<AudioChannelKind>(r.GetString(r.GetOrdinal("source_channel"))),
                RawLabel = rawLabel,
                DisplayName = displayName,
                TotalDurationMs = r.GetInt64(r.GetOrdinal("total_duration_ms")),
                SegmentCount = r.GetInt32(r.GetOrdinal("segment_count")),
                IsFiltered = r.GetInt32(r.GetOrdinal("is_filtered")) == 1,
                NeedsReview = needsReview,
                MergedIntoSpeakerId = r.IsDBNull(r.GetOrdinal("merged_into_speaker_id")) ? null : r.GetString(r.GetOrdinal("merged_into_speaker_id")),
                VoiceProfileId = r.IsDBNull(r.GetOrdinal("voice_profile_id")) ? null : r.GetString(r.GetOrdinal("voice_profile_id")),
                SampleStartMs = r.GetInt64(r.GetOrdinal("sample_start_ms")),
                SampleEndMs = r.GetInt64(r.GetOrdinal("sample_end_ms")),
                AutomaticRawLabel = TryGetNullableString(r, "automatic_raw_label"),
                SuggestedProfileName = TryGetNullableString(r, "suggested_profile_name"),
                VerifiedDisplayName = verifiedName,
                RunId = TryGetNullableString(r, "run_id")
            });
        }
        return list;
    }

    public async Task<IReadOnlyList<TranscriptSegment>> GetSegmentsAsync(string meetingId, CancellationToken ct = default)
    {
        await using var conn = await OpenConnectionAsync(ct).ConfigureAwait(false);
        return await ReadSegmentsAsync(conn, null, meetingId, ct).ConfigureAwait(false);
    }

    private static async Task<IReadOnlyList<TranscriptSegment>> ReadSegmentsAsync(
        SqliteConnection conn, SqliteTransaction? tx, string meetingId, CancellationToken ct)
    {
        var list = new List<TranscriptSegment>();
        await using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = $"""
            SELECT transcript_segments.* FROM transcript_segments JOIN meetings ON meetings.id = transcript_segments.meeting_id
            WHERE meeting_id = $mid AND source_mode = {CanonicalSource}
            ORDER BY start_ms, seq_no, transcript_segments.id;
            """;
        cmd.Parameters.AddWithValue("$mid", meetingId);
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false))
        {
            list.Add(new TranscriptSegment
            {
                Id = r.GetInt64(r.GetOrdinal("id")),
                MeetingId = r.GetString(r.GetOrdinal("meeting_id")),
                SpeakerId = r.GetString(r.GetOrdinal("speaker_id")),
                SourceMode = Enum.Parse<TranscriptSourceMode>(r.GetString(r.GetOrdinal("source_mode"))),
                SeqNo = r.GetInt32(r.GetOrdinal("seq_no")),
                StartMs = r.GetInt64(r.GetOrdinal("start_ms")),
                EndMs = r.GetInt64(r.GetOrdinal("end_ms")),
                PrimaryLanguage = r.GetString(r.GetOrdinal("primary_language")),
                LanguagesJson = r.GetString(r.GetOrdinal("languages_json")),
                IsFiller = r.GetInt32(r.GetOrdinal("is_filler")) == 1,
                IsExcludedFromReport = r.GetInt32(r.GetOrdinal("excluded_from_report")) == 1,
                Text = r.GetString(r.GetOrdinal("text")),
                EditedText = r.IsDBNull(r.GetOrdinal("edited_text")) ? null : r.GetString(r.GetOrdinal("edited_text")),
                RunId = TryGetNullableString(r, "run_id"),
                StableSegmentKey = TryGetNullableString(r, "stable_segment_key"),
                SourceTokensJson = TryGetNullableString(r, "source_tokens_json") ?? "[]",
                ReviewReasonsJson = TryGetNullableString(r, "review_reasons_json") ?? "[]",
                IsRedacted = TryGetInt32(r, "is_redacted") == 1
            });
        }
        return list;
    }

    public async Task<MeetingTranscript> GetTranscriptAsync(string meetingId, CancellationToken ct = default)
    {
        await using var conn = await OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var tx = conn.BeginTransaction(deferred: true);
        var speakers = await ReadSpeakersAsync(conn, tx, meetingId, ct).ConfigureAwait(false);
        var segments = await ReadSegmentsAsync(conn, tx, meetingId, ct).ConfigureAwait(false);
        await tx.CommitAsync(ct).ConfigureAwait(false);
        return new MeetingTranscript(speakers, segments);
    }

    public async Task<Dictionary<long, string>> GetTranslationsBySegmentAsync(string meetingId, CancellationToken ct = default)
    {
        var map = new Dictionary<long, string>();
        await using var conn = await OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT st.segment_id, st.translated_text
            FROM segment_translations st
            INNER JOIN transcript_segments ts ON ts.id = st.segment_id
            WHERE ts.meeting_id = $mid;
            """;
        cmd.Parameters.AddWithValue("$mid", meetingId);
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false))
            map[r.GetInt64(0)] = r.GetString(1);
        return map;
    }

    public async Task RenameSpeakerAsync(string speakerId, string newDisplayName, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(newDisplayName) || newDisplayName.Trim().Length > 120)
            throw new ArgumentException(AppText.Get("Local.SpeakerName"), nameof(newDisplayName));
        await using var conn = await OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync(ct).ConfigureAwait(false);
        string? meetingId = null;
        await using (var find = conn.CreateCommand())
        {
            find.Transaction = tx;
            find.CommandText = "SELECT meeting_id FROM speakers WHERE id = $id;";
            find.Parameters.AddWithValue("$id", speakerId);
            meetingId = await find.ExecuteScalarAsync(ct).ConfigureAwait(false) as string;
        }
        if (meetingId is not null)
            await RecordUndoSnapshotInternalAsync(conn, tx, meetingId, "RenameSpeaker", ct).ConfigureAwait(false);

        await using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "UPDATE speakers SET display_name = $name, verified_display_name = $name, needs_review = 0 WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", speakerId);
        cmd.Parameters.AddWithValue("$name", newDisplayName.Trim());
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        await tx.CommitAsync(ct).ConfigureAwait(false);
    }

    public async Task MergeSpeakerAsync(string sourceSpeakerId, string targetSpeakerId, CancellationToken ct = default)
    {
        if (sourceSpeakerId == targetSpeakerId)
            throw new InvalidOperationException(AppText.Get("Message030"));

        await using var conn = await OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync(ct).ConfigureAwait(false);

        await using (var check = conn.CreateCommand())
        {
            check.Transaction = tx;
            check.CommandText = """
                SELECT EXISTS (
                    SELECT 1 FROM speakers source JOIN speakers target ON target.meeting_id = source.meeting_id
                    WHERE source.id = $source AND target.id = $target AND target.is_filtered = 0
                        AND source.merged_into_speaker_id IS NULL AND target.merged_into_speaker_id IS NULL
                );
                """;
            check.Parameters.AddWithValue("$source", sourceSpeakerId);
            check.Parameters.AddWithValue("$target", targetSpeakerId);
            if (Convert.ToInt32(await check.ExecuteScalarAsync(ct).ConfigureAwait(false)) == 0)
                throw new InvalidOperationException(AppText.Get("Message030"));
        }

        await using (var moveCmd = conn.CreateCommand())
        {
            moveCmd.Transaction = tx;
            moveCmd.CommandText = "UPDATE transcript_segments SET speaker_id = $target WHERE speaker_id = $source;";
            moveCmd.Parameters.AddWithValue("$source", sourceSpeakerId);
            moveCmd.Parameters.AddWithValue("$target", targetSpeakerId);
            await moveCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        await using (var markCmd = conn.CreateCommand())
        {
            markCmd.Transaction = tx;
            markCmd.CommandText = "UPDATE speakers SET merged_into_speaker_id = $target, is_filtered = 1 WHERE id = $source;";
            markCmd.Parameters.AddWithValue("$source", sourceSpeakerId);
            markCmd.Parameters.AddWithValue("$target", targetSpeakerId);
            await markCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        await using (var recalcCmd = conn.CreateCommand())
        {
            recalcCmd.Transaction = tx;
            recalcCmd.CommandText = """
                UPDATE speakers
                SET total_duration_ms = COALESCE((SELECT SUM(end_ms - start_ms) FROM transcript_segments WHERE speaker_id = $target AND is_filler = 0), 0),
                    segment_count = (SELECT COUNT(*) FROM transcript_segments WHERE speaker_id = $target AND is_filler = 0),
                    is_filtered = 0
                WHERE id = $target;
                """;
            recalcCmd.Parameters.AddWithValue("$target", targetSpeakerId);
            await recalcCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        await tx.CommitAsync(ct).ConfigureAwait(false);
    }

    public async Task SetSpeakerFilteredAsync(string speakerId, bool isFiltered, CancellationToken ct = default)
    {
        await using var conn = await OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE speakers SET is_filtered = $flt, needs_review = 0 WHERE id = $id AND merged_into_speaker_id IS NULL;";
        cmd.Parameters.AddWithValue("$id", speakerId);
        cmd.Parameters.AddWithValue("$flt", isFiltered ? 1 : 0);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public async Task SetSegmentExcludedAsync(string meetingId, long segmentId, bool excluded, CancellationToken ct = default)
    {
        await using var conn = await OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync(ct).ConfigureAwait(false);
        await RecordUndoSnapshotInternalAsync(conn, tx, meetingId, excluded ? "ExcludeSegment" : "IncludeSegment", ct).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "UPDATE transcript_segments SET excluded_from_report = $excluded WHERE id = $id AND meeting_id = $mid;";
        cmd.Parameters.AddWithValue("$excluded", excluded ? 1 : 0);
        cmd.Parameters.AddWithValue("$id", segmentId);
        cmd.Parameters.AddWithValue("$mid", meetingId);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        await tx.CommitAsync(ct).ConfigureAwait(false);
    }

    public async Task SaveReportAsync(MeetingReportRecord report, CancellationToken ct = default)
    {
        await using var conn = await OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO meeting_reports (
                meeting_id, version, input_fingerprint, meeting_type,
                report_json, unverified_count, model_name, created_at,
                analysis_identity, input_tokens, output_tokens, total_tokens,
                cached_input_tokens, estimated_cost_amount, estimated_cost_currency, estimated_cost_basis
            ) VALUES (
                $mid, $ver, $fp, $type, $json, $unv, $model, $at,
                $aid, $inTok, $outTok, $totTok,
                $cachedTok, $costAmt, $costCur, $costBasis
            );
            SELECT last_insert_rowid();
            """;
        cmd.Parameters.AddWithValue("$mid", report.MeetingId);
        cmd.Parameters.AddWithValue("$ver", report.Version);
        cmd.Parameters.AddWithValue("$fp", report.InputFingerprint);
        cmd.Parameters.AddWithValue("$type", report.MeetingType.ToString());
        cmd.Parameters.AddWithValue("$json", report.ReportJson);
        cmd.Parameters.AddWithValue("$unv", report.UnverifiedCount);
        cmd.Parameters.AddWithValue("$model", report.ModelName);
        cmd.Parameters.AddWithValue("$at", report.CreatedAt.ToString("O"));
        cmd.Parameters.AddWithValue("$aid", (object?)report.AnalysisIdentity ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$inTok", (object?)report.InputTokens ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$outTok", (object?)report.OutputTokens ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$totTok", (object?)report.TotalTokens ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$cachedTok", (object?)report.CachedInputTokens ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$costAmt", report.EstimatedCostAmount.HasValue
            ? report.EstimatedCostAmount.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)
            : DBNull.Value);
        cmd.Parameters.AddWithValue("$costCur", (object?)report.EstimatedCostCurrency ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$costBasis", (object?)report.EstimatedCostBasis ?? DBNull.Value);
        report.Id = Convert.ToInt64(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false));
    }

    public async Task<MeetingReportRecord?> GetLatestReportAsync(string meetingId, CancellationToken ct = default)
    {
        await using var conn = await OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT * FROM meeting_reports WHERE meeting_id = $mid ORDER BY version DESC, id DESC LIMIT 1;";
        cmd.Parameters.AddWithValue("$mid", meetingId);
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await r.ReadAsync(ct).ConfigureAwait(false) ? ReadReportRecord(r) : null;
    }

    public async Task<MeetingReportRecord?> GetReportByAnalysisIdentityAsync(string meetingId, string analysisIdentity, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(analysisIdentity))
            return null;
        await using var conn = await OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT * FROM meeting_reports WHERE meeting_id = $mid AND analysis_identity = $aid ORDER BY version DESC, id DESC LIMIT 1;";
        cmd.Parameters.AddWithValue("$mid", meetingId);
        cmd.Parameters.AddWithValue("$aid", analysisIdentity);
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await r.ReadAsync(ct).ConfigureAwait(false) ? ReadReportRecord(r) : null;
    }

    private static MeetingReportRecord ReadReportRecord(SqliteDataReader r)
    {
        static string? GetNullableString(SqliteDataReader reader, string col)
        {
            int ord = reader.GetOrdinal(col);
            return reader.IsDBNull(ord) ? null : reader.GetString(ord);
        }
        static long? GetNullableInt64(SqliteDataReader reader, string col)
        {
            int ord = reader.GetOrdinal(col);
            return reader.IsDBNull(ord) ? null : reader.GetInt64(ord);
        }
        var costText = GetNullableString(r, "estimated_cost_amount");
        decimal? costAmount = decimal.TryParse(costText, System.Globalization.NumberStyles.Number,
            System.Globalization.CultureInfo.InvariantCulture, out var parsed) ? parsed : null;

        return new MeetingReportRecord
        {
            Id = r.GetInt64(r.GetOrdinal("id")),
            MeetingId = r.GetString(r.GetOrdinal("meeting_id")),
            Version = r.GetInt32(r.GetOrdinal("version")),
            InputFingerprint = r.GetString(r.GetOrdinal("input_fingerprint")),
            MeetingType = Enum.Parse<MeetingTypeKind>(r.GetString(r.GetOrdinal("meeting_type"))),
            ReportJson = r.GetString(r.GetOrdinal("report_json")),
            UnverifiedCount = r.GetInt32(r.GetOrdinal("unverified_count")),
            ModelName = r.GetString(r.GetOrdinal("model_name")),
            AnalysisIdentity = GetNullableString(r, "analysis_identity"),
            InputTokens = GetNullableInt64(r, "input_tokens"),
            OutputTokens = GetNullableInt64(r, "output_tokens"),
            TotalTokens = GetNullableInt64(r, "total_tokens"),
            CachedInputTokens = GetNullableInt64(r, "cached_input_tokens"),
            EstimatedCostAmount = costAmount,
            EstimatedCostCurrency = GetNullableString(r, "estimated_cost_currency"),
            EstimatedCostBasis = GetNullableString(r, "estimated_cost_basis"),
            CreatedAt = DateTimeOffset.Parse(r.GetString(r.GetOrdinal("created_at")))
        };
    }

    public async Task RecordAnalysisAttemptAsync(AnalysisAttemptRecord attempt, CancellationToken ct = default)
    {
        await using var conn = await OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO analysis_attempts (
                meeting_id, analysis_identity, configured_model, provider_model, outcome,
                input_tokens, output_tokens, reasoning_tokens, cached_input_tokens, total_tokens,
                estimated_cost_amount, estimated_cost_currency, pricing_snapshot_json, failure_codes_json, created_at
            ) VALUES (
                $mid, $aid, $cmodel, $pmodel, $outcome,
                $inTok, $outTok, $reasTok, $cachedTok, $totTok,
                $costAmt, $costCur, $pricing, $failureCodes, $at
            );
            SELECT last_insert_rowid();
            """;
        cmd.Parameters.AddWithValue("$mid", attempt.MeetingId);
        cmd.Parameters.AddWithValue("$aid", attempt.AnalysisIdentity);
        cmd.Parameters.AddWithValue("$cmodel", attempt.ConfiguredModel);
        cmd.Parameters.AddWithValue("$pmodel", (object?)attempt.ProviderModel ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$outcome", attempt.Outcome);
        cmd.Parameters.AddWithValue("$inTok", (object?)attempt.InputTokens ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$outTok", (object?)attempt.OutputTokens ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$reasTok", (object?)attempt.ReasoningTokens ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$cachedTok", (object?)attempt.CachedInputTokens ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$totTok", (object?)attempt.TotalTokens ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$costAmt", attempt.EstimatedCostAmount.HasValue
            ? attempt.EstimatedCostAmount.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)
            : DBNull.Value);
        cmd.Parameters.AddWithValue("$costCur", (object?)attempt.EstimatedCostCurrency ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$pricing", (object?)attempt.PricingSnapshotJson ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$failureCodes", (object?)attempt.FailureCodesJson ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$at", attempt.CreatedAt.ToString("O"));
        attempt.Id = Convert.ToInt64(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false));
    }

    public async Task<IReadOnlyList<AnalysisAttemptRecord>> GetAnalysisAttemptsAsync(string meetingId, CancellationToken ct = default)
    {
        await using var conn = await OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT * FROM analysis_attempts WHERE meeting_id = $mid ORDER BY id ASC;";
        cmd.Parameters.AddWithValue("$mid", meetingId);
        var list = new List<AnalysisAttemptRecord>();
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false))
        {
            static string? GetStr(SqliteDataReader rd, string c) { int o = rd.GetOrdinal(c); return rd.IsDBNull(o) ? null : rd.GetString(o); }
            static long? GetI64(SqliteDataReader rd, string c) { int o = rd.GetOrdinal(c); return rd.IsDBNull(o) ? null : rd.GetInt64(o); }
            var costStr = GetStr(r, "estimated_cost_amount");
            decimal? costVal = decimal.TryParse(costStr, System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out var d) ? d : null;
            list.Add(new AnalysisAttemptRecord
            {
                Id = r.GetInt64(r.GetOrdinal("id")),
                MeetingId = r.GetString(r.GetOrdinal("meeting_id")),
                AnalysisIdentity = r.GetString(r.GetOrdinal("analysis_identity")),
                ConfiguredModel = r.GetString(r.GetOrdinal("configured_model")),
                ProviderModel = GetStr(r, "provider_model"),
                Outcome = r.GetString(r.GetOrdinal("outcome")),
                InputTokens = GetI64(r, "input_tokens"),
                OutputTokens = GetI64(r, "output_tokens"),
                ReasoningTokens = GetI64(r, "reasoning_tokens"),
                CachedInputTokens = GetI64(r, "cached_input_tokens"),
                TotalTokens = GetI64(r, "total_tokens"),
                EstimatedCostAmount = costVal,
                EstimatedCostCurrency = GetStr(r, "estimated_cost_currency"),
                PricingSnapshotJson = GetStr(r, "pricing_snapshot_json"),
                FailureCodesJson = GetStr(r, "failure_codes_json"),
                CreatedAt = DateTimeOffset.Parse(r.GetString(r.GetOrdinal("created_at")))
            });
        }
        return list;
    }

    public async Task<AggregateUsageSummary> GetAggregateUsageSummaryAsync(CancellationToken ct = default)
    {
        await using var conn = await OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT outcome, input_tokens, output_tokens, reasoning_tokens, cached_input_tokens, total_tokens, estimated_cost_amount, estimated_cost_currency FROM analysis_attempts;";
        int total = 0, succeeded = 0, failed = 0, unknownUsage = 0;
        long inTok = 0, outTok = 0, reasTok = 0, cachedTok = 0, totTok = 0;
        decimal costSum = 0m;
        bool hasCost = false;
        string? currency = null;
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false))
        {
            total++;
            var outcome = r.GetString(0);
            if (outcome == "Succeeded") succeeded++; else failed++;
            bool hasIn = !r.IsDBNull(1), hasOut = !r.IsDBNull(2);
            if (!hasIn && !hasOut) unknownUsage++;
            if (hasIn) inTok += r.GetInt64(1);
            if (hasOut) outTok += r.GetInt64(2);
            if (!r.IsDBNull(3)) reasTok += r.GetInt64(3);
            if (!r.IsDBNull(4)) cachedTok += r.GetInt64(4);
            if (!r.IsDBNull(5)) totTok += r.GetInt64(5);
            if (!r.IsDBNull(6) && decimal.TryParse(r.GetString(6), System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out var c))
            {
                costSum += c;
                hasCost = true;
                if (!r.IsDBNull(7)) currency ??= r.GetString(7);
            }
        }
        return new AggregateUsageSummary(total, succeeded, failed, inTok, outTok, reasTok, cachedTok, totTok, unknownUsage, hasCost ? costSum : null, currency);
    }

    public async Task<IReadOnlyList<MeetingRecord>> SearchMeetingsAsync(
        string? query = null,
        MeetingStatus? statusFilter = null,
        MeetingTypeKind? meetingTypeFilter = null,
        bool sortAscending = false,
        CancellationToken ct = default)
    {
        await using var conn = await OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        var conditions = new List<string>();
        if (!string.IsNullOrWhiteSpace(query))
        {
            conditions.Add("""
                (
                    m.title LIKE $q ESCAPE '\'
                    OR EXISTS (
                        SELECT 1 FROM transcript_segments ts
                        WHERE ts.meeting_id = m.id
                          AND (
                              (COALESCE(ts.is_redacted, 0) = 0 AND (ts.text LIKE $q ESCAPE '\' OR COALESCE(ts.edited_text, '') LIKE $q ESCAPE '\'))
                              OR (COALESCE(ts.is_redacted, 0) = 1 AND COALESCE(ts.edited_text, '') LIKE $q ESCAPE '\')
                          )
                    )
                    OR EXISTS (
                        SELECT 1 FROM speakers sp
                        WHERE sp.meeting_id = m.id AND sp.display_name LIKE $q ESCAPE '\'
                    )
                )
                """);
            var escaped = query.Trim().Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");
            cmd.Parameters.AddWithValue("$q", $"%{escaped}%");
        }
        if (statusFilter.HasValue)
        {
            conditions.Add("m.status = $status");
            cmd.Parameters.AddWithValue("$status", statusFilter.Value.ToString());
        }
        if (meetingTypeFilter.HasValue)
        {
            conditions.Add("""
                EXISTS (
                    SELECT 1 FROM meeting_reports mr
                    WHERE mr.meeting_id = m.id
                      AND mr.id = (SELECT mr2.id FROM meeting_reports mr2 WHERE mr2.meeting_id = m.id ORDER BY mr2.version DESC, mr2.id DESC LIMIT 1)
                      AND mr.meeting_type = $mtype
                )
                """);
            cmd.Parameters.AddWithValue("$mtype", meetingTypeFilter.Value.ToString());
        }
        var whereClause = conditions.Count > 0 ? "WHERE " + string.Join(" AND ", conditions) : string.Empty;
        var orderDir = sortAscending ? "ASC" : "DESC";
        cmd.CommandText = $"SELECT m.* FROM meetings m {whereClause} ORDER BY m.meeting_date {orderDir}, m.created_at {orderDir};";

        var list = new List<MeetingRecord>();
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false))
            list.Add(ReadMeeting(r));
        return list;
    }

    public async Task RenameMeetingAsync(string meetingId, string newTitle, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(meetingId)) throw new ArgumentException("Meeting ID is required.", nameof(meetingId));
        if (string.IsNullOrWhiteSpace(newTitle)) throw new ArgumentException("Meeting title is required.", nameof(newTitle));
        var trimmed = newTitle.Trim();
        if (trimmed.Length > 200) trimmed = trimmed[..200];

        await using var conn = await OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE meetings SET title = $title, updated_at = $at WHERE id = $id;";
        cmd.Parameters.AddWithValue("$title", trimmed);
        cmd.Parameters.AddWithValue("$at", DateTimeOffset.UtcNow.ToString("O"));
        cmd.Parameters.AddWithValue("$id", meetingId);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public async Task<bool> DeleteMeetingAsync(string meetingId, bool deleteRecordingDirectory = false, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(meetingId) || Path.GetFileName(meetingId) != meetingId || meetingId is "." or "..")
            throw new ArgumentException("Invalid meeting ID.", nameof(meetingId));

        await using var conn = await OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync(ct).ConfigureAwait(false);

        // Preserve shared content-addressed raw_stt_cache entries referenced by other meetings before ON DELETE CASCADE runs.
        await using (var reassign = conn.CreateCommand())
        {
            reassign.Transaction = tx;
            reassign.CommandText = """
                UPDATE raw_stt_cache
                SET meeting_id = (
                    SELECT l.meeting_id
                    FROM meeting_raw_stt_links l
                    WHERE l.cache_key = raw_stt_cache.cache_key AND l.meeting_id <> $id
                    LIMIT 1
                )
                WHERE meeting_id = $id
                  AND EXISTS (
                      SELECT 1 FROM meeting_raw_stt_links l
                      WHERE l.cache_key = raw_stt_cache.cache_key AND l.meeting_id <> $id
                  );
                """;
            reassign.Parameters.AddWithValue("$id", meetingId);
            await reassign.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        await using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "DELETE FROM meetings WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", meetingId);
        int affected = await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        await tx.CommitAsync(ct).ConfigureAwait(false);

        if (affected > 0 && deleteRecordingDirectory)
        {
            var recordingsRoot = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(_dbPath))!, "recordings"));
            var targetDir = Path.GetFullPath(Path.Combine(recordingsRoot, meetingId));
            if (Directory.Exists(recordingsRoot) &&
                (File.GetAttributes(recordingsRoot) & FileAttributes.ReparsePoint) == 0 &&
                targetDir.StartsWith(recordingsRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) &&
                Directory.Exists(targetDir) &&
                (File.GetAttributes(targetDir) & FileAttributes.ReparsePoint) == 0)
            {
                Directory.Delete(targetDir, recursive: true);
            }
        }
        return affected > 0;
    }

    private static async Task UpsertSpeakerInternalAsync(SqliteConnection conn, SqliteTransaction tx, SpeakerRecord spk, CancellationToken ct)
    {
        await using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO speakers (
                id, meeting_id, source_channel, raw_label, display_name,
                total_duration_ms, segment_count, is_filtered, needs_review, merged_into_speaker_id,
                voice_profile_id, sample_start_ms, sample_end_ms,
                automatic_raw_label, suggested_profile_name, verified_display_name, run_id
            ) VALUES (
                $id, $mid, $ch, $raw, $name, $dur, $cnt, $flt, $review, $mrg, $vp, $ss, $se,
                $autoRaw, $suggested, $verified, $runId
            )
            ON CONFLICT(id) DO UPDATE SET
                raw_label = excluded.raw_label,
                display_name = excluded.display_name,
                total_duration_ms = excluded.total_duration_ms,
                segment_count = excluded.segment_count,
                is_filtered = excluded.is_filtered,
                needs_review = excluded.needs_review,
                merged_into_speaker_id = excluded.merged_into_speaker_id,
                sample_start_ms = excluded.sample_start_ms,
                sample_end_ms = excluded.sample_end_ms,
                automatic_raw_label = COALESCE(excluded.automatic_raw_label, speakers.automatic_raw_label),
                suggested_profile_name = excluded.suggested_profile_name,
                verified_display_name = excluded.verified_display_name,
                run_id = COALESCE(excluded.run_id, speakers.run_id);
            """;
        cmd.Parameters.AddWithValue("$id", spk.Id);
        cmd.Parameters.AddWithValue("$mid", spk.MeetingId);
        cmd.Parameters.AddWithValue("$ch", spk.SourceChannel.ToString());
        cmd.Parameters.AddWithValue("$raw", spk.RawLabel);
        cmd.Parameters.AddWithValue("$name", spk.DisplayName);
        cmd.Parameters.AddWithValue("$dur", spk.TotalDurationMs);
        cmd.Parameters.AddWithValue("$cnt", spk.SegmentCount);
        cmd.Parameters.AddWithValue("$flt", spk.IsFiltered ? 1 : 0);
        cmd.Parameters.AddWithValue("$review", spk.NeedsReview ? 1 : 0);
        cmd.Parameters.AddWithValue("$mrg", (object?)spk.MergedIntoSpeakerId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$vp", (object?)spk.VoiceProfileId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$ss", spk.SampleStartMs);
        cmd.Parameters.AddWithValue("$se", spk.SampleEndMs);
        cmd.Parameters.AddWithValue("$autoRaw", (object?)spk.AutomaticRawLabel ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$suggested", (object?)spk.SuggestedProfileName ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$verified", (object?)spk.VerifiedDisplayName ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$runId", (object?)spk.RunId ?? DBNull.Value);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static async Task InsertSegmentInternalAsync(
        SqliteConnection conn, SqliteTransaction tx, string meetingId, TranscriptSourceMode mode, TranscriptSegment seg, CancellationToken ct)
    {
        await using var ins = conn.CreateCommand();
        ins.Transaction = tx;
        ins.CommandText = """
            INSERT INTO transcript_segments (
                meeting_id, speaker_id, source_mode, seq_no, start_ms, end_ms,
                primary_language, languages_json, is_filler, excluded_from_report, text, edited_text,
                run_id, stable_segment_key, source_tokens_json, review_reasons_json, is_redacted
            ) VALUES (
                $mid, $sid, $mode, $seq, $st, $en, $lang, $langs, $filler, $excluded, $txt, $edit,
                $runId, $stableKey, $srcTok, $reasons, $redacted
            );
            SELECT last_insert_rowid();
            """;
        ins.Parameters.AddWithValue("$mid", meetingId);
        ins.Parameters.AddWithValue("$sid", seg.SpeakerId);
        ins.Parameters.AddWithValue("$mode", mode.ToString());
        ins.Parameters.AddWithValue("$seq", seg.SeqNo);
        ins.Parameters.AddWithValue("$st", seg.StartMs);
        ins.Parameters.AddWithValue("$en", seg.EndMs);
        ins.Parameters.AddWithValue("$lang", seg.PrimaryLanguage);
        ins.Parameters.AddWithValue("$langs", seg.LanguagesJson);
        ins.Parameters.AddWithValue("$filler", seg.IsFiller ? 1 : 0);
        ins.Parameters.AddWithValue("$excluded", seg.IsExcludedFromReport ? 1 : 0);
        ins.Parameters.AddWithValue("$txt", seg.Text);
        ins.Parameters.AddWithValue("$edit", (object?)seg.EditedText ?? DBNull.Value);
        ins.Parameters.AddWithValue("$runId", (object?)seg.RunId ?? DBNull.Value);
        ins.Parameters.AddWithValue("$stableKey", (object?)seg.StableSegmentKey ?? DBNull.Value);
        ins.Parameters.AddWithValue("$srcTok", seg.SourceTokensJson ?? "[]");
        ins.Parameters.AddWithValue("$reasons", seg.ReviewReasonsJson ?? "[]");
        ins.Parameters.AddWithValue("$redacted", seg.IsRedacted ? 1 : 0);

        var idObj = await ins.ExecuteScalarAsync(ct).ConfigureAwait(false);
        seg.Id = Convert.ToInt64(idObj);
    }

    private static async Task RecalculateSpeakerStatsInternalAsync(SqliteConnection conn, SqliteTransaction tx, string meetingId, CancellationToken ct)
    {
        await using var stats = conn.CreateCommand();
        stats.Transaction = tx;
        stats.CommandText = """
            UPDATE speakers SET
              total_duration_ms = COALESCE((SELECT SUM(MAX(0, end_ms-start_ms)) FROM transcript_segments WHERE speaker_id = speakers.id AND is_filler = 0 AND source_mode = (SELECT COALESCE(transcript_source, 'Realtime') FROM meetings WHERE id = $mid)),0),
              segment_count = (SELECT COUNT(*) FROM transcript_segments WHERE speaker_id = speakers.id AND is_filler = 0 AND source_mode = (SELECT COALESCE(transcript_source, 'Realtime') FROM meetings WHERE id = $mid)),
              sample_start_ms = COALESCE((SELECT start_ms FROM transcript_segments WHERE speaker_id = speakers.id AND is_filler = 0 AND source_mode = (SELECT COALESCE(transcript_source, 'Realtime') FROM meetings WHERE id = $mid) ORDER BY start_ms, seq_no LIMIT 1),0),
              sample_end_ms = COALESCE((SELECT MIN(end_ms, start_ms + 5000) FROM transcript_segments WHERE speaker_id = speakers.id AND is_filler = 0 AND source_mode = (SELECT COALESCE(transcript_source, 'Realtime') FROM meetings WHERE id = $mid) ORDER BY start_ms, seq_no LIMIT 1),0)
            WHERE meeting_id = $mid;
            """;
        stats.Parameters.AddWithValue("$mid", meetingId);
        await stats.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static async Task RecordUndoSnapshotInternalAsync(SqliteConnection conn, SqliteTransaction tx, string meetingId, string actionKind, CancellationToken ct)
    {
        var speakers = await ReadAllSpeakersInternalAsync(conn, tx, meetingId, ct).ConfigureAwait(false);
        var segments = await ReadSegmentsAsync(conn, tx, meetingId, ct).ConfigureAwait(false);
        if (segments.Count == 0 && speakers.Count == 0)
            return;

        await using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO transcript_edit_history (meeting_id, action_kind, before_speakers_json, before_segments_json, created_at)
            VALUES ($mid, $kind, $spk, $seg, $at);
            """;
        cmd.Parameters.AddWithValue("$mid", meetingId);
        cmd.Parameters.AddWithValue("$kind", actionKind);
        cmd.Parameters.AddWithValue("$spk", JsonSerializer.Serialize(speakers));
        cmd.Parameters.AddWithValue("$seg", JsonSerializer.Serialize(segments));
        cmd.Parameters.AddWithValue("$at", DateTimeOffset.UtcNow.ToString("O"));
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static async Task<List<SpeakerRecord>> ReadAllSpeakersInternalAsync(
        SqliteConnection conn, SqliteTransaction? tx, string meetingId, CancellationToken ct)
    {
        var list = new List<SpeakerRecord>();
        await using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT * FROM speakers WHERE meeting_id = $mid ORDER BY id;";
        cmd.Parameters.AddWithValue("$mid", meetingId);
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false))
        {
            list.Add(new SpeakerRecord
            {
                Id = r.GetString(r.GetOrdinal("id")),
                MeetingId = r.GetString(r.GetOrdinal("meeting_id")),
                SourceChannel = Enum.Parse<AudioChannelKind>(r.GetString(r.GetOrdinal("source_channel"))),
                RawLabel = r.GetString(r.GetOrdinal("raw_label")),
                DisplayName = r.GetString(r.GetOrdinal("display_name")),
                TotalDurationMs = r.GetInt64(r.GetOrdinal("total_duration_ms")),
                SegmentCount = r.GetInt32(r.GetOrdinal("segment_count")),
                IsFiltered = r.GetInt32(r.GetOrdinal("is_filtered")) == 1,
                NeedsReview = r.GetInt32(r.GetOrdinal("needs_review")) == 1,
                MergedIntoSpeakerId = r.IsDBNull(r.GetOrdinal("merged_into_speaker_id")) ? null : r.GetString(r.GetOrdinal("merged_into_speaker_id")),
                VoiceProfileId = r.IsDBNull(r.GetOrdinal("voice_profile_id")) ? null : r.GetString(r.GetOrdinal("voice_profile_id")),
                SampleStartMs = r.GetInt64(r.GetOrdinal("sample_start_ms")),
                SampleEndMs = r.GetInt64(r.GetOrdinal("sample_end_ms")),
                AutomaticRawLabel = TryGetNullableString(r, "automatic_raw_label"),
                SuggestedProfileName = TryGetNullableString(r, "suggested_profile_name"),
                VerifiedDisplayName = TryGetNullableString(r, "verified_display_name"),
                RunId = TryGetNullableString(r, "run_id")
            });
        }
        return list;
    }

    public async Task<(long FirstId, long SecondId)> SplitSegmentAsync(
        string meetingId, long segmentId, int splitTextIndex, long? splitTimeMs = null, CancellationToken ct = default)
    {
        await using var conn = await OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync(ct).ConfigureAwait(false);

        var segments = await ReadSegmentsAsync(conn, tx, meetingId, ct).ConfigureAwait(false);
        var idx = segments.ToList().FindIndex(s => s.Id == segmentId);
        if (idx < 0)
            throw new InvalidOperationException("Segment not found.");

        var seg = segments[idx];
        var effective = seg.EffectiveText;
        if (splitTextIndex <= 0 || splitTextIndex >= effective.Length)
            throw new ArgumentOutOfRangeException(nameof(splitTextIndex));

        var leftText = effective[..splitTextIndex].Trim();
        var rightText = effective[splitTextIndex..].Trim();
        if (string.IsNullOrEmpty(leftText) || string.IsNullOrEmpty(rightText))
            throw new ArgumentException("Split must produce two non-empty segments.", nameof(splitTextIndex));

        await RecordUndoSnapshotInternalAsync(conn, tx, meetingId, "SplitSegment", ct).ConfigureAwait(false);

        long duration = Math.Max(0, seg.EndMs - seg.StartMs);
        long computedMid = splitTimeMs.HasValue
            ? Math.Clamp(splitTimeMs.Value, seg.StartMs, seg.EndMs)
            : seg.StartMs + (long)Math.Round(duration * ((double)splitTextIndex / effective.Length));

        // Update original segment as left half
        await using (var upd = conn.CreateCommand())
        {
            upd.Transaction = tx;
            upd.CommandText = """
                UPDATE transcript_segments
                SET end_ms = $endMs,
                    text = CASE WHEN edited_text IS NULL THEN $left ELSE text END,
                    edited_text = CASE WHEN edited_text IS NOT NULL THEN $left ELSE NULL END
                WHERE id = $id AND meeting_id = $mid;
                """;
            upd.Parameters.AddWithValue("$endMs", computedMid);
            upd.Parameters.AddWithValue("$left", leftText);
            upd.Parameters.AddWithValue("$id", seg.Id);
            upd.Parameters.AddWithValue("$mid", meetingId);
            await upd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        // Shift subsequent sequence numbers
        await using (var shift = conn.CreateCommand())
        {
            shift.Transaction = tx;
            shift.CommandText = """
                UPDATE transcript_segments
                SET seq_no = seq_no + 1
                WHERE meeting_id = $mid AND source_mode = $mode AND seq_no > $seq;
                """;
            shift.Parameters.AddWithValue("$mid", meetingId);
            shift.Parameters.AddWithValue("$mode", seg.SourceMode.ToString());
            shift.Parameters.AddWithValue("$seq", seg.SeqNo);
            await shift.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        var rightSeg = new TranscriptSegment
        {
            MeetingId = meetingId,
            SpeakerId = seg.SpeakerId,
            SourceMode = seg.SourceMode,
            SeqNo = seg.SeqNo + 1,
            StartMs = computedMid,
            EndMs = seg.EndMs,
            PrimaryLanguage = seg.PrimaryLanguage,
            LanguagesJson = seg.LanguagesJson,
            IsFiller = false,
            IsExcludedFromReport = seg.IsExcludedFromReport,
            Text = rightText,
            EditedText = seg.EditedText is not null ? rightText : null,
            RunId = seg.RunId,
            StableSegmentKey = Guid.NewGuid().ToString("N")[..16],
            SourceTokensJson = seg.SourceTokensJson,
            ReviewReasonsJson = seg.ReviewReasonsJson,
            IsRedacted = seg.IsRedacted
        };
        await InsertSegmentInternalAsync(conn, tx, meetingId, seg.SourceMode, rightSeg, ct).ConfigureAwait(false);
        await RecalculateSpeakerStatsInternalAsync(conn, tx, meetingId, ct).ConfigureAwait(false);
        await tx.CommitAsync(ct).ConfigureAwait(false);
        return (seg.Id, rightSeg.Id);
    }

    public async Task<long> MergeSegmentsAsync(
        string meetingId, long firstSegmentId, long secondSegmentId, CancellationToken ct = default)
    {
        if (firstSegmentId == secondSegmentId)
            throw new InvalidOperationException("Cannot merge a segment with itself.");

        await using var conn = await OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync(ct).ConfigureAwait(false);

        var ordered = (await ReadSegmentsAsync(conn, tx, meetingId, ct).ConfigureAwait(false)).ToList();
        int i1 = ordered.FindIndex(s => s.Id == firstSegmentId);
        int i2 = ordered.FindIndex(s => s.Id == secondSegmentId);
        if (i1 < 0 || i2 < 0 || Math.Abs(i1 - i2) != 1)
            throw new InvalidOperationException("Only adjacent segments in the same meeting can be merged.");

        var first = ordered[Math.Min(i1, i2)];
        var second = ordered[Math.Max(i1, i2)];

        await RecordUndoSnapshotInternalAsync(conn, tx, meetingId, "MergeSegments", ct).ConfigureAwait(false);

        var combinedText = $"{first.Text.Trim()} {second.Text.Trim()}".Trim();
        bool combinedExcluded = first.IsExcludedFromReport || second.IsExcludedFromReport;
        bool combinedRedacted = first.IsRedacted || second.IsRedacted;
        string? combinedEdited = combinedRedacted
            ? "[REDACTED]"
            : (first.EditedText is not null || second.EditedText is not null)
                ? $"{first.EffectiveText.Trim()} {second.EffectiveText.Trim()}".Trim()
                : null;

        var combinedReasons = new SortedSet<SegmentReviewReason>(first.GetReviewReasons());
        foreach (var r in second.GetReviewReasons())
            combinedReasons.Add(r);

        await using (var upd = conn.CreateCommand())
        {
            upd.Transaction = tx;
            upd.CommandText = """
                UPDATE transcript_segments
                SET start_ms = $st, end_ms = $en, text = $txt, edited_text = $edit,
                    excluded_from_report = $excl, is_redacted = $red, review_reasons_json = $reasons
                WHERE id = $id AND meeting_id = $mid;
                """;
            upd.Parameters.AddWithValue("$st", Math.Min(first.StartMs, second.StartMs));
            upd.Parameters.AddWithValue("$en", Math.Max(first.EndMs, second.EndMs));
            upd.Parameters.AddWithValue("$txt", combinedText);
            upd.Parameters.AddWithValue("$edit", (object?)combinedEdited ?? DBNull.Value);
            upd.Parameters.AddWithValue("$excl", combinedExcluded ? 1 : 0);
            upd.Parameters.AddWithValue("$red", combinedRedacted ? 1 : 0);
            upd.Parameters.AddWithValue("$reasons", combinedReasons.Count == 0 ? "[]" : JsonSerializer.Serialize(combinedReasons.ToArray()));
            upd.Parameters.AddWithValue("$id", first.Id);
            upd.Parameters.AddWithValue("$mid", meetingId);
            await upd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        await using (var del = conn.CreateCommand())
        {
            del.Transaction = tx;
            del.CommandText = "DELETE FROM transcript_segments WHERE id = $id AND meeting_id = $mid;";
            del.Parameters.AddWithValue("$id", second.Id);
            del.Parameters.AddWithValue("$mid", meetingId);
            await del.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        await RecalculateSpeakerStatsInternalAsync(conn, tx, meetingId, ct).ConfigureAwait(false);
        await tx.CommitAsync(ct).ConfigureAwait(false);
        return first.Id;
    }

    public async Task SetSegmentRedactedAsync(
        string meetingId, long segmentId, bool redacted, string? redactedText = null, CancellationToken ct = default)
    {
        await using var conn = await OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync(ct).ConfigureAwait(false);
        await RecordUndoSnapshotInternalAsync(conn, tx, meetingId, redacted ? "RedactSegment" : "UnredactSegment", ct).ConfigureAwait(false);

        await using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        if (redacted)
        {
            cmd.CommandText = """
                UPDATE transcript_segments
                SET is_redacted = 1, excluded_from_report = 1, edited_text = $edit
                WHERE id = $id AND meeting_id = $mid;
                """;
            cmd.Parameters.AddWithValue("$edit", string.IsNullOrWhiteSpace(redactedText) ? "[REDACTED]" : redactedText.Trim());
        }
        else
        {
            cmd.CommandText = """
                UPDATE transcript_segments
                SET is_redacted = 0, edited_text = NULL
                WHERE id = $id AND meeting_id = $mid;
                """;
        }
        cmd.Parameters.AddWithValue("$id", segmentId);
        cmd.Parameters.AddWithValue("$mid", meetingId);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        await tx.CommitAsync(ct).ConfigureAwait(false);
    }

    public async Task<bool> HasUndoableTranscriptEditAsync(string meetingId, CancellationToken ct = default)
    {
        await using var conn = await OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM transcript_edit_history WHERE meeting_id = $mid;";
        cmd.Parameters.AddWithValue("$mid", meetingId);
        return Convert.ToInt32(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false)) > 0;
    }

    public async Task<bool> UndoLastTranscriptEditAsync(string meetingId, CancellationToken ct = default)
    {
        await using var conn = await OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync(ct).ConfigureAwait(false);

        long historyId;
        string speakersJson;
        string segmentsJson;
        await using (var sel = conn.CreateCommand())
        {
            sel.Transaction = tx;
            sel.CommandText = """
                SELECT id, before_speakers_json, before_segments_json
                FROM transcript_edit_history
                WHERE meeting_id = $mid
                ORDER BY id DESC LIMIT 1;
                """;
            sel.Parameters.AddWithValue("$mid", meetingId);
            await using var r = await sel.ExecuteReaderAsync(ct).ConfigureAwait(false);
            if (!await r.ReadAsync(ct).ConfigureAwait(false))
                return false;
            historyId = r.GetInt64(0);
            speakersJson = r.GetString(1);
            segmentsJson = r.GetString(2);
        }

        var speakers = JsonSerializer.Deserialize<List<SpeakerRecord>>(speakersJson) ?? new();
        var segments = JsonSerializer.Deserialize<List<TranscriptSegment>>(segmentsJson) ?? new();
        var mode = segments.FirstOrDefault()?.SourceMode ?? TranscriptSourceMode.AsyncRefined;

        await RestoreTranscriptStateInternalAsync(conn, tx, meetingId, mode, speakers, segments, preserveIds: true, ct).ConfigureAwait(false);

        await using (var del = conn.CreateCommand())
        {
            del.Transaction = tx;
            del.CommandText = "DELETE FROM transcript_edit_history WHERE id = $id;";
            del.Parameters.AddWithValue("$id", historyId);
            await del.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        await tx.CommitAsync(ct).ConfigureAwait(false);
        return true;
    }

    private static async Task RestoreTranscriptStateInternalAsync(
        SqliteConnection conn,
        SqliteTransaction tx,
        string meetingId,
        TranscriptSourceMode mode,
        IReadOnlyList<SpeakerRecord> speakers,
        IReadOnlyList<TranscriptSegment> segments,
        bool preserveIds,
        CancellationToken ct)
    {
        await using (var delSeg = conn.CreateCommand())
        {
            delSeg.Transaction = tx;
            delSeg.CommandText = "DELETE FROM transcript_segments WHERE meeting_id = $mid AND source_mode = $mode;";
            delSeg.Parameters.AddWithValue("$mid", meetingId);
            delSeg.Parameters.AddWithValue("$mode", mode.ToString());
            await delSeg.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        foreach (var spk in speakers)
            await UpsertSpeakerInternalAsync(conn, tx, spk, ct).ConfigureAwait(false);

        foreach (var seg in segments)
        {
            if (preserveIds && seg.Id > 0)
            {
                await using var ins = conn.CreateCommand();
                ins.Transaction = tx;
                ins.CommandText = """
                    INSERT INTO transcript_segments (
                        id, meeting_id, speaker_id, source_mode, seq_no, start_ms, end_ms,
                        primary_language, languages_json, is_filler, excluded_from_report, text, edited_text,
                        run_id, stable_segment_key, source_tokens_json, review_reasons_json, is_redacted
                    ) VALUES (
                        $id, $mid, $sid, $mode, $seq, $st, $en, $lang, $langs, $filler, $excluded, $txt, $edit,
                        $runId, $stableKey, $srcTok, $reasons, $redacted
                    );
                    """;
                ins.Parameters.AddWithValue("$id", seg.Id);
                ins.Parameters.AddWithValue("$mid", meetingId);
                ins.Parameters.AddWithValue("$sid", seg.SpeakerId);
                ins.Parameters.AddWithValue("$mode", mode.ToString());
                ins.Parameters.AddWithValue("$seq", seg.SeqNo);
                ins.Parameters.AddWithValue("$st", seg.StartMs);
                ins.Parameters.AddWithValue("$en", seg.EndMs);
                ins.Parameters.AddWithValue("$lang", seg.PrimaryLanguage);
                ins.Parameters.AddWithValue("$langs", seg.LanguagesJson);
                ins.Parameters.AddWithValue("$filler", seg.IsFiller ? 1 : 0);
                ins.Parameters.AddWithValue("$excluded", seg.IsExcludedFromReport ? 1 : 0);
                ins.Parameters.AddWithValue("$txt", seg.Text);
                ins.Parameters.AddWithValue("$edit", (object?)seg.EditedText ?? DBNull.Value);
                ins.Parameters.AddWithValue("$runId", (object?)seg.RunId ?? DBNull.Value);
                ins.Parameters.AddWithValue("$stableKey", (object?)seg.StableSegmentKey ?? DBNull.Value);
                ins.Parameters.AddWithValue("$srcTok", seg.SourceTokensJson ?? "[]");
                ins.Parameters.AddWithValue("$reasons", seg.ReviewReasonsJson ?? "[]");
                ins.Parameters.AddWithValue("$redacted", seg.IsRedacted ? 1 : 0);
                await ins.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }
            else
            {
                await InsertSegmentInternalAsync(conn, tx, meetingId, mode, seg, ct).ConfigureAwait(false);
            }
        }
    }

    public async Task CreateTranscriptRunAsync(TranscriptRunRecord run, CancellationToken ct = default)
    {
        await using var conn = await OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync(ct).ConfigureAwait(false);
        if (run.VersionNumber <= 0)
        {
            await using var verCmd = conn.CreateCommand();
            verCmd.Transaction = tx;
            verCmd.CommandText = "SELECT COALESCE(MAX(version_number), 0) + 1 FROM transcript_runs WHERE meeting_id = $mid;";
            verCmd.Parameters.AddWithValue("$mid", run.MeetingId);
            run.VersionNumber = Convert.ToInt32(await verCmd.ExecuteScalarAsync(ct).ConfigureAwait(false));
        }

        await using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO transcript_runs (
                run_id, meeting_id, version_number, provider, model_version, source_channel,
                operation_kind, trigger_action, based_on_run_id, effective_options_json,
                status, is_active, created_at, completed_at
            ) VALUES (
                $rid, $mid, $ver, $prov, $model, $ch, $op, $trig, $based, $opts, $status, $active, $cat, $comp
            );
            """;
        cmd.Parameters.AddWithValue("$rid", run.RunId);
        cmd.Parameters.AddWithValue("$mid", run.MeetingId);
        cmd.Parameters.AddWithValue("$ver", run.VersionNumber);
        cmd.Parameters.AddWithValue("$prov", run.Provider);
        cmd.Parameters.AddWithValue("$model", run.ModelVersion);
        cmd.Parameters.AddWithValue("$ch", run.SourceChannel);
        cmd.Parameters.AddWithValue("$op", run.OperationKind.ToString());
        cmd.Parameters.AddWithValue("$trig", run.TriggerAction);
        cmd.Parameters.AddWithValue("$based", (object?)run.BasedOnRunId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$opts", run.EffectiveOptionsJson ?? "{}");
        cmd.Parameters.AddWithValue("$status", run.Status);
        cmd.Parameters.AddWithValue("$active", run.IsActive ? 1 : 0);
        cmd.Parameters.AddWithValue("$cat", run.CreatedAt.ToString("O"));
        cmd.Parameters.AddWithValue("$comp", (object?)run.CompletedAt?.ToString("O") ?? DBNull.Value);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        await tx.CommitAsync(ct).ConfigureAwait(false);
    }

    public async Task UpdateTranscriptRunStatusAsync(string runId, string status, bool? isActive = null, CancellationToken ct = default)
    {
        await using var conn = await OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            UPDATE transcript_runs
            SET status = $status,
                is_active = COALESCE($active, is_active),
                completed_at = CASE WHEN $status IN ('Completed', 'Failed', 'Cancelled', 'Promoted') THEN $now ELSE completed_at END
            WHERE run_id = $rid;
            """;
        cmd.Parameters.AddWithValue("$rid", runId);
        cmd.Parameters.AddWithValue("$status", status);
        cmd.Parameters.AddWithValue("$active", isActive.HasValue ? (isActive.Value ? 1 : 0) : DBNull.Value);
        cmd.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToString("O"));
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<TranscriptRunRecord>> GetTranscriptRunsAsync(string meetingId, CancellationToken ct = default)
    {
        var list = new List<TranscriptRunRecord>();
        await using var conn = await OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT * FROM transcript_runs WHERE meeting_id = $mid ORDER BY version_number DESC, created_at DESC;";
        cmd.Parameters.AddWithValue("$mid", meetingId);
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false))
        {
            list.Add(new TranscriptRunRecord
            {
                RunId = r.GetString(r.GetOrdinal("run_id")),
                MeetingId = r.GetString(r.GetOrdinal("meeting_id")),
                VersionNumber = r.GetInt32(r.GetOrdinal("version_number")),
                Provider = r.GetString(r.GetOrdinal("provider")),
                ModelVersion = r.GetString(r.GetOrdinal("model_version")),
                SourceChannel = r.GetString(r.GetOrdinal("source_channel")),
                OperationKind = Enum.TryParse<JobOperationKind>(r.GetString(r.GetOrdinal("operation_kind")), out var op) ? op : JobOperationKind.LocalTranscribe,
                TriggerAction = r.GetString(r.GetOrdinal("trigger_action")),
                BasedOnRunId = TryGetNullableString(r, "based_on_run_id"),
                EffectiveOptionsJson = r.GetString(r.GetOrdinal("effective_options_json")),
                Status = r.GetString(r.GetOrdinal("status")),
                IsActive = r.GetInt32(r.GetOrdinal("is_active")) == 1,
                CreatedAt = DateTimeOffset.Parse(r.GetString(r.GetOrdinal("created_at"))),
                CompletedAt = TryGetNullableString(r, "completed_at") is { } comp ? DateTimeOffset.Parse(comp) : null
            });
        }
        return list;
    }

    public async Task SaveTranscriptVersionSnapshotAsync(
        string runId, string meetingId, IReadOnlyList<SpeakerRecord> speakers, IReadOnlyList<TranscriptSegment> segments, CancellationToken ct = default)
    {
        await using var conn = await OpenConnectionAsync(ct).ConfigureAwait(false);
        await SaveSnapshotInternalAsync(conn, null, runId, meetingId, speakers, segments, ct).ConfigureAwait(false);
    }

    private static async Task SaveSnapshotInternalAsync(
        SqliteConnection conn, SqliteTransaction? tx, string runId, string meetingId,
        IReadOnlyList<SpeakerRecord> speakers, IReadOnlyList<TranscriptSegment> segments, CancellationToken ct)
    {
        await using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO transcript_version_snapshots (run_id, meeting_id, speakers_json, segments_json, created_at)
            VALUES ($rid, $mid, $spk, $seg, $at)
            ON CONFLICT(run_id) DO UPDATE SET speakers_json = excluded.speakers_json, segments_json = excluded.segments_json;
            """;
        cmd.Parameters.AddWithValue("$rid", runId);
        cmd.Parameters.AddWithValue("$mid", meetingId);
        cmd.Parameters.AddWithValue("$spk", JsonSerializer.Serialize(speakers));
        cmd.Parameters.AddWithValue("$seg", JsonSerializer.Serialize(segments));
        cmd.Parameters.AddWithValue("$at", DateTimeOffset.UtcNow.ToString("O"));
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public async Task<MeetingTranscript?> GetTranscriptVersionSnapshotAsync(string runId, CancellationToken ct = default)
    {
        await using var conn = await OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT speakers_json, segments_json FROM transcript_version_snapshots WHERE run_id = $rid;";
        cmd.Parameters.AddWithValue("$rid", runId);
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await r.ReadAsync(ct).ConfigureAwait(false))
            return null;
        var speakers = JsonSerializer.Deserialize<List<SpeakerRecord>>(r.GetString(0)) ?? new();
        var segments = JsonSerializer.Deserialize<List<TranscriptSegment>>(r.GetString(1)) ?? new();
        return new MeetingTranscript(speakers, segments);
    }

    public async Task PromoteTranscriptRunAsync(
        string meetingId,
        string runId,
        IReadOnlyList<SpeakerRecord> speakers,
        IReadOnlyList<TranscriptSegment> segments,
        CancellationToken ct = default,
        string? sttProvider = null)
    {
        await using var conn = await OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync(ct).ConfigureAwait(false);

        // Archive previous active state (including all manual edits, redactions, exclusions, and renames)
        // into its snapshot BEFORE changing active_transcript_run_id or replacing active rows.
        string? prevRunId = null;
        await using (var prevCmd = conn.CreateCommand())
        {
            prevCmd.Transaction = tx;
            prevCmd.CommandText = "SELECT active_transcript_run_id FROM meetings WHERE id = $mid;";
            prevCmd.Parameters.AddWithValue("$mid", meetingId);
            prevRunId = await prevCmd.ExecuteScalarAsync(ct).ConfigureAwait(false) as string;
        }
        var currentSpeakers = await ReadAllSpeakersInternalAsync(conn, tx, meetingId, ct).ConfigureAwait(false);
        var currentSegments = await ReadSegmentsAsync(conn, tx, meetingId, ct).ConfigureAwait(false);
        if (currentSegments.Count > 0 && !string.Equals(prevRunId, runId, StringComparison.Ordinal))
        {
            if (string.IsNullOrWhiteSpace(prevRunId))
            {
                prevRunId = "legacy_" + Guid.NewGuid().ToString("N")[..12];
                await using var insPrev = conn.CreateCommand();
                insPrev.Transaction = tx;
                insPrev.CommandText = """
                    INSERT OR IGNORE INTO transcript_runs (
                        run_id, meeting_id, version_number, provider, model_version, source_channel,
                        operation_kind, trigger_action, based_on_run_id, effective_options_json,
                        status, is_active, created_at, completed_at
                    ) VALUES (
                        $rid, $mid, 0, 'legacy', '', 'All', 'LocalTranscribe', 'legacy_archive', NULL, '{}',
                        'Completed', 0, $now, $now
                    );
                    """;
                insPrev.Parameters.AddWithValue("$rid", prevRunId);
                insPrev.Parameters.AddWithValue("$mid", meetingId);
                insPrev.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToString("O"));
                await insPrev.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }
            await SaveSnapshotInternalAsync(conn, tx, prevRunId, meetingId, currentSpeakers, currentSegments, ct).ConfigureAwait(false);
        }

        // Replace active segments and speakers atomically.
        await RestoreTranscriptStateInternalAsync(conn, tx, meetingId, TranscriptSourceMode.AsyncRefined, speakers, segments, preserveIds: false, ct).ConfigureAwait(false);
        var insertedSegments = await ReadSegmentsAsync(conn, tx, meetingId, ct).ConfigureAwait(false);
        await SaveSnapshotInternalAsync(conn, tx, runId, meetingId, speakers, insertedSegments, ct).ConfigureAwait(false);

        await using (var deactivate = conn.CreateCommand())
        {
            deactivate.Transaction = tx;
            deactivate.CommandText = "UPDATE transcript_runs SET is_active = 0 WHERE meeting_id = $mid;";
            deactivate.Parameters.AddWithValue("$mid", meetingId);
            await deactivate.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
        await using (var activate = conn.CreateCommand())
        {
            activate.Transaction = tx;
            activate.CommandText = "UPDATE transcript_runs SET is_active = 1, status = 'Promoted', completed_at = $now WHERE run_id = $rid;";
            activate.Parameters.AddWithValue("$rid", runId);
            activate.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToString("O"));
            await activate.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
        await using (var updMeeting = conn.CreateCommand())
        {
            updMeeting.Transaction = tx;
            updMeeting.CommandText = """
                UPDATE meetings
                SET transcript_source = 'AsyncRefined',
                    active_transcript_run_id = $rid,
                    stt_provider = COALESCE($prov, stt_provider),
                    status = $status,
                    error_message = NULL,
                    updated_at = $now
                WHERE id = $mid;
                """;
            updMeeting.Parameters.AddWithValue("$rid", runId);
            updMeeting.Parameters.AddWithValue("$mid", meetingId);
            updMeeting.Parameters.AddWithValue("$prov", (object?)sttProvider ?? DBNull.Value);
            updMeeting.Parameters.AddWithValue("$status", segments.All(s => s.IsFiller)
                ? MeetingStatus.NoSpeech.ToString() : MeetingStatus.TranscriptReady.ToString());
            updMeeting.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToString("O"));
            await updMeeting.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        await tx.CommitAsync(ct).ConfigureAwait(false);
    }

    public async Task<bool> RollbackToTranscriptRunAsync(string meetingId, string targetRunId, CancellationToken ct = default)
    {
        await using var conn = await OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync(ct).ConfigureAwait(false);

        string? speakersJson;
        string? segmentsJson;
        await using (var sel = conn.CreateCommand())
        {
            sel.Transaction = tx;
            sel.CommandText = "SELECT speakers_json, segments_json FROM transcript_version_snapshots WHERE run_id = $rid AND meeting_id = $mid;";
            sel.Parameters.AddWithValue("$rid", targetRunId);
            sel.Parameters.AddWithValue("$mid", meetingId);
            await using var r = await sel.ExecuteReaderAsync(ct).ConfigureAwait(false);
            if (!await r.ReadAsync(ct).ConfigureAwait(false))
                return false;
            speakersJson = r.GetString(0);
            segmentsJson = r.GetString(1);
        }

        // Archive the currently active version's latest manual edits/redactions BEFORE switching away from it!
        string? currentActiveRunId = null;
        await using (var curCmd = conn.CreateCommand())
        {
            curCmd.Transaction = tx;
            curCmd.CommandText = "SELECT active_transcript_run_id FROM meetings WHERE id = $mid;";
            curCmd.Parameters.AddWithValue("$mid", meetingId);
            currentActiveRunId = await curCmd.ExecuteScalarAsync(ct).ConfigureAwait(false) as string;
        }
        if (!string.IsNullOrWhiteSpace(currentActiveRunId) &&
            !string.Equals(currentActiveRunId, targetRunId, StringComparison.Ordinal))
        {
            var currentSpeakers = await ReadAllSpeakersInternalAsync(conn, tx, meetingId, ct).ConfigureAwait(false);
            var currentSegments = await ReadSegmentsAsync(conn, tx, meetingId, ct).ConfigureAwait(false);
            if (currentSegments.Count > 0)
                await SaveSnapshotInternalAsync(conn, tx, currentActiveRunId, meetingId, currentSpeakers, currentSegments, ct).ConfigureAwait(false);
        }

        string? targetProvider = null;
        await using (var provCmd = conn.CreateCommand())
        {
            provCmd.Transaction = tx;
            provCmd.CommandText = "SELECT provider FROM transcript_runs WHERE run_id = $rid AND meeting_id = $mid;";
            provCmd.Parameters.AddWithValue("$rid", targetRunId);
            provCmd.Parameters.AddWithValue("$mid", meetingId);
            var rawProv = await provCmd.ExecuteScalarAsync(ct).ConfigureAwait(false) as string;
            if (!string.IsNullOrWhiteSpace(rawProv))
            {
                targetProvider = rawProv.StartsWith("soniox", StringComparison.OrdinalIgnoreCase)
                    ? "soniox_async"
                    : rawProv.StartsWith("whisper", StringComparison.OrdinalIgnoreCase)
                        ? "whisper_local"
                        : null;
            }
        }

        var speakers = JsonSerializer.Deserialize<List<SpeakerRecord>>(speakersJson) ?? new();
        var segments = JsonSerializer.Deserialize<List<TranscriptSegment>>(segmentsJson) ?? new();
        await RestoreTranscriptStateInternalAsync(conn, tx, meetingId, TranscriptSourceMode.AsyncRefined, speakers, segments, preserveIds: true, ct).ConfigureAwait(false);

        await using (var deactivate = conn.CreateCommand())
        {
            deactivate.Transaction = tx;
            deactivate.CommandText = "UPDATE transcript_runs SET is_active = 0 WHERE meeting_id = $mid;";
            deactivate.Parameters.AddWithValue("$mid", meetingId);
            await deactivate.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
        await using (var activate = conn.CreateCommand())
        {
            activate.Transaction = tx;
            activate.CommandText = "UPDATE transcript_runs SET is_active = 1 WHERE run_id = $rid;";
            activate.Parameters.AddWithValue("$rid", targetRunId);
            await activate.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
        await using (var updMeeting = conn.CreateCommand())
        {
            updMeeting.Transaction = tx;
            updMeeting.CommandText = """
                UPDATE meetings
                SET active_transcript_run_id = $rid,
                    stt_provider = COALESCE($prov, stt_provider),
                    status = $status,
                    updated_at = $now
                WHERE id = $mid;
                """;
            updMeeting.Parameters.AddWithValue("$rid", targetRunId);
            updMeeting.Parameters.AddWithValue("$prov", (object?)targetProvider ?? DBNull.Value);
            updMeeting.Parameters.AddWithValue("$status", segments.Count > 0 && segments.All(s => s.IsFiller)
                ? MeetingStatus.NoSpeech.ToString() : MeetingStatus.TranscriptReady.ToString());
            updMeeting.Parameters.AddWithValue("$mid", meetingId);
            updMeeting.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToString("O"));
            await updMeeting.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        await tx.CommitAsync(ct).ConfigureAwait(false);
        return true;
    }

    public async Task<RawTrackTranscriptCacheEntry?> GetRawTrackTranscriptCacheAsync(string cacheKey, CancellationToken ct = default)
    {
        await using var conn = await OpenConnectionAsync(ct).ConfigureAwait(false);
        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "SELECT * FROM raw_stt_cache WHERE cache_key = $key;";
            cmd.Parameters.AddWithValue("$key", cacheKey);
            await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            if (await r.ReadAsync(ct).ConfigureAwait(false))
                return ReadRawCache(r);
        }

        await using (var linkCmd = conn.CreateCommand())
        {
            linkCmd.CommandText = "SELECT * FROM meeting_raw_stt_links WHERE cache_key = $key ORDER BY created_at DESC LIMIT 1;";
            linkCmd.Parameters.AddWithValue("$key", cacheKey);
            await using var lr = await linkCmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            return await lr.ReadAsync(ct).ConfigureAwait(false) ? ReadRawCache(lr) : null;
        }
    }

    public async Task<RawTrackTranscriptCacheEntry?> GetLatestRawTrackTranscriptCacheAsync(
        string meetingId, AudioChannelKind channel, string? provider = null, CancellationToken ct = default)
    {
        await using var conn = await OpenConnectionAsync(ct).ConfigureAwait(false);
        await using (var linkCmd = conn.CreateCommand())
        {
            linkCmd.CommandText = string.IsNullOrWhiteSpace(provider)
                ? "SELECT * FROM meeting_raw_stt_links WHERE meeting_id = $mid AND source_channel = $ch ORDER BY created_at DESC LIMIT 1;"
                : "SELECT * FROM meeting_raw_stt_links WHERE meeting_id = $mid AND source_channel = $ch AND provider = $prov ORDER BY created_at DESC LIMIT 1;";
            linkCmd.Parameters.AddWithValue("$mid", meetingId);
            linkCmd.Parameters.AddWithValue("$ch", channel.ToString());
            if (!string.IsNullOrWhiteSpace(provider))
                linkCmd.Parameters.AddWithValue("$prov", provider);
            await using var lr = await linkCmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            if (await lr.ReadAsync(ct).ConfigureAwait(false))
                return ReadRawCache(lr);
        }

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = string.IsNullOrWhiteSpace(provider)
            ? "SELECT * FROM raw_stt_cache WHERE meeting_id = $mid AND source_channel = $ch ORDER BY created_at DESC LIMIT 1;"
            : "SELECT * FROM raw_stt_cache WHERE meeting_id = $mid AND source_channel = $ch AND provider = $prov ORDER BY created_at DESC LIMIT 1;";
        cmd.Parameters.AddWithValue("$mid", meetingId);
        cmd.Parameters.AddWithValue("$ch", channel.ToString());
        if (!string.IsNullOrWhiteSpace(provider))
            cmd.Parameters.AddWithValue("$prov", provider);
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await r.ReadAsync(ct).ConfigureAwait(false) ? ReadRawCache(r) : null;
    }

    public async Task SaveRawTrackTranscriptCacheAsync(RawTrackTranscriptCacheEntry entry, CancellationToken ct = default)
    {
        await using var conn = await OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync(ct).ConfigureAwait(false);

        await using (var cmd = conn.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT INTO raw_stt_cache (
                    cache_key, meeting_id, source_channel, audio_hash, prep_version,
                    provider, model_version, language, effective_options_json, result_json, created_at
                ) VALUES (
                    $key, $mid, $ch, $hash, $prep, $prov, $model, $lang, $opts, $res, $at
                )
                ON CONFLICT(cache_key) DO UPDATE SET result_json = excluded.result_json, created_at = excluded.created_at;
                """;
            cmd.Parameters.AddWithValue("$key", entry.CacheKey);
            cmd.Parameters.AddWithValue("$mid", entry.MeetingId);
            cmd.Parameters.AddWithValue("$ch", entry.Channel.ToString());
            cmd.Parameters.AddWithValue("$hash", entry.AudioHash);
            cmd.Parameters.AddWithValue("$prep", entry.PrepVersion);
            cmd.Parameters.AddWithValue("$prov", entry.Provider);
            cmd.Parameters.AddWithValue("$model", entry.ModelVersion);
            cmd.Parameters.AddWithValue("$lang", entry.Language);
            cmd.Parameters.AddWithValue("$opts", entry.EffectiveOptionsJson ?? "{}");
            cmd.Parameters.AddWithValue("$res", entry.ResultJson);
            cmd.Parameters.AddWithValue("$at", entry.CreatedAt.ToString("O"));
            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        await using (var linkCmd = conn.CreateCommand())
        {
            linkCmd.Transaction = tx;
            linkCmd.CommandText = """
                INSERT INTO meeting_raw_stt_links (
                    meeting_id, source_channel, provider, cache_key, audio_hash, prep_version,
                    model_version, language, effective_options_json, result_json, created_at
                ) VALUES (
                    $mid, $ch, $prov, $key, $hash, $prep, $model, $lang, $opts, $res, $at
                )
                ON CONFLICT(meeting_id, source_channel, provider, cache_key)
                DO UPDATE SET result_json = excluded.result_json, created_at = excluded.created_at;
                """;
            linkCmd.Parameters.AddWithValue("$mid", entry.MeetingId);
            linkCmd.Parameters.AddWithValue("$ch", entry.Channel.ToString());
            linkCmd.Parameters.AddWithValue("$prov", entry.Provider);
            linkCmd.Parameters.AddWithValue("$key", entry.CacheKey);
            linkCmd.Parameters.AddWithValue("$hash", entry.AudioHash);
            linkCmd.Parameters.AddWithValue("$prep", entry.PrepVersion);
            linkCmd.Parameters.AddWithValue("$model", entry.ModelVersion);
            linkCmd.Parameters.AddWithValue("$lang", entry.Language);
            linkCmd.Parameters.AddWithValue("$opts", entry.EffectiveOptionsJson ?? "{}");
            linkCmd.Parameters.AddWithValue("$res", entry.ResultJson);
            linkCmd.Parameters.AddWithValue("$at", entry.CreatedAt.ToString("O"));
            await linkCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        await tx.CommitAsync(ct).ConfigureAwait(false);
    }

    private static RawTrackTranscriptCacheEntry ReadRawCache(SqliteDataReader r) => new()
    {
        CacheKey = r.GetString(r.GetOrdinal("cache_key")),
        MeetingId = r.GetString(r.GetOrdinal("meeting_id")),
        Channel = Enum.Parse<AudioChannelKind>(r.GetString(r.GetOrdinal("source_channel"))),
        AudioHash = r.GetString(r.GetOrdinal("audio_hash")),
        PrepVersion = r.GetString(r.GetOrdinal("prep_version")),
        Provider = r.GetString(r.GetOrdinal("provider")),
        ModelVersion = r.GetString(r.GetOrdinal("model_version")),
        Language = r.GetString(r.GetOrdinal("language")),
        EffectiveOptionsJson = r.GetString(r.GetOrdinal("effective_options_json")),
        ResultJson = r.GetString(r.GetOrdinal("result_json")),
        CreatedAt = DateTimeOffset.Parse(r.GetString(r.GetOrdinal("created_at")))
    };

    public async Task<DiarizationCacheEntry?> GetDiarizationCacheAsync(string cacheKey, CancellationToken ct = default)
    {
        await using var conn = await OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT * FROM diarization_cache WHERE cache_key = $key;";
        cmd.Parameters.AddWithValue("$key", cacheKey);
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await r.ReadAsync(ct).ConfigureAwait(false))
            return null;
        return new DiarizationCacheEntry
        {
            CacheKey = r.GetString(r.GetOrdinal("cache_key")),
            MeetingId = r.GetString(r.GetOrdinal("meeting_id")),
            Channel = Enum.Parse<AudioChannelKind>(r.GetString(r.GetOrdinal("source_channel"))),
            RawTranscriptCacheKey = r.GetString(r.GetOrdinal("raw_transcript_cache_key")),
            DiarizationModel = r.GetString(r.GetOrdinal("diarization_model")),
            ClusterThreshold = (float)r.GetDouble(r.GetOrdinal("cluster_threshold")),
            ExpectedSpeakerCount = r.IsDBNull(r.GetOrdinal("expected_speaker_count")) ? null : r.GetInt32(r.GetOrdinal("expected_speaker_count")),
            SegmentsJson = r.GetString(r.GetOrdinal("segments_json")),
            CreatedAt = DateTimeOffset.Parse(r.GetString(r.GetOrdinal("created_at")))
        };
    }

    public async Task SaveDiarizationCacheAsync(DiarizationCacheEntry entry, CancellationToken ct = default)
    {
        await using var conn = await OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO diarization_cache (
                cache_key, meeting_id, source_channel, raw_transcript_cache_key,
                diarization_model, cluster_threshold, expected_speaker_count, segments_json, created_at
            ) VALUES (
                $key, $mid, $ch, $rawKey, $model, $thr, $exp, $segs, $at
            )
            ON CONFLICT(cache_key) DO UPDATE SET segments_json = excluded.segments_json, created_at = excluded.created_at;
            """;
        cmd.Parameters.AddWithValue("$key", entry.CacheKey);
        cmd.Parameters.AddWithValue("$mid", entry.MeetingId);
        cmd.Parameters.AddWithValue("$ch", entry.Channel.ToString());
        cmd.Parameters.AddWithValue("$rawKey", entry.RawTranscriptCacheKey);
        cmd.Parameters.AddWithValue("$model", entry.DiarizationModel);
        cmd.Parameters.AddWithValue("$thr", entry.ClusterThreshold);
        cmd.Parameters.AddWithValue("$exp", (object?)entry.ExpectedSpeakerCount ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$segs", entry.SegmentsJson);
        cmd.Parameters.AddWithValue("$at", entry.CreatedAt.ToString("O"));
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public async Task UpsertRemoteJobAsync(RemoteJobRecord job, CancellationToken ct = default)
    {
        job.UpdatedAt = DateTimeOffset.UtcNow;
        await using var conn = await OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO remote_jobs (
                id, meeting_id, run_id, source_channel, provider, state, cleanup_state,
                remote_file_id, remote_transcription_id, client_reference_id, consent_fingerprint,
                model_version, language_hints_json, audio_duration_ms,
                transcription_deleted, file_deleted, last_error_code, last_error_message,
                created_at, updated_at
            ) VALUES (
                $id, $mid, $rid, $ch, $prov, $state, $cstate,
                $fid, $tid, $cref, $cfp, $model, $hints, $dur,
                $tdel, $fdel, $ecode, $emsg, $cat, $uat
            )
            ON CONFLICT(id) DO UPDATE SET
                state = excluded.state,
                cleanup_state = excluded.cleanup_state,
                remote_file_id = COALESCE(excluded.remote_file_id, remote_jobs.remote_file_id),
                remote_transcription_id = COALESCE(excluded.remote_transcription_id, remote_jobs.remote_transcription_id),
                transcription_deleted = excluded.transcription_deleted,
                file_deleted = excluded.file_deleted,
                last_error_code = excluded.last_error_code,
                last_error_message = excluded.last_error_message,
                updated_at = excluded.updated_at;
            """;
        cmd.Parameters.AddWithValue("$id", job.Id);
        cmd.Parameters.AddWithValue("$mid", job.MeetingId);
        cmd.Parameters.AddWithValue("$rid", job.RunId);
        cmd.Parameters.AddWithValue("$ch", job.Channel.ToString());
        cmd.Parameters.AddWithValue("$prov", job.Provider);
        cmd.Parameters.AddWithValue("$state", job.State.ToString());
        cmd.Parameters.AddWithValue("$cstate", job.CleanupState.ToString());
        cmd.Parameters.AddWithValue("$fid", (object?)job.RemoteFileId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$tid", (object?)job.RemoteTranscriptionId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$cref", job.ClientReferenceId);
        cmd.Parameters.AddWithValue("$cfp", job.ConsentFingerprint);
        cmd.Parameters.AddWithValue("$model", job.ModelVersion);
        cmd.Parameters.AddWithValue("$hints", job.LanguageHintsJson ?? "[]");
        cmd.Parameters.AddWithValue("$dur", job.AudioDurationMs);
        cmd.Parameters.AddWithValue("$tdel", job.TranscriptionDeleted ? 1 : 0);
        cmd.Parameters.AddWithValue("$fdel", job.FileDeleted ? 1 : 0);
        cmd.Parameters.AddWithValue("$ecode", (object?)job.LastErrorCode ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$emsg", (object?)job.LastErrorMessage ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$cat", job.CreatedAt.ToString("O"));
        cmd.Parameters.AddWithValue("$uat", job.UpdatedAt.ToString("O"));
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public async Task<RemoteJobRecord?> GetRemoteJobAsync(string jobId, CancellationToken ct = default)
    {
        await using var conn = await OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT * FROM remote_jobs WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", jobId);
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await r.ReadAsync(ct).ConfigureAwait(false) ? ReadRemoteJob(r) : null;
    }

    public async Task<IReadOnlyList<RemoteJobRecord>> GetRemoteJobsForMeetingAsync(string meetingId, CancellationToken ct = default)
    {
        var list = new List<RemoteJobRecord>();
        await using var conn = await OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT * FROM remote_jobs WHERE meeting_id = $mid ORDER BY updated_at DESC;";
        cmd.Parameters.AddWithValue("$mid", meetingId);
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false))
            list.Add(ReadRemoteJob(r));
        return list;
    }

    public async Task<IReadOnlyList<RemoteJobRecord>> GetPendingRemoteJobsAsync(CancellationToken ct = default)
    {
        var list = new List<RemoteJobRecord>();
        await using var conn = await OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT * FROM remote_jobs
            WHERE state IN ('UploadPending', 'Uploaded', 'CreatePending', 'Queued', 'Processing', 'Completed', 'AmbiguousUpload', 'AmbiguousCreate', 'CancelledLocally')
               OR cleanup_state IN ('Pending', 'TranscriptionDeleted', 'Failed', 'SkippedOffline')
               OR (remote_transcription_id IS NOT NULL AND transcription_deleted = 0)
               OR (remote_file_id IS NOT NULL AND file_deleted = 0)
            ORDER BY updated_at ASC;
            """;
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false))
            list.Add(ReadRemoteJob(r));
        return list;
    }

    private static RemoteJobRecord ReadRemoteJob(SqliteDataReader r) => new()
    {
        Id = r.GetString(r.GetOrdinal("id")),
        MeetingId = r.GetString(r.GetOrdinal("meeting_id")),
        RunId = r.GetString(r.GetOrdinal("run_id")),
        Channel = Enum.Parse<AudioChannelKind>(r.GetString(r.GetOrdinal("source_channel"))),
        Provider = r.GetString(r.GetOrdinal("provider")),
        State = Enum.Parse<RemoteJobState>(r.GetString(r.GetOrdinal("state"))),
        CleanupState = Enum.Parse<RemoteCleanupState>(r.GetString(r.GetOrdinal("cleanup_state"))),
        RemoteFileId = TryGetNullableString(r, "remote_file_id"),
        RemoteTranscriptionId = TryGetNullableString(r, "remote_transcription_id"),
        ClientReferenceId = r.GetString(r.GetOrdinal("client_reference_id")),
        ConsentFingerprint = r.GetString(r.GetOrdinal("consent_fingerprint")),
        ModelVersion = r.GetString(r.GetOrdinal("model_version")),
        LanguageHintsJson = r.GetString(r.GetOrdinal("language_hints_json")),
        AudioDurationMs = r.GetInt64(r.GetOrdinal("audio_duration_ms")),
        TranscriptionDeleted = r.GetInt32(r.GetOrdinal("transcription_deleted")) == 1,
        FileDeleted = r.GetInt32(r.GetOrdinal("file_deleted")) == 1,
        LastErrorCode = TryGetNullableString(r, "last_error_code"),
        LastErrorMessage = TryGetNullableString(r, "last_error_message"),
        CreatedAt = DateTimeOffset.Parse(r.GetString(r.GetOrdinal("created_at"))),
        UpdatedAt = DateTimeOffset.Parse(r.GetString(r.GetOrdinal("updated_at")))
    };

    public async Task UpsertVoiceProfileAsync(StoredVoiceProfileRow profile, CancellationToken ct = default)
    {
        await using var conn = await OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        // Store redacted placeholder in plaintext `name` column; actual display name & embeddings live inside DPAPI encrypted_payload.
        cmd.CommandText = """
            INSERT INTO voice_profiles (id, name, embedding_vec, encrypted_payload, model_version, is_enabled, sample_count, created_at, updated_at)
            VALUES ($id, '[encrypted]', NULL, $payload, $model, $enabled, $samples, $created, $updated)
            ON CONFLICT(id) DO UPDATE SET
                encrypted_payload = excluded.encrypted_payload,
                model_version = excluded.model_version,
                is_enabled = excluded.is_enabled,
                sample_count = excluded.sample_count,
                updated_at = excluded.updated_at;
            """;
        cmd.Parameters.AddWithValue("$id", profile.Id);
        cmd.Parameters.AddWithValue("$payload", profile.EncryptedPayload);
        cmd.Parameters.AddWithValue("$model", profile.ModelVersion);
        cmd.Parameters.AddWithValue("$enabled", profile.IsEnabled ? 1 : 0);
        cmd.Parameters.AddWithValue("$samples", profile.SampleCount);
        cmd.Parameters.AddWithValue("$created", profile.CreatedAt.ToString("O"));
        cmd.Parameters.AddWithValue("$updated", profile.UpdatedAt.ToString("O"));
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<StoredVoiceProfileRow>> ListVoiceProfilesAsync(CancellationToken ct = default)
    {
        var list = new List<StoredVoiceProfileRow>();
        await using var conn = await OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT id, encrypted_payload, model_version, is_enabled, sample_count, created_at, updated_at FROM voice_profiles WHERE encrypted_payload IS NOT NULL ORDER BY updated_at DESC;";
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false))
        {
            list.Add(new StoredVoiceProfileRow
            {
                Id = r.GetString(0),
                EncryptedPayload = (byte[])r.GetValue(1),
                ModelVersion = r.IsDBNull(2) ? string.Empty : r.GetString(2),
                IsEnabled = !r.IsDBNull(3) && r.GetInt32(3) == 1,
                SampleCount = r.IsDBNull(4) ? 0 : r.GetInt32(4),
                CreatedAt = r.IsDBNull(5) ? DateTimeOffset.UtcNow : DateTimeOffset.Parse(r.GetString(5)),
                UpdatedAt = DateTimeOffset.Parse(r.GetString(6))
            });
        }
        return list;
    }

    public async Task SetVoiceProfileEnabledAsync(string profileId, bool enabled, CancellationToken ct = default)
    {
        await using var conn = await OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE voice_profiles SET is_enabled = $en, updated_at = $now WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", profileId);
        cmd.Parameters.AddWithValue("$en", enabled ? 1 : 0);
        cmd.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToString("O"));
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public async Task DeleteVoiceProfileAsync(string profileId, CancellationToken ct = default)
    {
        await using var conn = await OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync(ct).ConfigureAwait(false);

        // Remove automatic profile links and unaccepted suggestions ONLY; NEVER alter user-written display_name / verified_display_name!
        await using (var unlink = conn.CreateCommand())
        {
            unlink.Transaction = tx;
            unlink.CommandText = """
                UPDATE speakers
                SET voice_profile_id = NULL,
                    suggested_profile_name = CASE WHEN verified_display_name IS NULL THEN NULL ELSE suggested_profile_name END
                WHERE voice_profile_id = $pid;
                """;
            unlink.Parameters.AddWithValue("$pid", profileId);
            await unlink.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        await using (var del = conn.CreateCommand())
        {
            del.Transaction = tx;
            del.CommandText = "DELETE FROM voice_profiles WHERE id = $pid;";
            del.Parameters.AddWithValue("$pid", profileId);
            await del.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        await tx.CommitAsync(ct).ConfigureAwait(false);
    }

    public async Task SetSpeakerProfileSuggestionAsync(string meetingId, string speakerId, string profileId, string suggestedName, CancellationToken ct = default)
    {
        await using var conn = await OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        // Never overwrite an already user-verified speaker name.
        cmd.CommandText = """
            UPDATE speakers
            SET voice_profile_id = $pid, suggested_profile_name = $name
            WHERE id = $sid AND meeting_id = $mid AND verified_display_name IS NULL;
            """;
        cmd.Parameters.AddWithValue("$pid", profileId);
        cmd.Parameters.AddWithValue("$name", suggestedName.Trim());
        cmd.Parameters.AddWithValue("$sid", speakerId);
        cmd.Parameters.AddWithValue("$mid", meetingId);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public async Task AcceptSpeakerProfileSuggestionAsync(string meetingId, string speakerId, string profileId, string displayName, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(displayName) || displayName.Trim().Length > 120)
            throw new ArgumentException(AppText.Get("Local.SpeakerName"), nameof(displayName));
        await using var conn = await OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync(ct).ConfigureAwait(false);
        await RecordUndoSnapshotInternalAsync(conn, tx, meetingId, "AcceptVoiceProfileSuggestion", ct).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            UPDATE speakers
            SET display_name = $name,
                verified_display_name = $name,
                voice_profile_id = $pid,
                suggested_profile_name = NULL,
                needs_review = 0
            WHERE id = $sid AND meeting_id = $mid;
            """;
        cmd.Parameters.AddWithValue("$name", displayName.Trim());
        cmd.Parameters.AddWithValue("$pid", profileId);
        cmd.Parameters.AddWithValue("$sid", speakerId);
        cmd.Parameters.AddWithValue("$mid", meetingId);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        await tx.CommitAsync(ct).ConfigureAwait(false);
    }

    public async Task RejectSpeakerProfileSuggestionAsync(string meetingId, string speakerId, CancellationToken ct = default)
    {
        await using var conn = await OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            UPDATE speakers
            SET voice_profile_id = NULL, suggested_profile_name = NULL
            WHERE id = $sid AND meeting_id = $mid;
            """;
        cmd.Parameters.AddWithValue("$sid", speakerId);
        cmd.Parameters.AddWithValue("$mid", meetingId);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static string? TryGetNullableString(SqliteDataReader r, string col)
    {
        for (int i = 0; i < r.FieldCount; i++)
        {
            if (string.Equals(r.GetName(i), col, StringComparison.OrdinalIgnoreCase))
                return r.IsDBNull(i) ? null : r.GetString(i);
        }
        return null;
    }

    private static int TryGetInt32(SqliteDataReader r, string col)
    {
        for (int i = 0; i < r.FieldCount; i++)
        {
            if (string.Equals(r.GetName(i), col, StringComparison.OrdinalIgnoreCase))
                return r.IsDBNull(i) ? 0 : r.GetInt32(i);
        }
        return 0;
    }

    private static MeetingRecord ReadMeeting(SqliteDataReader r) => new()
    {
        Id = r.GetString(r.GetOrdinal("id")),
        Title = r.GetString(r.GetOrdinal("title")),
        MeetingDate = DateOnly.Parse(r.GetString(r.GetOrdinal("meeting_date"))),
        CaptureMode = Enum.Parse<CaptureMode>(r.GetString(r.GetOrdinal("capture_mode"))),
        LocalMultiSpeaker = r.GetInt32(r.GetOrdinal("local_multi_speaker")) == 1,
        TargetAppName = r.IsDBNull(r.GetOrdinal("target_app_name")) ? null : r.GetString(r.GetOrdinal("target_app_name")),
        LiveTranslationEnabled = r.GetInt32(r.GetOrdinal("live_translation_enabled")) == 1,
        PreferredLanguage = r.GetString(r.GetOrdinal("preferred_language")),
        Status = Enum.Parse<MeetingStatus>(r.GetString(r.GetOrdinal("status"))),
        TranscriptSource = r["transcript_source"] is string source ? Enum.Parse<TranscriptSourceMode>(source) : null,
        SttProvider = r.GetString(r.GetOrdinal("stt_provider")),
        ExternalJobsJson = r.GetString(r.GetOrdinal("external_jobs_json")),
        AudioTracksJson = r.GetString(r.GetOrdinal("audio_tracks_json")),
        PlaybackAudioPath = r.IsDBNull(r.GetOrdinal("playback_audio_path")) ? null : r.GetString(r.GetOrdinal("playback_audio_path")),
        DurationMs = r.GetInt64(r.GetOrdinal("duration_ms")),
        GlossaryJson = r.GetString(r.GetOrdinal("glossary_json")),
        AudioSettingsJson = r.GetString(r.GetOrdinal("audio_settings_json")),
        RetryCount = r.GetInt32(r.GetOrdinal("retry_count")),
        ErrorMessage = r.IsDBNull(r.GetOrdinal("error_message")) ? null : r.GetString(r.GetOrdinal("error_message")),
        IsMeetingDateVerified = TryGetInt32(r, "is_meeting_date_verified") == 1,
        ActiveTranscriptRunId = TryGetNullableString(r, "active_transcript_run_id"),
        CreatedAt = DateTimeOffset.Parse(r.GetString(r.GetOrdinal("created_at"))),
        UpdatedAt = DateTimeOffset.Parse(r.GetString(r.GetOrdinal("updated_at")))
    };
}
