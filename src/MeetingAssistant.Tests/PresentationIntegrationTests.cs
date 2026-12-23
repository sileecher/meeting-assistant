using System.Diagnostics;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MeetingAssistant.Core;
using MeetingAssistant.Core.Config;
using MeetingAssistant.Core.Audio;
using MeetingAssistant.Core.Data;
using MeetingAssistant.Core.Models;
using MeetingAssistant.Core.Localization;
using MeetingAssistant.Core.Providers;
using MeetingAssistant.Wpf.ViewModels;
using MeetingAssistant.Wpf.Views;
using MeetingAssistant.Wpf.Presentation;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;

namespace MeetingAssistant.Tests;

[Collection("WpfSta")]
public class PresentationIntegrationTests
{
    [Fact]
    public void StoredMeetingsDriveNavigationReportsSearchTasksAndSpeakerEditsWithoutCredentials()
    {
        SharedWpfSta.Run(VerifyAsync, TimeSpan.FromSeconds(60));
    }

    [Fact]
    public void TranscriptReaderKeepsContextAndRequiresExplicitNameApproval()
    {
        SharedWpfSta.Run(async () =>
        {
            var settings = new AppSettings { DataDirectory = Path.Combine(Path.GetTempPath(), "reader-" + Guid.NewGuid().ToString("N")) };
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddMeetingAssistantCore(settings);
            services.AddSingleton<ISecretStore>(new EmptySecrets());
            services.AddSingleton<MainViewModel>();
            await using var provider = services.BuildServiceProvider();
            var repo = provider.GetRequiredService<IMeetingRepository>();
            await repo.InitializeAsync();
            var meeting = new MeetingRecord { Title = "Proje toplantısı", Status = MeetingStatus.Completed, TranscriptSource = TranscriptSourceMode.AsyncRefined };
            await repo.UpsertMeetingAsync(meeting);
            var speakers = new[] { "1. katılımcı", "2. katılımcı" }.Select((n, i) => new SpeakerRecord
                { MeetingId = meeting.Id, DisplayName = n, RawLabel = (i + 1).ToString(), TotalDurationMs = 14000, SegmentCount = 3 }).ToArray();
            string[] lines = ["Merhaba, ben Ece. Bugün demo tarihini netleştirelim.", "Can we move the sample review to Friday?",
                "Yes, Friday, after lunch works for me.", "I’ll send the invitation for FRIDAY.", "Sunuma Ahmet’i de davet edelim.", "Tamam, davetiyeyi ben gönderirim."];
            var rows = lines.Select((t, i) => new TranscriptSegment
            {
                MeetingId = meeting.Id, SpeakerId = speakers[i % 2].Id, SourceMode = TranscriptSourceMode.AsyncRefined,
                Text = t, StartMs = i * 5000 + 1000, EndMs = i * 5000 + 5000, SeqNo = i + 1
            }).ToArray();
            await repo.ReplaceSpeakersAndSegmentsAsync(meeting.Id, TranscriptSourceMode.AsyncRefined, speakers, rows);
            var stored = await repo.GetTranscriptAsync(meeting.Id);
            var fingerprint = provider.GetRequiredService<MeetingAssistant.Core.Pipeline.ReportValidator>()
                .ComputeInputFingerprint(ReportGenerationRequest.FromTranscript(meeting, stored.Speakers, stored.Segments));
            var report = new BilingualMeetingReport
            {
                SpeakerNameSuggestions = [new(stored.Segments.First().Id, "Ece", "Merhaba, ben Ece.")]
            };
            var export = new MeetingAssistant.Core.Export.ReportExporter().BuildJson(meeting, report, stored.Speakers, stored.Segments);
            Assert.DoesNotContain("speaker_name_suggestions", export);
            Assert.Single(report.SpeakerNameSuggestions);
            await repo.SaveReportAsync(new() { MeetingId = meeting.Id, Version = 1, InputFingerprint = fingerprint, ReportJson = JsonSerializer.Serialize(report) });
            var vm = provider.GetRequiredService<MainViewModel>();
            await vm.InitializeAsync();
            await WaitForAsync(() => !vm.IsDetailLoading && vm.HasReport);
            var window = new MainWindow(vm) { WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -10000, Top = -10000, ShowActivated = false, ShowInTaskbar = false };
            var culture = AppText.Language;
            try
            {
                LocalizationService.Instance.Apply("tr-TR");
                vm.UseDarkTheme = true;
                window.Show();
                vm.CurrentPage = "Detail";
                vm.DetailTabIndex = 0;
                vm.TranscriptSearchQuery = "friday";
                var reader = (TranscriptReader)window.FindName("TranscriptList");
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                Assert.Equal(3, reader.MatchCount);
                Assert.Equal(6, reader.Document.Blocks.Count);
                Assert.Equal(3, vm.Captions.Count);
                Assert.Equal(1, reader.CurrentMatch);
                reader.Move(-1);
                Assert.Equal(3, reader.CurrentMatch);
                reader.Move(1);
                Assert.Equal(1, reader.CurrentMatch);
                Assert.True(reader.IsSelectionEnabled);
                var documentText = new System.Windows.Documents.TextRange(reader.Document.ContentStart, reader.Document.ContentEnd).Text;
                Assert.Contains("1. katılımcı:", documentText);
                Assert.All(lines, text => Assert.Contains(text, documentText));
                Assert.True(reader.ActualHeight > 200);
                Capture(window, "reader-dark");
                var proposal = Assert.Single(vm.NameSuggestions);
                Assert.Equal("1. katılımcı", vm.TranscriptRows[0].SpeakerName);
                vm.TranscriptSpeakerFilter = vm.ActiveSpeakers.Single(s => s.DisplayName == "2. katılımcı");
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                Assert.Equal(2, reader.MatchCount);
                Assert.Equal(3, reader.Document.Blocks.Count);
                vm.TranscriptSpeakerFilter = null;
                await vm.AcceptNameCommand.ExecuteAsync(proposal);
                Assert.Empty(vm.NameSuggestions);
                Assert.Equal(3, vm.TranscriptRows.Count(r => r.SpeakerName == "Ece"));
                Assert.Equal(lines, vm.TranscriptRows.Select(r => r.OriginalText));
                vm.TranscriptSearchQuery = "";
                vm.UseDarkTheme = false;
                LocalizationService.Instance.Apply("en-US");
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                Capture(window, "reader-light");
                Assert.Equal(0, reader.MatchCount);
                vm.TranscriptSearchQuery = "nomatch";
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                Assert.Equal(0, reader.MatchCount);
                Assert.Equal(6, reader.Document.Blocks.Count);
                var editor = new TranscriptEditor(vm, vm.TranscriptRows.First()) { WindowStartupLocation = WindowStartupLocation.Manual,
                    Left = -10000, Top = -10000, ShowActivated = false, ShowInTaskbar = false };
                try
                {
                    editor.Show();
                    await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                    Capture(editor, "reader-editor");
                    ((ComboBox)editor.FindName("SelectedManualSpeaker")).SelectedIndex = 0;
                    Assert.Equal("2. katılımcı", ((TextBox)editor.FindName("ManualSpeakerName")).Text);
                }
                finally { editor.Close(); }
            }
            finally
            {
                window.Close();
                vm.UseDarkTheme = false;
                LocalizationService.Instance.Apply(culture);
                await provider.DisposeAsync();
                Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
                if (Directory.Exists(settings.DataDirectory)) Directory.Delete(settings.DataDirectory, recursive: true);
            }
        }, TimeSpan.FromSeconds(40));
    }

    private static async Task VerifyAsync()
    {
        var settings = new AppSettings { DataDirectory = Path.Combine(Path.GetTempPath(), "ma-ui-" + Guid.NewGuid().ToString("N")) };
        var services = new ServiceCollection();
        services.AddLogging(b => b.AddDebug());
        services.AddMeetingAssistantCore(settings);
        var providers = new NoNetworkProviders();
        var capture = new EmptyCaptureFixture();
        services.AddSingleton(sp => new WasapiDualCaptureEngine(settings, sp.GetRequiredService<AppProcessEnumerator>(), null,
            sp.GetRequiredService<ILogger<WasapiDualCaptureEngine>>(), (_, _) => capture));
        services.AddSingleton<ISecretStore>(new EmptySecrets());
        services.AddSingleton<IReportProvider>(providers);
        services.AddSingleton<IAsyncSttProvider>(providers);
        services.AddSingleton<MainViewModel>();
        await using var provider = services.BuildServiceProvider();
        var repo = provider.GetRequiredService<IMeetingRepository>();
        await repo.InitializeAsync();
        var meeting = new MeetingRecord { Title = "Tasarım değerlendirmesi", Status = MeetingStatus.Completed, TranscriptSource = TranscriptSourceMode.AsyncRefined };
        await repo.UpsertMeetingAsync(meeting);
        var speaker = new SpeakerRecord { MeetingId = meeting.Id, DisplayName = "Katılımcı", RawLabel = "1", TotalDurationMs = 8000, SegmentCount = 1 };
        var segment = new TranscriptSegment { MeetingId = meeting.Id, SpeakerId = speaker.Id, SourceMode = TranscriptSourceMode.AsyncRefined, Text = "Tasarımı yarın inceleyeceğim.", StartMs = 1000, EndMs = 9000 };
        await repo.ReplaceSpeakersAndSegmentsAsync(meeting.Id, TranscriptSourceMode.AsyncRefined, new[] { speaker }, new[] { segment });
        var storedSegments = await repo.GetSegmentsAsync(meeting.Id);
        var id = Assert.Single(storedSegments).Id;
        var report = new BilingualMeetingReport
        {
            ExecutiveSummary = new() { Tr = "Tasarım incelenecek.", En = "The design will be reviewed." },
            ActionItems = new() { new() { Task = new() { Tr = "Tasarımı incele", En = "Review design" }, Evidence = new() { new(id, segment.Text) } } }
        };
        await repo.SaveReportAsync(new() { MeetingId = meeting.Id, ReportJson = JsonSerializer.Serialize(report) });
        var listener = new BindingListener();
        PresentationTraceSources.DataBindingSource.Listeners.Add(listener);
        PresentationTraceSources.DataBindingSource.Switch.Level = SourceLevels.Error;
        MainWindow? window = null;
        try
        {
            var vm = provider.GetRequiredService<MainViewModel>();
            await vm.InitializeAsync();
            await WaitForAsync(() => !vm.IsDetailLoading && vm.HasReport);
            vm.CandidateApps.Clear();
            vm.SelectedApp = null;
            vm.SelectedCaptureMode = CaptureMode.MicOnly;
            window = new MainWindow(vm);
            window.ShowActivated = false;
            window.ShowInTaskbar = false;
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.Left = -10000;
            window.Top = -10000;
            window.Show();
            Assert.Equal(1, vm.TotalMeetingCount);
            Assert.Equal(1, vm.CompletedReportCount);
            Assert.Equal(1, vm.ActionItemCount);
            var heading=(System.Windows.Controls.TextBlock)window.FindName("SelectedMeetingHeading");
            var initialSelection=vm.SelectedMeeting;
            vm.SelectedMeeting=null;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Assert.Equal(AppText.Get("Message162"),heading.Text);
            vm.SelectedMeeting=initialSelection;
            await WaitForAsync(()=>!vm.IsDetailLoading&&vm.HasReport);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Assert.Equal(initialSelection!.Title,heading.Text);
            var historyRadio = VisualChildren(window).OfType<System.Windows.Controls.RadioButton>()
                .Single(r => System.Windows.Automation.AutomationProperties.GetAutomationId(r) == "NavigateCommand3");
            var peer = System.Windows.Automation.Peers.UIElementAutomationPeer.CreatePeerForElement(historyRadio)!;
            ((System.Windows.Automation.Provider.ISelectionItemProvider)peer.GetPattern(System.Windows.Automation.Peers.PatternInterface.SelectionItem)).Select();
            Assert.Equal("History", vm.CurrentPage);
            await vm.RunOrRefreshAnalysisCommand.ExecuteAsync(null);
            Assert.Contains("OpenAI", vm.WarningBanner);
            Assert.True(vm.CanAnalyze);
            vm.WarningBanner = null;
            foreach (var page in new[] { "Home", "New", "History", "Tasks", "Settings", "Detail" })
            {
                vm.NavigateCommand.Execute(page);
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                Assert.Equal(page, vm.CurrentPage);
                Capture(window, "fixture-" + page.ToLowerInvariant());
            }
            var lightBackground = window.Background;
            var themeToggle = (CheckBox)window.FindName("DarkThemeToggle");
            await VerifyDarkThemeAsync(window, vm, settings, themeToggle);
            vm.MeetingTitle = " ";
            await vm.StartCaptureCommand.ExecuteAsync(null);
            Assert.False(vm.IsRecording);
            Assert.Contains("başlığını", vm.WarningBanner);
            vm.MeetingTitle = "Toplantı doğrulaması";
            vm.WarningBanner = null;
            vm.SelectedCaptureMode = CaptureMode.LoopbackOnly;
            await vm.StartCaptureCommand.ExecuteAsync(null);
            Assert.False(vm.IsRecording);
            Assert.NotNull(vm.WarningBanner);
            vm.SelectedCaptureMode = CaptureMode.MicOnly;
            vm.WarningBanner = null;
            vm.IsRecording = true;
            vm.NavigateCommand.Execute("Home");
            Assert.True(vm.IsRecording);
            vm.NavigateCommand.Execute("New");
            Assert.Equal("Active", vm.CurrentPage);
            Assert.False(vm.CanSetup);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Capture(window, "fixture-active-no-device");
            var inputTitle = vm.MeetingTitle;
            var speechLanguage = settings.PreferredLanguage;
            var segmentText = Assert.Single(vm.Captions).OriginalText;
            var speakerInput = Assert.Single(vm.ActiveSpeakers);
            speakerInput.DisplayName = "Unsaved speaker name";
            vm.HistoryStatus = vm.SelectedMeeting!.Status.ToString();
            var historyFilter = vm.HistoryStatus;
            vm.TaskAssignee = "Unspecified";
            vm.ApplicationLanguage = "en-US";
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Assert.True(vm.IsRecording);
            Assert.Equal("Active", vm.CurrentPage);
            Assert.Equal(inputTitle, vm.MeetingTitle);
            Assert.Equal("Unsaved speaker name", speakerInput.DisplayName);
            Assert.Equal(segmentText, Assert.Single(vm.Captions).OriginalText);
            Assert.Equal(speechLanguage, settings.PreferredLanguage);
            Assert.Equal(0, vm.ReportLanguageIndex);
            Assert.Equal(historyFilter, vm.HistoryStatus);
            Assert.Equal("Unspecified", vm.TaskAssignee);
            Assert.False(vm.TasksView.IsEmpty);
            Assert.Equal("Home", Application.Current.FindResource("UiAnaSayfa"));
            Assert.Equal("Dark theme", themeToggle.Content);
            Assert.True(themeToggle.IsChecked);
            Assert.Equal("Toplantı Özeti", vm.ReportSections[0].Title);
            Assert.Equal("en-US", JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(settings.SettingsJsonPath))!.ApplicationLanguage);
            vm.MeetingTitle = "";
            vm.IsRecording = false;
            await vm.StartCaptureCommand.ExecuteAsync(null);
            Assert.Equal("Enter a meeting title.", vm.WarningBanner);
            vm.MeetingTitle = inputTitle;
            vm.WarningBanner = null;
            vm.StatusText = AppText.Get("Message075");
            foreach (var page in new[] { "Home", "New", "History", "Tasks", "Settings", "Detail" })
            {
                vm.CurrentPage = page;
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                Capture(window, "english-" + page.ToLowerInvariant());
            }
            foreach (var language in new[] { "en-US", "tr-TR" })
            {
                vm.ApplicationLanguage = language;
                var settingsWindow = new SettingsWindow(settings, new EmptySecrets(), provider.GetRequiredService<MeetingAssistant.Core.Audio.AudioDeviceWatcher>(), provider.GetRequiredService<LocalModelManager>())
                    { ShowActivated = false, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -10000, Top = -10000 };
                settingsWindow.Show();
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                Assert.Same(window.Background, settingsWindow.Background);
                Capture(settingsWindow, language + "-settings-dialog");
                var microphone = (System.Windows.Controls.ComboBox)settingsWindow.FindName("MicComboBox");
                if (microphone.SelectedItem is MeetingAssistant.Core.Audio.AudioInputDeviceInfo selectedMicrophone)
                    Assert.Contains(selectedMicrophone.Label, VisualTexts(settingsWindow));
                Assert.DoesNotContain(VisualTexts(settingsWindow), text => text.StartsWith("AudioInputDeviceInfo {", StringComparison.Ordinal));
                settingsWindow.Close();
                var confirmation = new ConfirmationDialog(AppText.Format("Message130", "Deniz", "Özgür"), AppText.Get("Message131"), true)
                    { ShowActivated = false, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -10000, Top = -10000 };
                confirmation.Show();
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                Assert.Same(window.Background, confirmation.Background);
                Capture(confirmation, language + "-confirmation");
                confirmation.Close();
            }
            vm.ApplicationLanguage = "tr-TR";
            themeToggle.SetCurrentValue(CheckBox.IsCheckedProperty, false);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Assert.Same(lightBackground, window.Background);
            Assert.False(AppSettings.LoadOrDefault(settings.SettingsJsonPath).UseDarkTheme);
            using (File.Open(settings.SettingsJsonPath, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                themeToggle.SetCurrentValue(CheckBox.IsCheckedProperty, true);
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                Assert.False(vm.UseDarkTheme);
                Assert.False(themeToggle.IsChecked);
                Assert.Same(lightBackground, window.Background);
                Assert.Contains("Tema tercihi", vm.WarningBanner);
                vm.WarningBanner = null;
            }
            Assert.Equal("Ana Sayfa", Application.Current.FindResource("UiAnaSayfa"));
            vm.ApplicationLanguage = "unsupported";
            Assert.Equal("tr-TR", vm.ApplicationLanguage);
            Assert.Equal(0, providers.ReportCalls);
            Assert.Equal(0, providers.TranscriptionCalls);
            Assert.Equal(0, providers.LiveCalls);
            var badPath = Path.Combine(settings.DataDirectory, "not-a-directory");
            File.WriteAllText(badPath, "isolated fixture");
            var invalidSettings = new AppSettings { DataDirectory = badPath, ApplicationLanguage = "tr-TR" };
            Assert.False(LocalizationService.Instance.SaveAndApply(invalidSettings, "en-US", out var saveError));
            Assert.False(string.IsNullOrWhiteSpace(saveError));
            Assert.Equal("tr-TR", invalidSettings.ApplicationLanguage);
            Assert.Equal("tr-TR", AppText.Language);
            Assert.NotNull(window.Icon);
            var converter = new UiValueConverter();
            Assert.Equal(new DateOnly(2026, 12, 5).ToString("d", System.Globalization.CultureInfo.GetCultureInfo("tr-TR")),
                converter.Convert(new DateOnly(2026, 12, 5), typeof(string), "Date", System.Globalization.CultureInfo.InvariantCulture));
            Assert.Equal("Katılımcı", Assert.Single((await repo.GetTranscriptAsync(meeting.Id)).Speakers).DisplayName);
            vm.IsRecording = false;
            vm.TranscriptSearchQuery = "olmayan";
            Assert.Empty(vm.Captions);
            vm.TranscriptSearchQuery = "tasarımı";
            Assert.Single(vm.Captions);
            vm.HistorySearch = "olmayan";
            Assert.True(vm.HistoryView.IsEmpty);
            vm.HistorySearch = "tasarım";
            Assert.False(vm.HistoryView.IsEmpty);
            vm.TaskSearch = "olmayan";
            Assert.True(vm.TasksView.IsEmpty);
            vm.TaskSearch = "incele";
            Assert.False(vm.TasksView.IsEmpty);
            var task = Assert.Single(vm.TasksView.Cast<SavedTask>());
            Assert.Equal("Belirtilmedi", task.Row.Assignee);
            Assert.Equal("Belirtilmedi", task.Row.DueDate);
            vm.ReportLanguageIndex = 1;
            Assert.Equal("The design will be reviewed.", vm.ReportSections[0].Rows[0].Text);
            vm.ReportLanguageIndex = 0;
            Assert.Equal("Tasarım incelenecek.", vm.ReportSections[0].Rows[0].Text);
            Assert.Equal("Meeting summary", vm.EnglishReportSections[0].Title);
            Assert.Equal("Toplantı Özeti", vm.TurkishReportSections[0].Title);
            Assert.Single((await repo.GetLatestReportAsync(meeting.Id))!.ReportJson.Split("\"executive_summary\":").Skip(1));
            vm.OpenEvidenceCommand.Execute(new EvidenceCitation(id, segment.Text));
            Assert.Equal(0, vm.DetailTabIndex);
            var sp = Assert.Single(vm.ActiveSpeakers);
            vm.TranscriptSpeakerFilter = sp;
            Assert.Single(vm.Captions);
            vm.TranscriptSpeakerFilter = new SpeakerItemViewModel(new SpeakerRecord { Id = "absent-filter", DisplayName = sp.DisplayName });
            Assert.Empty(vm.Captions);
            vm.ClearTranscriptSpeakerFilterCommand.Execute(null);
            Assert.Single(vm.Captions);
            Assert.Equal(segment.Text, Assert.Single((await repo.GetTranscriptAsync(meeting.Id)).Segments).Text);
            sp.DisplayName = "Deniz";
            await vm.SaveSpeakerNameCommand.ExecuteAsync(sp);
            Assert.Equal("Deniz", Assert.Single(await repo.GetSpeakersAsync(meeting.Id)).DisplayName);
            await vm.ToggleSpeakerInReportCommand.ExecuteAsync(Assert.Single(vm.ActiveSpeakers));
            Assert.Single(vm.FilteredSpeakers);
            await vm.ToggleSpeakerInReportCommand.ExecuteAsync(Assert.Single(vm.FilteredSpeakers));
            Assert.Single(vm.ActiveSpeakers);

            // Verify manual per-segment speaker attribution via ViewModel without external calls.
            var preAssignTx = await repo.GetTranscriptAsync(meeting.Id);
            var preAssignFp = provider.GetRequiredService<MeetingAssistant.Core.Pipeline.ReportValidator>()
                .ComputeInputFingerprint(ReportGenerationRequest.FromTranscript(meeting, preAssignTx.Speakers, preAssignTx.Segments));
            await repo.SaveReportAsync(new() { MeetingId = meeting.Id, Version = 2, InputFingerprint = preAssignFp, ReportJson = JsonSerializer.Serialize(report) });
            vm.OpenMeetingCommand.Execute(meeting);
            await WaitForAsync(() => !vm.IsDetailLoading && vm.HasReport && !vm.IsReportStale);
            vm.WarningBanner = null;
            vm.ManualSpeakerName = "   ";
            await vm.AssignSegmentSpeakerCommand.ExecuteAsync(Assert.Single(vm.Captions));
            Assert.NotNull(vm.WarningBanner);
            Assert.False(vm.IsReportStale);
            vm.WarningBanner = null;
            vm.ManualSpeakerName = "Selin";
            await vm.AssignSegmentSpeakerCommand.ExecuteAsync(Assert.Single(vm.Captions));
            Assert.Equal("Selin", Assert.Single(vm.Captions).SpeakerName);
            Assert.Equal(id, Assert.Single(vm.Captions).SegmentId);
            Assert.Equal(segment.Text, Assert.Single(vm.Captions).OriginalText);
            Assert.True(vm.IsReportStale);
            Assert.True(vm.HasReport);
            vm.SelectedManualSpeaker = Assert.Single(vm.ActiveSpeakers);
            Assert.Equal("Selin", vm.ManualSpeakerName);

            // Verify SettingsWindow persists OpenAI key and blank input preserves existing key.
            var trackingSecrets = new TrackingSecrets();
            var saveSettingsWindow = new SettingsWindow(settings, trackingSecrets, provider.GetRequiredService<MeetingAssistant.Core.Audio.AudioDeviceWatcher>(), provider.GetRequiredService<LocalModelManager>())
                { ShowActivated = false, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -10000, Top = -10000 };
            saveSettingsWindow.Show();
            ((System.Windows.Controls.PasswordBox)saveSettingsWindow.FindName("OpenAiKeyBox")).Password = "  synthetic-ui-key  ";
            typeof(SettingsWindow).GetMethod("OnSaveClick", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .Invoke(saveSettingsWindow, new object[] { saveSettingsWindow, new RoutedEventArgs() });
            Assert.Equal("synthetic-ui-key", trackingSecrets.Current.OpenAiApiKey);

            var preserveSettingsWindow = new SettingsWindow(settings, trackingSecrets, provider.GetRequiredService<MeetingAssistant.Core.Audio.AudioDeviceWatcher>(), provider.GetRequiredService<LocalModelManager>())
                { ShowActivated = false, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -10000, Top = -10000 };
            preserveSettingsWindow.Show();
            typeof(SettingsWindow).GetMethod("OnSaveClick", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .Invoke(preserveSettingsWindow, new object[] { preserveSettingsWindow, new RoutedEventArgs() });
            Assert.Equal("synthetic-ui-key", trackingSecrets.Current.OpenAiApiKey);

            // Phase 3: Verify SettingsWindow saves and clears Soniox Async API key independently of OpenAI.
            var sonioxStore = new DpapiSonioxSecretStore(settings);
            var sonioxSaveWindow = new SettingsWindow(settings, trackingSecrets, provider.GetRequiredService<MeetingAssistant.Core.Audio.AudioDeviceWatcher>(), provider.GetRequiredService<LocalModelManager>(), null, sonioxStore)
                { ShowActivated = false, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -10000, Top = -10000 };
            sonioxSaveWindow.Show();
            Assert.False(((System.Windows.Controls.CheckBox)sonioxSaveWindow.FindName("VoiceProfilesCheck")).IsChecked);
            ((System.Windows.Controls.PasswordBox)sonioxSaveWindow.FindName("SonioxKeyBox")).Password = "  synthetic-soniox-ui-key  ";
            typeof(SettingsWindow).GetMethod("OnSaveClick", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .Invoke(sonioxSaveWindow, new object[] { sonioxSaveWindow, new RoutedEventArgs() });
            Assert.Equal("synthetic-soniox-ui-key", sonioxStore.LoadSonioxAsyncApiKey());
            Assert.Equal("synthetic-ui-key", trackingSecrets.Current.OpenAiApiKey);

            var sonioxClearWindow = new SettingsWindow(settings, trackingSecrets, provider.GetRequiredService<MeetingAssistant.Core.Audio.AudioDeviceWatcher>(), provider.GetRequiredService<LocalModelManager>(), null, sonioxStore)
                { ShowActivated = false, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -10000, Top = -10000 };
            sonioxClearWindow.Show();
            typeof(SettingsWindow).GetMethod("OnClearSonioxKey", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .Invoke(sonioxClearWindow, new object[] { sonioxClearWindow, new RoutedEventArgs() });
            typeof(SettingsWindow).GetMethod("OnSaveClick", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .Invoke(sonioxClearWindow, new object[] { sonioxClearWindow, new RoutedEventArgs() });
            Assert.Null(sonioxStore.LoadSonioxAsyncApiKey());
            Assert.Equal("synthetic-ui-key", trackingSecrets.Current.OpenAiApiKey);

            // Phase 1: Verify MainViewModel isolates job progress per selected meeting (no cross-meeting mixing).
            var progressHandler = typeof(MainViewModel).GetMethod("OnJobProgressChanged", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
            var currentMeetingId = vm.SelectedMeeting!.Id;
            progressHandler.Invoke(vm, new object[] { provider.GetRequiredService<MeetingAssistant.Core.Pipeline.JobOrchestrator>(),
                new MeetingAssistant.Core.Pipeline.JobProgressEvent(currentMeetingId, MeetingStatus.Transcribing, "Selected 42%", "run-a", JobOperationKind.LocalTranscribe, JobProgressStage.Transcribing, 42) });
            Assert.Equal("Selected 42%", vm.ProcessingMessage);
            Assert.Equal(42, vm.ProcessingProgressPercent);
            Assert.False(vm.IsProcessingIndeterminate);

            progressHandler.Invoke(vm, new object[] { provider.GetRequiredService<MeetingAssistant.Core.Pipeline.JobOrchestrator>(),
                new MeetingAssistant.Core.Pipeline.JobProgressEvent("other-meeting-id", MeetingStatus.Transcribing, "Other 99%", "run-b", JobOperationKind.SonioxAsyncTranscribe, JobProgressStage.RemoteProcessing, null) });
            Assert.Equal("Selected 42%", vm.ProcessingMessage);
            Assert.Equal(42, vm.ProcessingProgressPercent);
            Assert.False(vm.IsProcessingIndeterminate);
            vm.CurrentPage = "Detail";
            foreach (var tab in new[] { 0, 1, 2, 3 })
            {
                vm.DetailTabIndex = tab;
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                Capture(window, "fixture-detail-tab-" + tab);
            }
            foreach (var size in new[] { (1024d, 768d), (1280d, 720d), (1366d, 768d), (1920d, 1080d) })
            {
                window.Width = size.Item1; window.Height = size.Item2;
                window.UpdateLayout();
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                foreach (var page in new[] { "Home", "New", "History", "Tasks", "Settings", "Detail" })
                {
                    vm.CurrentPage = page;
                    window.UpdateLayout();
                    await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                    if (size.Item1 == 1024)
                        foreach (var scale in new[] { 1d, 1.25, 1.5 }) Capture(window, $"fixture-{page.ToLowerInvariant()}-1024-{scale * 100:F0}", scale);
                }
            }
            Assert.Empty(listener.Errors);
            Assert.Equal(0, providers.ReportCalls);
            Assert.Equal(0, providers.TranscriptionCalls);
            Assert.Equal(0, providers.LiveCalls);
            var mergeMeeting = new MeetingRecord { Title = "Birleştirme testi", TranscriptSource = TranscriptSourceMode.AsyncRefined, Status = MeetingStatus.TranscriptReady };
            await repo.UpsertMeetingAsync(mergeMeeting);
            var target = new SpeakerRecord { MeetingId = mergeMeeting.Id, DisplayName = "Hedef", RawLabel = "1" };
            var source = new SpeakerRecord { MeetingId = mergeMeeting.Id, DisplayName = "Kaynak", RawLabel = "2" };
            await repo.ReplaceSpeakersAndSegmentsAsync(mergeMeeting.Id, TranscriptSourceMode.AsyncRefined, new[] { target, source },
                new[] { new TranscriptSegment { MeetingId = mergeMeeting.Id, SpeakerId = target.Id, Text = "İlk satır", SourceMode = TranscriptSourceMode.AsyncRefined, EndMs = 1000 },
                    new TranscriptSegment { MeetingId = mergeMeeting.Id, SpeakerId = source.Id, Text = "İkinci satır", SourceMode = TranscriptSourceMode.AsyncRefined, StartMs = 1000, EndMs = 2000 } });
            var beforeMerge = await repo.GetSegmentsAsync(mergeMeeting.Id);
            await repo.MergeSpeakerAsync(source.Id, target.Id);
            var merged = await repo.GetTranscriptAsync(mergeMeeting.Id);
            Assert.Single(merged.Speakers);
            Assert.Equal(beforeMerge.Select(s => s.Id), merged.Segments.Select(s => s.Id));
            Assert.All(merged.Segments, s => Assert.Equal(target.Id, s.SpeakerId));

            // Exercise the actual ViewModel/engine lifecycle with no physical audio device.
            vm.SelectedCaptureMode = CaptureMode.MicOnly;
            vm.LiveTranslationEnabled = false;
            vm.MeetingTitle = "Empty capture fixture";
            Assert.True(vm.StartCaptureCommand.CanExecute(null));
            await vm.StartCaptureCommand.ExecuteAsync(null);
            Assert.True(vm.IsRecording);
            Assert.False(vm.StartCaptureCommand.CanExecute(null));
            vm.NavigateCommand.Execute("Home");
            vm.ApplicationLanguage = "en-US";
            Assert.True(vm.IsRecording);
            vm.NavigateCommand.Execute("New");
            Assert.Equal("Active", vm.CurrentPage);
            await vm.StopCaptureCommand.ExecuteAsync(null);
            Assert.False(vm.IsRecording);
            Assert.False(vm.HasRecordingSession);
            Assert.True(vm.StartCaptureCommand.CanExecute(null));
            var emptyRecording = Assert.Single(await repo.ListMeetingsAsync(), m => m.Title == "Empty capture fixture");
            Assert.Equal(MeetingStatus.Failed, emptyRecording.Status);
            Assert.Equal(AppText.Get("Recording.InvalidAudio"), emptyRecording.ErrorMessage);
            Assert.Equal(0, providers.ReportCalls);
            Assert.Equal(0, providers.TranscriptionCalls);
            Assert.Equal(0, providers.LiveCalls);
            Assert.Equal(1, capture.Disposals);
        }
        finally
        {
            window?.Close();
            PresentationTraceSources.DataBindingSource.Listeners.Remove(listener);
            await provider.DisposeAsync();
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (Directory.Exists(settings.DataDirectory)) Directory.Delete(settings.DataDirectory, recursive: true);
        }
    }

    private static async Task VerifyDarkThemeAsync(MainWindow window, MainViewModel vm, AppSettings settings, CheckBox toggle)
    {
        var lightBackground = window.Background;
        vm.NavigateCommand.Execute("Settings");
        Assert.False(toggle.IsChecked);
        Assert.Equal("Koyu tema", toggle.Content);
        toggle.SetCurrentValue(CheckBox.IsCheckedProperty, true);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Assert.True(vm.UseDarkTheme);
        Assert.True(AppSettings.LoadOrDefault(settings.SettingsJsonPath).UseDarkTheme);
        Assert.NotSame(lightBackground, window.Background);
        Assert.Same(window.FindResource("BgPrimary"), window.Background);
        Assert.Equal("Settings", vm.CurrentPage);

        // The Fluent ToggleButton style can shrink the ComboBox hit area to its arrow.
        var languagePicker = VisualChildren(window).OfType<ComboBox>()
            .Single(c => System.Windows.Automation.AutomationProperties.GetAutomationId(c) == "ApplicationLanguage");
        var dropDownButton = VisualChildren(languagePicker).OfType<System.Windows.Controls.Primitives.ToggleButton>().Single();
        Assert.True(languagePicker.ActualWidth > 0);
        Assert.Equal(languagePicker.ActualWidth, dropDownButton.ActualWidth, 1);
        Capture(window, "dark-settings");

        vm.NavigateCommand.Execute("History");
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        var history = VisualChildren(window).OfType<ListBox>().Single(list => list.IsVisible);
        history.SelectedIndex = 0;
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Capture(window, "dark-history");
        vm.NavigateCommand.Execute("Detail");
        vm.DetailTabIndex = 2;
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Capture(window, "dark-report");
        var taskGrid = VisualChildren(window).OfType<DataGrid>().Single(grid => grid.IsVisible);
        taskGrid.BringIntoView();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Capture(window, "dark-report-tasks");
        vm.DetailTabIndex = 0;
    }

    private static async Task WaitForAsync(Func<bool> predicate)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (!predicate()) await Task.Delay(20, timeout.Token);
    }
    private static void Capture(Window window, string name, double scale = 1)
    {
        var directory = Environment.GetEnvironmentVariable("MEETING_ASSISTANT_UI_ARTIFACTS");
        if (string.IsNullOrWhiteSpace(directory)) return;
        Directory.CreateDirectory(directory);
        window.UpdateLayout();
        var content = (FrameworkElement)window.Content;
        var width = content.ActualWidth + content.Margin.Left + content.Margin.Right;
        var height = content.ActualHeight + content.Margin.Top + content.Margin.Bottom;
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(width * scale), (int)Math.Ceiling(height * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        var background = new DrawingVisual();
        using (var context = background.RenderOpen())
            context.DrawRectangle(window.Background, null, new Rect(0, 0, width, height));
        bitmap.Render(background);
        bitmap.Render(content);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(Path.Combine(directory, name + ".png"));
        encoder.Save(stream);
    }
    private static IEnumerable<string> VisualTexts(DependencyObject root)
    {
        if (root is System.Windows.Controls.TextBlock text) yield return text.Text;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            foreach (var value in VisualTexts(VisualTreeHelper.GetChild(root, i))) yield return value;
    }
    private static IEnumerable<DependencyObject> VisualChildren(DependencyObject root)
    {
        for (int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
        {
            var child=VisualTreeHelper.GetChild(root,i);yield return child;
            foreach(var descendant in VisualChildren(child))yield return descendant;
        }
    }
    private sealed class BindingListener : TraceListener
    {
        public List<string> Errors { get; } = new();
        public override void Write(string? message) { if (message is not null) Errors.Add(message); }
        public override void WriteLine(string? message) { if (message is not null) Errors.Add(message); }
    }
    internal sealed class OffscreenApplication : Application
    {
        public OffscreenApplication()
        {
            foreach (var source in new[] { "Assets/Branding/Logo.xaml", "Resources/Colors.xaml", "Resources/Typography.xaml", "Resources/Buttons.xaml", "Resources/Inputs.xaml", "Resources/Cards.xaml", "Resources/Tables.xaml", "Resources/Navigation.xaml", "Resources/States.xaml" })
                Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/MeetingAssistant;component/" + source, UriKind.Relative) });
            Resources["Ui"] = new UiValueConverter();
        }
        // Application schedules Startup even when Dispatcher.Run is used without App.Run.
        // Never create production services, recover jobs or open an activating window in tests.
        protected override void OnStartup(StartupEventArgs e) { }
    }
    private sealed class EmptyCaptureFixture : IAudioTrackCapturer
    {
        public int Disposals;
        public AudioChannelKind Channel => AudioChannelKind.Single;
        public bool IsCapturing { get; private set; }
        public event EventHandler<AudioChunk>? ChunkCaptured { add { } remove { } }
        public event EventHandler<Exception>? CaptureFaulted { add { } remove { } }
        public Task StartAsync(long start, CancellationToken ct = default) { IsCapturing = true; return Task.CompletedTask; }
        public Task StopAsync() { IsCapturing = false; return Task.CompletedTask; }
        public ValueTask DisposeAsync() { Disposals++; IsCapturing = false; return ValueTask.CompletedTask; }
    }

    private sealed class EmptySecrets : ISecretStore
    {
        public ApiSecrets Load() => new(null);
        public void Save(ApiSecrets value) { }
    }
    private sealed class TrackingSecrets : ISecretStore
    {
        public ApiSecrets Current { get; private set; } = new(null);
        public ApiSecrets Load() => Current;
        public void Save(ApiSecrets value) => Current = value;
    }
    private sealed class NoNetworkProviders : IReportProvider, IAsyncSttProvider
    {
        public string ModelName => "fixture-model";
        public string ProviderName => "fixture";
        public int ReportCalls;
        public int TranscriptionCalls;
        public int LiveCalls { get; } = 0;
        public Task<ReportGenerationResult> GenerateBilingualReportAsync(ReportGenerationRequest request, CancellationToken ct = default)
        { ReportCalls++; throw new InvalidOperationException("Unexpected report request."); }
        public Task<AsyncSttTranscriptResult> TranscribeAsync(string path, AsyncSttOptions options, IProgress<int>? progress = null, CancellationToken ct = default) { TranscriptionCalls++; throw new InvalidOperationException(); }
    }
}
