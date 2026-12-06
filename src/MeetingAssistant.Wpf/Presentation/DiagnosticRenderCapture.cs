using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using MeetingAssistant.Core.Config;

namespace MeetingAssistant.Wpf.Presentation;

/// <summary>
/// Opt-in rendering evidence for an isolated offline session. Does not execute commands,
/// read password values, capture the desktop, change focus, or replace application services.
/// </summary>
internal sealed class DiagnosticRenderCapture
{
    private readonly string _directory;
    private readonly DispatcherTimer _timer;
    private string? _lastRequest;
    private DiagnosticRenderCapture(string directory)
    {
        _directory=directory;
        _timer=new DispatcherTimer(TimeSpan.FromMilliseconds(200),DispatcherPriority.ApplicationIdle,Tick,Application.Current.Dispatcher);
        _timer.Start();
    }

    public static DiagnosticRenderCapture? StartIfEnabled(AppSettings settings)
    {
        if(Environment.GetEnvironmentVariable("MEETING_ASSISTANT_RENDER_CAPTURE")!="1" ||
           Environment.GetEnvironmentVariable("MEETING_ASSISTANT_OFFLINE")!="1" ||
           string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("MEETING_ASSISTANT_DATA_DIRECTORY")))return null;
        return new(settings.DataDirectory);
    }
    public void Stop()=>_timer.Stop();
    private void Tick(object? sender,EventArgs e)
    {
        var requestPath=Path.Combine(_directory,"render-request.json");
        if(!File.Exists(requestPath))return;
        Request? request=null;
        try
        {
            using(var stream=new FileStream(requestPath,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete))
            using(var reader=new StreamReader(stream))request=JsonSerializer.Deserialize<Request>(reader.ReadToEnd());
            if(request is null || request.Id==_lastRequest)return;
            _lastRequest=request.Id;
            if(!Regex.IsMatch(request.Label,@"^[a-zA-Z0-9_.-]{1,80}$"))throw new InvalidDataException();
            var window=Application.Current.Windows.Cast<Window>().Single(w=>new WindowInteropHelper(w).Handle.ToInt64()==request.WindowHandle);
            window.UpdateLayout();
            var content=(FrameworkElement)window.Content;
            var width=content.ActualWidth+content.Margin.Left+content.Margin.Right;
            var height=content.ActualHeight+content.Margin.Top+content.Margin.Bottom;
            var bitmap=new RenderTargetBitmap((int)Math.Ceiling(width),(int)Math.Ceiling(height),96,96,PixelFormats.Pbgra32);
            var background=new DrawingVisual();using(var drawing=background.RenderOpen())drawing.DrawRectangle(window.Background,null,new Rect(0,0,width,height));
            bitmap.Render(background);bitmap.Render(content);
            var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));
            var target=Path.Combine(_directory,"rendered");Directory.CreateDirectory(target);
            using(var stream=File.Create(Path.Combine(target,request.Label+".png")))encoder.Save(stream);
            var grids=Descendants(content).OfType<System.Windows.Controls.DataGrid>().Where(g=>g.IsVisible).Select(g=>new{
                g.IsReadOnly,Rows=g.Items.Count,
                Columns=g.Columns.Select(c=>new{Header=c.Header?.ToString(),Direction=c.SortDirection?.ToString(),c.SortMemberPath}).ToArray(),
                Sorts=g.Items.SortDescriptions.Select(s=>new{s.PropertyName,Direction=s.Direction.ToString()}).ToArray()
            }).ToArray();
            WriteResult(new{request.Id,Success=true,Width=width,Height=height,Language=window.Language.IetfLanguageTag,DataGridStates=grids});
        }
        catch(Exception ex)
        {
            if(request is not null)
            {
                try{WriteResult(new{request.Id,Success=false,Error=ex.GetType().Name});}
                catch(IOException){}catch(UnauthorizedAccessException){}
            }
        }
    }
    private void WriteResult(object result)
    {
        var temporary=Path.Combine(_directory,"render-result-"+Guid.NewGuid().ToString("N")+".tmp");
        File.WriteAllText(temporary,JsonSerializer.Serialize(result));
        File.Move(temporary,Path.Combine(_directory,"render-result.json"),true);
    }
    private sealed record Request(string Id,string Label,long WindowHandle);
    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        yield return root;
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
            foreach(var child in Descendants(VisualTreeHelper.GetChild(root,i)))yield return child;
    }
}
