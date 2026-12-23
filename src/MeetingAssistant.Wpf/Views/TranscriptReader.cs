using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Threading;
using MeetingAssistant.Wpf.ViewModels;

namespace MeetingAssistant.Wpf.Views;

/// <summary>Selectable document shared by transcript and evidence. Search does not remove context.</summary>
public sealed class TranscriptReader : FlowDocumentScrollViewer
{
    public static readonly DependencyProperty RowsProperty = DependencyProperty.Register(
        nameof(Rows), typeof(IReadOnlyList<CaptionDisplayItem>), typeof(TranscriptReader),
        new PropertyMetadata(null, OnRowsChanged));
    public static readonly DependencyProperty QueryProperty = DependencyProperty.Register(
        nameof(Query), typeof(string), typeof(TranscriptReader),
        new PropertyMetadata("", (d, _) => ((TranscriptReader)d).ScheduleRender()));

    public IReadOnlyList<CaptionDisplayItem>? Rows
    {
        get => (IReadOnlyList<CaptionDisplayItem>?)GetValue(RowsProperty);
        set => SetValue(RowsProperty, value);
    }

    public string Query
    {
        get => (string)GetValue(QueryProperty);
        set => SetValue(QueryProperty, value);
    }

    public event EventHandler? ResultsChanged;
    private static readonly string[] Colors = ["AccentBlue", "AccentGreen", "AccentAmber", "AccentRed"];
    private readonly Dictionary<long, Paragraph> _paragraphs = [];
    private readonly List<Run> _matches = [];
    private bool _scheduled;
    private long? _target;
    private int _current;
    public int MatchCount => _matches.Count;
    public int CurrentMatch => _current + 1;

    public TranscriptReader()
    {
        IsToolBarVisible = false;
        IsSelectionEnabled = true;
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
        SetResourceReference(BackgroundProperty, "BgPanel");
        SetResourceReference(ForegroundProperty, "TextPrimary");
        Loaded += (_, _) => ScheduleRender();
    }

    private static void OnRowsChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var reader = (TranscriptReader)d;
        if (e.OldValue is INotifyCollectionChanged oldRows)
            CollectionChangedEventManager.RemoveHandler(oldRows, reader.OnChanged);
        if (e.NewValue is INotifyCollectionChanged newRows)
            CollectionChangedEventManager.AddHandler(newRows, reader.OnChanged);
        reader.ScheduleRender();
    }

    private void OnChanged(object? sender, NotifyCollectionChangedEventArgs e) => ScheduleRender();

    private void ScheduleRender()
    {
        if (_scheduled) return;
        _scheduled = true;
        Dispatcher.BeginInvoke(DispatcherPriority.DataBind, new Action(() =>
        {
            _scheduled = false;
            RenderRows();
        }));
    }

    private void RenderRows()
    {
        var doc = new FlowDocument { PagePadding = new Thickness(4, 8, 12, 8), FontSize = 17 };
        doc.SetResourceReference(FlowDocument.ForegroundProperty, "TextPrimary");
        doc.SetResourceReference(FlowDocument.FontFamilyProperty, "AppFont");
        _paragraphs.Clear();
        _matches.Clear();
        _current = -1;
        string term = Query?.Trim() ?? "";
        var palette = new Dictionary<string, string>();
        if (DataContext is MainViewModel vm)
        {
            foreach (var item in vm.TranscriptSpeakers.OrderBy(s => s.SampleStartMs).ThenBy(s => s.RawLabel))
                palette.TryAdd(item.SpeakerId, Colors[palette.Count % Colors.Length]);
            foreach (var row in Rows ?? [])
            {
                var p = new Paragraph { Margin = new Thickness(4, 5, 0, 9), LineHeight = 25 };
                _paragraphs[row.SegmentId] = p;
                var time = Link("TextMuted", AppText.Get("UiBuSatrdanDinle"));
                time.FontSize = 13;
                time.Inlines.Add(new Run(row.TimestampText));
                time.Command = vm.PlaySegmentCommand;
                time.CommandParameter = row;
                p.Inlines.Add(time);
                p.Inlines.Add(new Run("   "));
                var speaker = Link(palette.GetValueOrDefault(row.SpeakerId ?? "", "AccentBlue"),
                    AppText.Get("Transcript.Edit"));
                speaker.FontWeight = FontWeights.SemiBold;
                speaker.Click += (_, _) => EditRow(vm, row);
                Append(speaker.Inlines, row.SpeakerName, term);
                speaker.Inlines.Add(new Run(":"));
                p.Inlines.Add(speaker);
                p.Inlines.Add(new Run("  "));
                Append(p.Inlines, row.OriginalText, row.IsRedacted ? "" : term);
                if (!row.IsRedacted && !string.IsNullOrWhiteSpace(row.TranslatedText))
                {
                    p.Inlines.Add(new LineBreak());
                    var translation = new Span();
                    translation.SetResourceReference(TextElement.ForegroundProperty, "TextMuted");
                    Append(translation.Inlines, row.TranslatedText, term);
                    p.Inlines.Add(translation);
                }
                if (row.ReviewLabel is { Length: > 0 } label)
                {
                    var indicator = Link("AccentAmber", label);
                    indicator.Inlines.Add(new Run(row.IsExcluded ? "  ⊘" : "  ⚑"));
                    indicator.FontSize = 13;
                    indicator.Click += (_, _) => EditRow(vm, row);
                    p.Inlines.Add(indicator);
                }
                doc.Blocks.Add(p);
            }
        }
        Document = doc;
        Move(1);
        if (_target is { } id && IsLoaded) Reveal(id);
    }

    private async void EditRow(MainViewModel vm, CaptionDisplayItem shown)
    {
        var row = vm.TranscriptRows.FirstOrDefault(r => r.SegmentId == shown.SegmentId);
        if (row is null)
        {
            vm.ClearTranscriptSpeakerFilterCommand.Execute(null);
            vm.HideFillers = vm.HideExcludedSpeech = vm.ShowReviewNeededOnly = false;
            row = vm.TranscriptRows.FirstOrDefault(r => r.SegmentId == shown.SegmentId);
        }
        if (row is null || Window.GetWindow(this) is not { } owner) return;
        var dialog = new TranscriptEditor(vm, row) { Owner = owner };
        if (dialog.ShowDialog() != true || !vm.TranscriptRows.Contains(row)) return;
        try
        {
            await dialog.ApplyAsync(vm, row);
            if (vm.TranscriptRows.Any(x => x.SegmentId == row.SegmentId)) Reveal(row.SegmentId);
        }
        catch (Exception ex) { vm.WarningBanner = ex.Message; }
    }

    private static Hyperlink Link(string color, string hint)
    {
        var link = new Hyperlink { TextDecorations = null, ToolTip = hint };
        link.SetResourceReference(TextElement.ForegroundProperty, color);
        return link;
    }

    private void Append(InlineCollection inlines, string value, string term)
    {
        int start = 0;
        while (term.Length > 0)
        {
            int index = value.IndexOf(term, start, StringComparison.OrdinalIgnoreCase);
            if (index < 0) break;
            if (index > start) inlines.Add(new Run(value[start..index]));
            var run = new Run(value.Substring(index, term.Length)) { Background = Brushes.Khaki, Foreground = Brushes.Black };
            inlines.Add(run);
            _matches.Add(run);
            start = index + term.Length;
        }
        if (start < value.Length) inlines.Add(new Run(value[start..]));
    }

    public void Move(int step)
    {
        if (_matches.Count > 0)
        {
            if (_current >= 0) _matches[_current].Background = Brushes.Khaki;
            _current = (_current + step + _matches.Count) % _matches.Count;
            var match = _matches[_current];
            match.Background = Brushes.Orange;
            if (IsLoaded) ScrollTo(match);
        }
        ResultsChanged?.Invoke(this, EventArgs.Empty);
    }

    public void Reveal(long id)
    {
        if (!IsLoaded || _scheduled) { _target = id; return; }
        _target = null;
        if (_paragraphs.TryGetValue(id, out var p)) ScrollTo(p);
    }

    private void ScrollTo(FrameworkContentElement element) =>
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(element.BringIntoView));
}
