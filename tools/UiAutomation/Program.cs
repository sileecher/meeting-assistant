using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows.Automation;
using MeetingAssistant.Core.Audio;
using MeetingAssistant.Core.Config;
using MeetingAssistant.Core.Data;
using MeetingAssistant.Core.Models;

internal static class Program
{
    [MTAThread]
    static int Main(string[] args)
    {
        if(args.Length==3&&args[0]=="--inspect-qa")
        {
            var boundary=Path.GetFullPath(Path.Combine(Environment.CurrentDirectory,"artifacts","sprint-6g.4"))+Path.DirectorySeparatorChar;
            if(!Path.GetFullPath(args[1]).StartsWith(boundary,StringComparison.OrdinalIgnoreCase)||!Path.GetFullPath(args[2]).StartsWith(boundary,StringComparison.OrdinalIgnoreCase))throw new ArgumentException("QA inspection paths must stay inside this sprint's artifacts.");
            using var conn=new Microsoft.Data.Sqlite.SqliteConnection(new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder{DataSource=Path.GetFullPath(args[1]),Mode=Microsoft.Data.Sqlite.SqliteOpenMode.ReadOnly,Pooling=false}.ToString());conn.Open();
            List<Dictionary<string,object?>> Read(string sql){using var command=conn.CreateCommand();command.CommandText=sql;using var reader=command.ExecuteReader();var rows=new List<Dictionary<string,object?>>();while(reader.Read()){var row=new Dictionary<string,object?>();for(int i=0;i<reader.FieldCount;i++)row[reader.GetName(i)]=reader.IsDBNull(i)?null:reader.GetValue(i);rows.Add(row);}return rows;}
            var evidence=new{ReadOnly=true,Integrity=Read("PRAGMA integrity_check"),ForeignKeyViolations=Read("PRAGMA foreign_key_check"),Meetings=Read("SELECT id,title,status,preferred_language,transcript_source FROM meetings ORDER BY id"),Segments=Read("SELECT id,meeting_id,speaker_id,is_filler,excluded_from_report FROM transcript_segments ORDER BY id"),Speakers=Read("SELECT id,meeting_id,display_name,is_filtered FROM speakers ORDER BY id"),Reports=Read("SELECT meeting_id,model_name,length(report_json) AS json_length FROM meeting_reports ORDER BY meeting_id"),Attempts=Read("SELECT meeting_id,outcome,input_tokens,output_tokens,total_tokens,failure_codes_json FROM analysis_attempts ORDER BY id")};
            File.WriteAllText(args[2],JsonSerializer.Serialize(evidence,new JsonSerializerOptions{WriteIndented=true}));return 0;
        }
        if(args.Length==3 && args[0]=="--inspect-history")
        {
            using var conn=new Microsoft.Data.Sqlite.SqliteConnection(new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder{DataSource=Path.GetFullPath(args[1]),Mode=Microsoft.Data.Sqlite.SqliteOpenMode.ReadOnly}.ToString());conn.Open();
            using var cmd=conn.CreateCommand();cmd.CommandText="SELECT outcome,input_tokens,output_tokens,total_tokens,estimated_cost_amount FROM analysis_attempts ORDER BY id";
            using var reader=cmd.ExecuteReader();var rows=new List<object>();while(reader.Read())rows.Add(new {Outcome=reader.GetString(0),Input=reader.GetValue(1),Output=reader.GetValue(2),Total=reader.GetValue(3),Cost=reader.GetValue(4)});
            reader.Close();cmd.CommandText="SELECT COUNT(*) FROM meeting_reports";var reports=cmd.ExecuteScalar();
            cmd.CommandText="SELECT name FROM pragma_table_info('analysis_attempts')";using var schema=cmd.ExecuteReader();var columns=new List<string>();while(schema.Read())columns.Add(schema.GetString(0));
            File.WriteAllText(args[2],JsonSerializer.Serialize(new{ReadOnly=true,Attempts=rows,ReportCount=reports,AttemptColumns=columns},new JsonSerializerOptions{WriteIndented=true}));return 0;
        }
        if (args.Length == 0 || args[0] != "--worker") return Native.IsolatedWorker(args);
        var output = Path.GetFullPath(args[2]);
        Directory.CreateDirectory(output);
        using var log = new StreamWriter(Path.Combine(output, "execution.log")) { AutoFlush = true };
        Console.SetOut(log); Console.SetError(log);
        try { return new Suite(Path.GetFullPath(args[1]), output).Run(); }
        catch (Exception ex) { Console.WriteLine(ex); return 2; }
    }
}

internal sealed record Result(string Screen, string Control, string Preconditions, string Interaction,
    string Expected, string Actual, string Status, string Evidence, string DefectRetest);

internal sealed class Suite(string executable, string output)
{
    readonly List<Result> results = new();
    readonly HashSet<string> exercised = new();
    readonly JsonSerializerOptions json = new() { WriteIndented = true };
    Process app = null!;
    AutomationElement main = null!;
    AutomationElement root = null!;
    SqliteMeetingRepository repo = null!;
    string screen = "Home";
    int snapshot;
    string data = "";
    System.Windows.Threading.Dispatcher? targetDispatcher;

    public int Run()
    {
        var desktopName=Native.DesktopName(Native.GetCurrentThreadId());
        if(!desktopName.StartsWith("MeetingAssistantQA-",StringComparison.Ordinal))throw new InvalidOperationException("Refusing to run UI automation on the user's input desktop.");
        data = Path.Combine(output, "data-" + DateTime.UtcNow.ToString("HHmmss"));
        Directory.CreateDirectory(data);
        var settings = new AppSettings { DataDirectory = data, LocalModelId = "base", LocalThreads = 2, EnableAutomaticDiarization = false };
        if(Environment.GetEnvironmentVariable("MEETING_ASSISTANT_QA_STAGE")=="inference"){settings.LocalRuntime="cpu";settings.PreferredLanguage="en";}
        settings.Save();
        repo = new SqliteMeetingRepository(settings);
        Seed(settings);
        if(Environment.GetEnvironmentVariable("MEETING_ASSISTANT_QA_STAGE")=="boundary")SeedBoundaries(settings);
        if(Environment.GetEnvironmentVariable("MEETING_ASSISTANT_QA_STAGE")=="inference")InstallCachedModel(settings);
        var targetReady=new ManualResetEventSlim();
        var targetThread=new Thread(()=>{targetDispatcher=System.Windows.Threading.Dispatcher.CurrentDispatcher;var window=new System.Windows.Window{Title="QA Synthetic Target",Width=200,Height=100,ShowActivated=false,ShowInTaskbar=true};window.Show();targetReady.Set();System.Windows.Threading.Dispatcher.Run();});
        targetThread.SetApartmentState(ApartmentState.STA);targetThread.Start();targetReady.Wait();
        Environment.SetEnvironmentVariable("MEETING_ASSISTANT_DATA_DIRECTORY", data);
        Environment.SetEnvironmentVariable("MEETING_ASSISTANT_OFFLINE", "1");
        Environment.SetEnvironmentVariable("MEETING_ASSISTANT_RENDER_CAPTURE", "1");
        Environment.SetEnvironmentVariable("OPENAI_API_KEY", null);
        Environment.SetEnvironmentVariable("MEETING_ASSISTANT_BINDING_LOG", Path.Combine(output, "bindings.log"));
        var watch = Stopwatch.StartNew();
        app = Process.Start(new ProcessStartInfo(executable) { WorkingDirectory = data, UseShellExecute = false })!;
        try
        {
            Wait(() => { app.Refresh(); return app.MainWindowHandle != IntPtr.Zero; }, "main window", 30_000);
            main = AutomationElement.FromHandle(app.MainWindowHandle); root = main;
            var uiThread=Native.GetWindowThreadProcessId(app.MainWindowHandle,out var windowPid);
            var applicationDesktop=Native.DesktopName(uiThread);
            if(windowPid!=app.Id||applicationDesktop!=desktopName)throw new InvalidOperationException("Application desktop/process isolation verification failed.");
            File.WriteAllText(Path.Combine(output,"desktop-evidence.json"),JsonSerializer.Serialize(new{WorkerDesktop=desktopName,ApplicationDesktop=applicationDesktop,ApplicationPid=app.Id,ApplicationUiThread=uiThread,LaunchMechanism="CreateDesktop + CreateProcess.lpDesktop"},json));
            Console.WriteLine($"Started PID={app.Id}, startupMs={watch.ElapsedMilliseconds}, private desktop, data={data}");
            Thread.Sleep(1500); Snapshot();
            Scenarios();
        }
        catch (Exception ex) { results.Add(new(screen,"SUITE", "running", "continue suite", "all cases execute", ex.ToString(),"FAIL","execution.log","Unresolved")); Console.WriteLine(ex); }
        finally
        {
            File.WriteAllText(Path.Combine(output,"effects.json"),JsonSerializer.Serialize(new{
                Meetings=repo.ListMeetingsAsync().GetAwaiter().GetResult().Select(m=>new{m.Id,m.Title,m.Status}),
                AnalysisUsage=repo.GetAggregateUsageSummaryAsync().GetAwaiter().GetResult(),
                Files=Directory.GetFiles(data,"*",SearchOption.AllDirectories).Where(f=>!f.EndsWith(".dpapi")).Select(f=>new{Path=Path.GetRelativePath(data,f),Bytes=new FileInfo(f).Length})},json));
            app.Refresh();
            Console.WriteLine($"WorkingSetMB={app.WorkingSet64 / 1048576d:F2}; CPUms={app.TotalProcessorTime.TotalMilliseconds}; elapsedMs={watch.ElapsedMilliseconds}");
            if (!app.HasExited)
            {
                Native.PostMessage(app.MainWindowHandle, 0x0010, IntPtr.Zero, IntPtr.Zero);
                var clean=app.WaitForExit(10_000);if(!clean){app.Kill();app.WaitForExit();}
                results.Add(new("Chrome","MainWindow.Close","Owned QA application only","WM_CLOSE to owned HWND","Clean exit 0",$"Exited={app.HasExited}; exit={app.ExitCode}; graceful={clean}",clean&&app.ExitCode==0?"PASS":"FAIL","execution.log",""));
                Console.WriteLine($"Shutdown exit={app.ExitCode}, graceful={clean}");
            }
            Flush();
            File.WriteAllText(Path.Combine(output,"matrix.md"),"| Screen / control | Preconditions | Interaction | Expected | Actual | Status | Evidence | Defect / retest |\n|---|---|---|---|---|---|---|---|\n" + string.Join("\n",results.Select(r=>$"| {Escape(r.Screen+" / "+r.Control)} | {Escape(r.Preconditions)} | {Escape(r.Interaction)} | {Escape(r.Expected)} | {Escape(r.Actual)} | {r.Status} | {r.Evidence} | {Escape(r.DefectRetest)} |")));
            Console.WriteLine($"Results: pass={results.Count(r=>r.Status=="PASS")}, fail={results.Count(r=>r.Status=="FAIL")}, deferred={results.Count(r=>r.Status=="DEFERRED")}");
            targetDispatcher?.BeginInvokeShutdown(System.Windows.Threading.DispatcherPriority.Send);
            targetThread.Join(3000);
        }
        return results.Any(r=>r.Status=="FAIL") ? 1 : 0;
    }

    static string Escape(string s) => s.Replace("|","/").Replace("\r","").Replace("\n"," ");
    static void Wait(Func<bool> predicate,string reason,int timeout=10_000)
    {
        var sw=Stopwatch.StartNew(); Exception? last=null;
        while(sw.ElapsedMilliseconds<timeout) { try { if(predicate())return; } catch(Exception ex) { last=ex; } Thread.Sleep(100); }
        throw new TimeoutException(reason,last);
    }
    void Seed(AppSettings settings)
    {
        repo.InitializeAsync().GetAwaiter().GetResult();
        for(int i=0;i<16;i++)
        {
            var m=new MeetingRecord { Id="qa-"+i, Title=i==0?"QA Türkçe Budget":"QA Meeting "+i, Status=i==2?MeetingStatus.NoSpeech:i==3?MeetingStatus.Failed:MeetingStatus.Completed, TranscriptSource=TranscriptSourceMode.AsyncRefined, DurationMs=60_000, CreatedAt=DateTimeOffset.UtcNow.AddDays(-i), CaptureMode=CaptureMode.FileImport };
            if(i==1)
            {
                var dir=Path.Combine(settings.RecordingsDirectory,m.Id); Directory.CreateDirectory(dir);
                var pcm=Path.Combine(dir,"single.pcm"); var meta=Path.ChangeExtension(pcm,".meta.json");
                File.WriteAllBytes(pcm,new byte[32000]);
                File.WriteAllText(meta,JsonSerializer.Serialize(new PcmTrackMeta(AudioChannelKind.Single,16000,1,16,0,Stopwatch.Frequency)));
                m.AudioTracksJson=JsonSerializer.Serialize(new[]{new RecordedTrackMetadata(AudioChannelKind.Single,pcm,meta,null,16000,1,16,0,16000)});
                // No playback path: evidence navigation can be tested without initializing audio output.
            }
            repo.UpsertMeetingAsync(m).GetAwaiter().GetResult();
            if(i>1)continue;
            var speakers=Enumerable.Range(0,3).Select(n=>new SpeakerRecord{Id=$"sp-{i}-{n}",MeetingId=m.Id,DisplayName="Speaker "+n,RawLabel=n.ToString(),TotalDurationMs=20_000,SegmentCount=10,IsFiltered=n==2}).ToArray();
            var segments=Enumerable.Range(0,45).Select(n=>new TranscriptSegment {MeetingId=m.Id,SpeakerId=speakers[n%3].Id,SeqNo=n,StartMs=n*1000,EndMs=n*1000+900,Text=$"Budget karar segment {n} Türkçe English",IsFiller=n==2,IsExcludedFromReport=n==4}).ToArray();
            repo.ReplaceSpeakersAndSegmentsAsync(m.Id,TranscriptSourceMode.AsyncRefined,speakers,segments).GetAwaiter().GetResult();
            var saved=repo.GetSegmentsAsync(m.Id).GetAwaiter().GetResult();
            var report=new BilingualMeetingReport{ExecutiveSummary=new(){Tr="Bütçe görüşüldü.",En="Budget discussed."},ActionItems=new(){new(){Task=new(){Tr="Bütçeyi incele",En="Review budget"},Assignee="Speaker 0",Evidence=new(){new(saved.Last().Id,saved.Last().Text)}}}};
            repo.SaveReportAsync(new(){MeetingId=m.Id,ReportJson=JsonSerializer.Serialize(report),ModelName="synthetic-fixture"}).GetAwaiter().GetResult();
        }
        var wav=Path.Combine(output,"synthetic.wav");
        var tone=new byte[32000];for(int i=0;i<16000;i++)System.Buffers.Binary.BinaryPrimitives.WriteInt16LittleEndian(tone.AsSpan(i*2,2),(short)(3000*Math.Sin(2*Math.PI*440*i/16000)));
        using(var writer=new NAudio.Wave.WaveFileWriter(wav,new NAudio.Wave.WaveFormat(16000,16,1)))writer.Write(tone,0,tone.Length);
        using(var writer=new NAudio.Wave.WaveFileWriter(Path.Combine(output,"silent.wav"),new NAudio.Wave.WaveFormat(16000,16,1)))writer.Write(new byte[32000],0,32000);
        File.WriteAllText(Path.Combine(output,"invalid.wav"),"invalid synthetic media");
        File.WriteAllText(Path.Combine(output,"setup.json"),JsonSerializer.Serialize(new{settings.DataDirectory,Meetings=16,CanonicalSegments=90,Speakers=6,Reports=2,Offline=true,PrivateDesktop=true},json));
    }

    AutomationElement[] All(AutomationElement? element=null) => (element??root).FindAll(TreeScope.Descendants,Condition.TrueCondition).Cast<AutomationElement>().ToArray();
    AutomationElement Find(string id,int index=0) => root.FindAll(TreeScope.Descendants,new PropertyCondition(AutomationElement.AutomationIdProperty,id)).Cast<AutomationElement>().ElementAtOrDefault(index) ?? throw new InvalidOperationException($"Missing {screen}/{id}[{index}]");
    void Ensure(AutomationElement e)
    {
        if(e.TryGetCurrentPattern(ScrollItemPattern.Pattern,out var item)) ((ScrollItemPattern)item).ScrollIntoView();
        if(e.Current.IsOffscreen)
        {
            var parent=TreeWalker.ControlViewWalker.GetParent(e);
            while(parent!=null)
            {
                if(parent.TryGetCurrentPattern(ScrollPattern.Pattern,out var p))
                {
                    var scroll=(ScrollPattern)p;
                    if(scroll.Current.VerticallyScrollable)scroll.SetScrollPercent(ScrollPattern.NoScroll,0);
                    for(int i=0;i<25 && e.Current.IsOffscreen && scroll.Current.VerticallyScrollable;i++)scroll.Scroll(ScrollAmount.NoAmount,ScrollAmount.SmallIncrement);
                }
                parent=TreeWalker.ControlViewWalker.GetParent(parent);
            }
        }
    }
    void Invoke(string id,int index=0) { var e=Find(id,index); Ensure(e); ((InvokePattern)e.GetCurrentPattern(InvokePattern.Pattern)).Invoke(); exercised.Add(id); Thread.Sleep(180); }
    void Select(string id) { var e=Find(id); Ensure(e); ((SelectionItemPattern)e.GetCurrentPattern(SelectionItemPattern.Pattern)).Select(); exercised.Add(id); Thread.Sleep(250); }
    void Set(string id,string value,int index=0) { var e=Find(id,index);Ensure(e);((ValuePattern)e.GetCurrentPattern(ValuePattern.Pattern)).SetValue(value);exercised.Add(id);Thread.Sleep(150); }
    void Toggle(string id) { var e=Find(id);Ensure(e);var p=(TogglePattern)e.GetCurrentPattern(TogglePattern.Pattern);var before=p.Current.ToggleState;p.Toggle();if(p.Current.ToggleState==before)throw new Exception("Toggle state did not change");exercised.Add(id);Thread.Sleep(200); }
    void Expand(string id,bool expand=true) { var e=Find(id);Ensure(e);var p=(ExpandCollapsePattern)e.GetCurrentPattern(ExpandCollapsePattern.Pattern);if(expand)p.Expand();else p.Collapse();exercised.Add(id);Thread.Sleep(200); }
    void Combo(string id,int index)
    {
        var combo=Find(id); Ensure(combo); var expand=(ExpandCollapsePattern)combo.GetCurrentPattern(ExpandCollapsePattern.Pattern);expand.Expand();Thread.Sleep(150);
        var items=combo.FindAll(TreeScope.Descendants,new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.ListItem)).Cast<AutomationElement>().ToArray();
        if(items.Length==0)items=AutomationElement.RootElement.FindAll(TreeScope.Descendants,new AndCondition(new PropertyCondition(AutomationElement.ProcessIdProperty,app.Id),new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.ListItem))).Cast<AutomationElement>().ToArray();
        var item=items[index];var expectedName=item.Current.Name;Ensure(item);((SelectionItemPattern)item.GetCurrentPattern(SelectionItemPattern.Pattern)).Select();
        var selected=((SelectionPattern)combo.GetCurrentPattern(SelectionPattern.Pattern)).Current.GetSelection();
        if(selected.Length!=1||selected[0].Current.Name!=expectedName)throw new Exception("Combo selection did not change to requested item");
        expand.Collapse();exercised.Add(id);Thread.Sleep(250);
    }
    void Range(string id,double value) {var e=Find(id);Ensure(e);((RangeValuePattern)e.GetCurrentPattern(RangeValuePattern.Pattern)).SetValue(value);exercised.Add(id);}
    void Snapshot()
    {
        for(int attempt=0;attempt<6;attempt++)
        {
            try { SnapshotOnce();return; }
            catch(ElementNotAvailableException) when(attempt<5)
            {
                Console.WriteLine($"UIA inventory retry {attempt+1}: a provider disappeared during a state transition; no interaction repeated.");
                Thread.Sleep(200);
                // Rebuild the live root instead of retaining a stale provider wrapper.
                var mainHandle=new IntPtr(main.Current.NativeWindowHandle);var handle=mainHandle;
                if(root!=main){try{handle=new IntPtr(root.Current.NativeWindowHandle);}catch(ElementNotAvailableException){root=main;}}
                try
                {
                    if(handle==mainHandle){main=AutomationElement.FromHandle(mainHandle);root=main;}
                    else root=AutomationElement.FromHandle(handle);
                }
                catch(ElementNotAvailableException){root=main;}
            }
        }
    }
    void SnapshotOnce()
    {
        var cache=new CacheRequest();
        foreach(var property in new[]{AutomationElement.AutomationIdProperty,AutomationElement.NameProperty,AutomationElement.ControlTypeProperty,AutomationElement.IsEnabledProperty,AutomationElement.IsOffscreenProperty,AutomationElement.BoundingRectangleProperty,AutomationElement.ItemStatusProperty})cache.Add(property);
        using var active=cache.Activate();
        var controls=All().Select(e=>new { Id=e.Cached.AutomationId,e.Cached.Name,Type=e.Cached.ControlType.ProgrammaticName,e.Cached.IsEnabled,e.Cached.IsOffscreen,Bounds=e.Cached.BoundingRectangle.ToString(),e.Cached.ItemStatus }).ToArray();
        File.WriteAllText(Path.Combine(output,$"tree-{++snapshot:D3}-{screen}.json"),JsonSerializer.Serialize(controls,json));
    }
    void Case(string control,string interaction,string expected,Action action,Func<bool>? verify=null,string pre="Seeded Release application; isolated data; offline")
    {
        var elapsed=Stopwatch.StartNew();Console.WriteLine($"START {screen}/{control}: {interaction}");
        var originalScreen=screen;
        pre+=$"; page={screen}; modal={root!=main}; meetings={repo.ListMeetingsAsync().Result.Count}";
        try { action();if(verify!=null)Wait(verify,expected);Snapshot(); results.Add(new(originalScreen==screen?screen:originalScreen+" -> "+screen,control,pre,interaction,expected,Observation(control),"PASS",$"tree-{snapshot:D3}-{screen}.json; execution.log","")); }
        catch(Exception ex) { Console.WriteLine($"FAIL {screen}/{control}: {ex}");results.Add(new(screen,control,pre,interaction,expected,ex.GetType().Name+": "+ex.Message,"FAIL","execution.log","Needs investigation / retest"));if(root!=main){Native.PostMessage(new IntPtr(root.Current.NativeWindowHandle),0x0010,IntPtr.Zero,IntPtr.Zero);root=main;} }
        Flush();
        Console.WriteLine($"END {control} {elapsed.ElapsedMilliseconds}ms");
    }
    void Flush()=>File.WriteAllText(Path.Combine(output,"matrix.json"),JsonSerializer.Serialize(results,json));
    string Observation(string control)
    {
        var meetings=repo.ListMeetingsAsync().Result;var primary=meetings.FirstOrDefault(m=>m.Id=="qa-0");var latest=meetings.FirstOrDefault();
        var values=new List<string>();
        foreach(var id in System.Text.RegularExpressions.Regex.Matches(control,@"[A-Za-z][A-Za-z0-9_.]*").Select(m=>m.Value).Distinct())
        {
            var element=root.FindFirst(TreeScope.Descendants,new PropertyCondition(AutomationElement.AutomationIdProperty,id));if(element==null)continue;
            var description=$"{id}: enabled={element.Current.IsEnabled}";
            if(element.Current.IsPassword)description+="; password omitted";
            else if(element.TryGetCurrentPattern(ValuePattern.Pattern,out var pattern)){var value=((ValuePattern)pattern).Current.Value;description+=$"; value={value[..Math.Min(60,value.Length)]} (length={value.Length})";}
            if(element.TryGetCurrentPattern(SelectionPattern.Pattern,out var selection))description+="; selected="+string.Join(",",((SelectionPattern)selection).Current.GetSelection().Select(s=>s.Current.Name));
            if(element.TryGetCurrentPattern(TogglePattern.Pattern,out var toggle))description+="; toggle="+((TogglePattern)toggle).Current.ToggleState;
            if(element.TryGetCurrentPattern(RangeValuePattern.Pattern,out var range))description+="; rangeValue="+((RangeValuePattern)range).Current.Value;
            values.Add(description);
        }
        return $"meetings={meetings.Count}; primaryTitleLength={primary?.Title.Length}; latest={latest?.Title}/{latest?.Status}; analysisAttempts={repo.GetAggregateUsageSummaryAsync().Result.TotalAttempts}; "+string.Join("; ",values);
    }
    void Nav(string id,string page) {root=main;Select(id);screen=page;Snapshot();}
    void OpenPrimary() {Nav("NavigateCommand3","History");Set("HistorySearch","QA Türkçe Budget");Invoke("OpenMeetingCommand");screen="Detail"; Wait(()=>Find("ExportJsonCommand").Current.IsEnabled&&Find("SelectedMeetingHeading").Current.Name=="QA Türkçe Budget","detail and heading loaded"); Snapshot();}
    AutomationElement Dialog()
    {
        AutomationElement? dialog=null;
        Wait(()=> { dialog=AutomationElement.RootElement.FindAll(TreeScope.Descendants,new AndCondition(new PropertyCondition(AutomationElement.ProcessIdProperty,app.Id),new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.Window),new PropertyCondition(AutomationElement.IsEnabledProperty,true))).Cast<AutomationElement>().FirstOrDefault(e=>e.Current.NativeWindowHandle!=main.Current.NativeWindowHandle);return dialog!=null; },"enabled modal dialog");
        root=dialog!;screen="Dialog";Snapshot();return root;
    }
    void CloseDialog(string id) {Invoke(id);root=main;screen="Detail";Thread.Sleep(250);}
    void FileDialog(string path,bool save,bool waitAfter=true)
    {
        Dialog();
        var edit=All().First(e=>e.Current.ControlType==ControlType.Edit && (e.Current.AutomationId=="1148" || e.Current.AutomationId=="1001"));
        ((ValuePattern)edit.GetCurrentPattern(ValuePattern.Pattern)).SetValue(path);
        var editHandle=new IntPtr(edit.Current.NativeWindowHandle);
        var editParent=Native.GetParent(editHandle);
        Console.WriteLine($"Edit id={Native.GetDlgCtrlID(editHandle)}, parent={editParent}, parentId={Native.GetDlgCtrlID(editParent)}");
        Native.SendControlMessage(editParent,0x0111,new IntPtr((0x0300<<16)|Native.GetDlgCtrlID(editHandle)),editHandle);
        Native.SendControlMessage(editParent,0x0111,new IntPtr((0x0200<<16)|Native.GetDlgCtrlID(editHandle)),editHandle);
        Native.SendControlMessage(Native.GetParent(editParent),0x0111,new IntPtr((5<<16)|Native.GetDlgCtrlID(editParent)),editParent);
        Console.WriteLine($"File dialog {root.Current.ClassName} hwnd={root.Current.NativeWindowHandle}; edit={edit.Current.NativeWindowHandle}; filename={((ValuePattern)edit.GetCurrentPattern(ValuePattern.Pattern)).Current.Value}");
        var button=All().First(e=>e.Current.AutomationId=="1" && e.Current.ControlType==ControlType.Button);
        var handle=new IntPtr(button.Current.NativeWindowHandle);
        Console.WriteLine($"Accept button hwnd={handle}, parent={Native.GetParent(handle)}, id={Native.GetDlgCtrlID(handle)}");
        Native.PostMessage(Native.GetParent(handle),0x0111,new IntPtr(1),handle);
        root=main;screen="Detail";if(waitAfter){Thread.Sleep(600);Snapshot();}
    }
    int Count(string id) => All(Find(id)).Count(e=>e.Current.ControlType==ControlType.ListItem);
    string Value(string id)=>((ValuePattern)Find(id).GetCurrentPattern(ValuePattern.Pattern)).Current.Value;
    string Text()=>string.Join(" ",All().Select(e=>e.Current.Name));
    void Capture(string label)
    {
        var id=Guid.NewGuid().ToString("N");var request=Path.Combine(data,"render-request.json");
        File.WriteAllText(request+".tmp",JsonSerializer.Serialize(new{Id=id,Label=label,WindowHandle=(long)root.Current.NativeWindowHandle}));File.Move(request+".tmp",request,true);
        var ack=Path.Combine(data,"render-result.json");
        Wait(()=>{if(!File.Exists(ack))return false;using var stream=new FileStream(ack,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);using var reader=new StreamReader(stream);using var doc=JsonDocument.Parse(reader.ReadToEnd());if(doc.RootElement.GetProperty("Id").GetString()!=id)return false;if(!doc.RootElement.GetProperty("Success").GetBoolean())throw new Exception("Application render failed");return true;},"application visual render");
        File.Copy(Path.Combine(data,"rendered",label+".png"),Path.Combine(output,label+".png"),true);
        File.Copy(ack,Path.Combine(output,label+"-render.json"),true);
    }
    MeetingRecord Meeting()=>repo.GetMeetingAsync("qa-0").GetAwaiter().GetResult()!;
    IReadOnlyList<TranscriptSegment> Segments()=>repo.GetSegmentsAsync("qa-0").GetAwaiter().GetResult();
    void Deferred(string id,string reason) {results.Add(new(screen,id,"User coordination or explicit setup required","Not executed",reason,"Not executed","DEFERRED","source inventory",reason));Flush();}
    void Scenarios()
    {
        var stage=Environment.GetEnvironmentVariable("MEETING_ASSISTANT_QA_STAGE");
        if(stage=="layout"){LayoutProbe();return;}
        if(stage=="coverage"){CoverageCases();LayoutProbe();return;}
        if(stage=="rows"){RowCases();return;}
        if(stage=="ownership"){OwnedDeletionCase();return;}
        if(stage=="grid"){OpenPrimary();Select("UiAiRaporu");GridCase();return;}
        if(stage=="inference"){InferenceCases();return;}
        if(stage=="boundary"){BoundaryCases();OwnedDeletionCase();return;}
        if(stage=="navigation"){NavigationCases();return;}
        if(stage=="capture"){CaptureProtocolCase();return;}
        if(stage=="validation"){ValidationCases();return;}
        if(stage=="import"){OpenPrimary();Set("EditTitleBox","QA Renamed İğüşöç & budget");Invoke("RenameSelectedMeetingCommand");goto ImportTests;}
        if(stage is "detail" or "dialogs")goto DetailTests;
        if(stage=="settings")goto SettingsTests;
        Case("NavigateCommand6","Invoke new meeting from home","Meeting title available",()=>Invoke("NavigateCommand6"),()=>Find("MeetingTitle").Current.IsEnabled);
        screen="New";
        Case("NavigateCommand2","Select sidebar New page","New meeting page remains active",()=>Nav("NavigateCommand2","New"),()=>Find("MeetingTitle").Current.IsEnabled);
        Case("StartCaptureCommand / MeetingTitle","Try capture with empty title only","Validation refuses before capture or SQLite insertion",()=>{Set("MeetingTitle","");Invoke("StartCaptureCommand");},()=>repo.ListMeetingsAsync().Result.Count==16&&Text().Contains("başlığını"));
        foreach(var value in new[]{"Bütçe Öğleden sonra İğüşöç — English","","   ","<script> !@#$%^&*()",new string('x',256)})
            Case("MeetingTitle","Set normal/empty/whitespace/special/long input","Exact text retained for review",()=>Set("MeetingTitle",value),()=>Value("MeetingTitle")==value);
        Case("UiGelismisSecenekler","Expand advanced options","Glossary editable",()=>Expand("UiGelismisSecenekler"),()=>Find("GlossaryTermsText").Current.IsEnabled);
        foreach(var value in new[]{"Budget, bütçe\nSDK","", "   ","a=b; <invalid>"})
            Case("GlossaryTermsText","Set glossary: "+value,"Exact input retained",()=>Set("GlossaryTermsText",value),()=>Value("GlossaryTermsText")==value);
        for(int i=0;i<3;i++) {var index=i;Case("SelectedCaptureMode","Select source "+i,"Selection changes without capture",()=>Combo("SelectedCaptureMode",index));}
        Combo("SelectedCaptureMode",0);
        Case("RefreshApplicationsCommand","Refresh process list","Process refresh finishes without capture",()=>Invoke("RefreshApplicationsCommand"));
        Case("SelectedApp","Select first eligible application if listed","Selection only; no process capture",()=>Combo("SelectedApp",0));
        Case("UiSesDosyasYukle2 / native Cancel","Open import and cancel","No new meeting created",()=>{Invoke("UiSesDosyasYukle2");Dialog();Native.PostMessage(new IntPtr(root.Current.NativeWindowHandle),0x0010,IntPtr.Zero,IntPtr.Zero);Thread.Sleep(300);root=main;screen="New";},()=>repo.ListMeetingsAsync().Result.Count==16);
        Deferred("StartCaptureCommand","WASAPI capture would activate user hardware; no dedicated manual session authorized.");
        Deferred("StopCaptureCommand / ReturnToRecordingCommand / Active captions","Requires a real recording session; no microphone or loopback activation authorized.");
        Case("NavigateCommand","Navigate home","Home import button present",()=>Nav("NavigateCommand","Home"),()=>Find("UiSesDosyasYukle").Current.IsEnabled);
        Case("NavigateCommand3","Navigate history","Seeded history present",()=>Nav("NavigateCommand3","History"),()=>Count("HistoryList")>0);
        Case("HistorySearch","Search nonexistent / SQL-like text","Empty result, database unchanged",()=>Set("HistorySearch","' OR 1=1 --"),()=>Count("HistoryList")==0&&repo.ListMeetingsAsync().Result.Count==16);
        Case("HistorySearch","Search Unicode title","One matching meeting",()=>Set("HistorySearch","Türkçe"),()=>Count("HistoryList")==1);
        Case("HistorySearch","Clear and whitespace","Results restored",()=>Set("HistorySearch","  "),()=>Count("HistoryList")>1);
        Case("OldestFirst","Toggle chronological ordering twice","First title changes from newest to oldest, then restores",()=>{string First()=>All(Find("HistoryList")).First(e=>e.Current.ControlType==ControlType.Text&&e.Current.Name.StartsWith("QA ")).Current.Name;var before=First();Toggle("OldestFirst");Snapshot();var after=First();if(before==after||after!="QA Meeting 15")throw new Exception("History order did not change to oldest");Toggle("OldestFirst");if(First()!=before)throw new Exception("Newest order not restored");});
        Case("HistoryStatus","Select NoSpeech status","One no-speech result",()=>Combo("HistoryStatus",Enum.GetValues<MeetingStatus>().ToList().IndexOf(MeetingStatus.NoSpeech)+1),()=>Count("HistoryList")==1);
        Case("HistoryStatus","Reset All","Multiple meetings restored",()=>Combo("HistoryStatus",0),()=>Count("HistoryList")>1);
        Case("ListBox / ScrollPattern","Scroll virtualized history to end","Last rows realized",()=>{var p=(ScrollPattern)Find("HistoryList").GetCurrentPattern(ScrollPattern.Pattern);p.SetScrollPercent(ScrollPattern.NoScroll,100);Thread.Sleep(200);if(p.Current.VerticalScrollPercent<99)throw new Exception("Not at end");p.SetScrollPercent(ScrollPattern.NoScroll,0);});
        DetailTests:
        Case("OpenMeetingCommand","Open seeded primary meeting","Detail exports enabled",OpenPrimary,()=>Find("ExportJsonCommand").Current.IsEnabled);
        Case("EditTitleBox / RenameSelectedMeetingCommand","Whitespace rename","Existing title unchanged in SQLite",()=>{Set("EditTitleBox","   ");Invoke("RenameSelectedMeetingCommand");},()=>Meeting().Title=="QA Türkçe Budget");
        Case("EditTitleBox / RenameSelectedMeetingCommand","Rename with 220 characters","SQLite and editor both contain the same 200-character title",()=>{Set("EditTitleBox",new string('x',220));Invoke("RenameSelectedMeetingCommand");},()=>Meeting().Title.Length==200&&Value("EditTitleBox").Length==200);
        Case("EditTitleBox / RenameSelectedMeetingCommand","Rename Unicode and special characters","SQLite stores trimmed new title",()=>{Set("EditTitleBox","  QA Renamed İğüşöç & budget  ");Invoke("RenameSelectedMeetingCommand");},()=>Meeting().Title=="QA Renamed İğüşöç & budget");
        Case("RunOrRefreshAnalysisCommand","Request analysis offline","Credential warning; no analysis attempts",()=>Invoke("RunOrRefreshAnalysisCommand"),()=>Text().Contains("OpenAI")&&repo.GetAnalysisAttemptsAsync("qa-0").Result.Count==0);
        foreach(var format in new[]{"Json","Markdown"})
        {
            var path=Path.Combine(output,"export."+(format=="Json"?"json":"md"));
            Case("Export"+format+"Command / native Save","Export via native SaveFileDialog","File contains renamed meeting, bilingual report and canonical transcript",()=>{Invoke("Export"+format+"Command");FileDialog(path,true);},()=>VerifyExport(path,format));
        }
        Case("ExportJsonCommand / native invalid filename","Try a path in a missing directory; dismiss native validation","Native dialog rejects destination; no output file",()=>{var path=Path.Combine(output,"missing-folder","output.json");Invoke("ExportJsonCommand");FileDialog(path,true);Dialog();if(File.Exists(path))throw new Exception("Invalid destination unexpectedly created");CloseNativeDialogs();});
        Case("ExportJsonCommand / native Cancel","Open export then cancel","No additional recording-directory export file",()=>{var before=Directory.GetFiles(Path.Combine(data,"recordings"),"*.json",SearchOption.AllDirectories).Length;Invoke("ExportJsonCommand");Dialog();CloseNativeDialogs();if(Directory.GetFiles(Path.Combine(data,"recordings"),"*.json",SearchOption.AllDirectories).Length!=before)throw new Exception("Cancel wrote a file");});
        if(stage=="dialogs")return;
        Case("UiTranskript","Select transcript tab explicitly","Canonical list available",()=>Select("UiTranskript"),()=>Count("TranscriptList")>0);
        Case("TranscriptSearchQuery","Search one canonical segment","One matching row",()=>Set("TranscriptSearchQuery","segment 44"),()=>Count("TranscriptList")==1);
        Case("TranscriptSearchQuery","Invalid search / empty","No match then restored",()=>{Set("TranscriptSearchQuery","<notfound>'");if(Count("TranscriptList")!=0)throw new Exception("Unexpected match");Set("TranscriptSearchQuery","");},()=>Count("TranscriptList")>1);
        Case("HideFillers","Toggle filler visibility","Canonical filler visibility changes",()=>{Toggle("HideFillers");Snapshot();Toggle("HideFillers");});
        Case("HideExcludedSpeech","Toggle excluded speech visibility","Excluded rows change without database edits",()=>{Toggle("HideExcludedSpeech");Snapshot();Toggle("HideExcludedSpeech");});
        Case("TranscriptSpeakerFilter / ClearTranscriptSpeakerFilterCommand","Choose speaker, clear","All speakers restored",()=>{Combo("TranscriptSpeakerFilter",0);Snapshot();Invoke("ClearTranscriptSpeakerFilterCommand");});
        Case("SelectedManualSpeaker","Select existing speaker","Manual name populated",()=>Combo("SelectedManualSpeaker",0),()=>!string.IsNullOrEmpty(Value("ManualSpeakerName")));
        foreach(var invalid in new[]{"   ",new string('x',121)})
            Case("ManualSpeakerName / AssignSegmentSpeakerCommand","Reject invalid name length "+invalid.Length,"Segment speaker unchanged",()=>{var before=Segments()[0].SpeakerId;Set("ManualSpeakerName",invalid);Invoke("AssignSegmentSpeakerCommand");if(Segments()[0].SpeakerId!=before)throw new Exception("Invalid name persisted");});
        Case("ManualSpeakerName / AssignSegmentSpeakerCommand","Assign Unicode speaker","SQLite segment references named speaker",()=>{Set("ManualSpeakerName","QA İpek");Invoke("AssignSegmentSpeakerCommand");},()=>repo.GetSpeakersAsync("qa-0").Result.Any(s=>s.DisplayName=="QA İpek"));
        Case("ToggleSegment","Exclude first segment","SQLite exclusion toggles",()=>{var before=Segments()[0].IsExcludedFromReport;Invoke("ToggleSegment");Wait(()=>Segments()[0].IsExcludedFromReport!=before,"segment excluded");Invoke("ToggleSegment");},()=>!Segments()[0].IsExcludedFromReport);
        Case("TranscriptList / ScrollItemPattern","Realize bottom segment","Last segment visible after scroll",()=>{var p=(ScrollPattern)Find("TranscriptList").GetCurrentPattern(ScrollPattern.Pattern);p.SetScrollPercent(ScrollPattern.NoScroll,100);Thread.Sleep(250);Snapshot();p.SetScrollPercent(ScrollPattern.NoScroll,0);});
        Case("UiKonusmaclar","Select speakers tab","Speaker editors available",()=>Select("UiKonusmaclar"),()=>Find("DisplayName").Current.IsEnabled);
        Case("DisplayName / SaveSpeakerNameCommand","Save Unicode name","SQLite speaker renamed",()=>{Set("DisplayName","QA Düzenlenen");Invoke("SaveSpeakerNameCommand");},()=>repo.GetSpeakersAsync("qa-0").Result.Any(s=>s.DisplayName=="QA Düzenlenen"));
        Case("DisplayName / SaveSpeakerNameCommand","Reject blank name","SQLite excludes blank names",()=>{Set("DisplayName","   ");Invoke("SaveSpeakerNameCommand");},()=>repo.GetSpeakersAsync("qa-0").Result.All(s=>!string.IsNullOrWhiteSpace(s.DisplayName)));
        Case("DisplayName / SaveSpeakerNameCommand","Reject name over 120 characters","Database name unchanged",()=>{Set("DisplayName",new string('x',121));Invoke("SaveSpeakerNameCommand");},()=>repo.GetSpeakersAsync("qa-0").Result.All(s=>s.DisplayName.Length<=120));
        Case("UiRaporDsKonusmaclar","Expand filtered speakers","Filtered speaker controls available",()=>Expand("UiRaporDsKonusmaclar"));
        Case("ToggleSpeaker","Toggle speaker report inclusion","SQLite filtered flag changes",()=>{var before=repo.GetSpeakersAsync("qa-0").Result.Count(s=>s.IsFiltered);Invoke("ToggleSpeaker");Wait(()=>repo.GetSpeakersAsync("qa-0").Result.Count(s=>s.IsFiltered)!=before,"speaker filtered");});
        Case("MergeTargetSpeaker / MergeSpeakerCommand","Select merge target; open confirmation and cancel","No speaker merged",()=>{Combo("MergeTargetSpeaker",1);Invoke("MergeSpeakerCommand");Dialog();CloseDialog("CancelAction");},()=>repo.GetSpeakersAsync("qa-0").Result.All(s=>s.MergedIntoSpeakerId==null));
        Case("MergeSpeakerCommand / ConfirmAction","Confirm merge","Canonical speaker count drops; 45 segments preserved",()=>{Select("UiKonusmaclar");Combo("MergeTargetSpeaker",1);var count=repo.GetSpeakersAsync("qa-0").Result.Count;Invoke("MergeSpeakerCommand");Dialog();CloseDialog("ConfirmAction");Wait(()=>repo.GetSpeakersAsync("qa-0").Result.Count==count-1,"speaker merge");},()=>Segments().Count==45);
        Case("UiAiRaporu","Select report tab","Synthetic bilingual report visible",()=>Select("UiAiRaporu"),()=>Text().Contains("Bütçe görüşüldü"));
        Case("ReportLanguage","Choose English report","English report text shown",()=>Combo("ReportLanguage",1),()=>Text().Contains("Budget discussed"));
        Case("UiCompareLanguages","Expand comparison then collapse","Both report languages rendered",()=>{Expand("UiCompareLanguages");if(!Text().Contains("Bütçe görüşüldü"))throw new Exception("Turkish comparison missing");Snapshot();Expand("UiCompareLanguages",false);});
        Case("OpenEvidenceCommand","Open evidence for last segment","Transcript tab selected and late evidence realized without audio",()=>Invoke("OpenEvidenceCommand"),()=>Text().Contains("segment 44"));
        Case("UiKantlar","Select evidence tab","Evidence segment list populated",()=>Select("UiKantlar"),()=>Count("EvidenceList")>0);
        Deferred("PlaySegmentCommand / PlaySpeakerSampleCommand / TogglePlayPauseCommand","Audible playback requires dedicated user coordination; no play command was invoked.");
        Case("NavigateCommand4","Navigate tasks","Saved action items visible",()=>Nav("NavigateCommand4","Tasks"),()=>Count("TaskList")>0);
        Case("TaskSearch","Search normal/invalid/whitespace","Matching task, empty result and reset",()=>{Set("TaskSearch","Bütçeyi");if(Count("TaskList")==0)throw new Exception("Task missing");Set("TaskSearch","<absent>'");if(Count("TaskList")!=0)throw new Exception("Unexpected task");Set("TaskSearch","  ");},()=>Count("TaskList")>0);
        Case("TaskAssignee","Choose assignee, reset All","Tasks retained for fixture assignee",()=>{Combo("TaskAssignee",1);Snapshot();Combo("TaskAssignee",0);},()=>Count("TaskList")>0);
        Case("OpenTaskCommand","Open source meeting from task","Report tab opens",()=>Invoke("OpenTaskCommand"),()=>Find("ReportLanguage").Current.IsEnabled);
        SettingsTests:
        Case("NavigateCommand5","Navigate settings","Application language selector visible",()=>Nav("NavigateCommand5","Settings"),()=>Find("ApplicationLanguage").Current.IsEnabled);
        Case("ApplicationLanguage","Switch English","English navigation; settings persisted",()=>Combo("ApplicationLanguage",1),()=>Text().Contains("Settings")&&AppSettings.LoadOrDefault(Path.Combine(data,"settings.json")).ApplicationLanguage=="en-US");
        Case("UiGelismisTanlama","Expand diagnostics","Diagnostic section expands",()=>Expand("UiGelismisTanlama"));
        SettingsCases();
        Case("ApplicationLanguage","Switch Turkish","Turkish navigation; settings persisted",()=>{root=main;screen="Settings";Combo("ApplicationLanguage",0);},()=>AppSettings.LoadOrDefault(Path.Combine(data,"settings.json")).ApplicationLanguage=="tr-TR");
        SettingsCases();
        Case("MainWindow / layout","Resize minimum then restore; maximize and restore","Window remains accessible at minimum size",()=>{var p=(TransformPattern)main.GetCurrentPattern(TransformPattern.Pattern);p.Resize(680,480);Thread.Sleep(300);Capture("tr-minimum-main");Snapshot();p.Resize(1280,820);var w=(WindowPattern)main.GetCurrentPattern(WindowPattern.Pattern);w.SetWindowVisualState(WindowVisualState.Maximized);w.SetWindowVisualState(WindowVisualState.Normal);});
        ImportTests:
        // Import exercises real Media Foundation conversion and asynchronous missing-model failure.
        Nav("NavigateCommand","Home");
        Case("UiSesDosyasYukle / native invalid filename","Choose a missing audio file; dismiss native validation","Native dialog refuses missing path; no meeting inserted",()=>{var before=repo.ListMeetingsAsync().Result.Count;Invoke("UiSesDosyasYukle");FileDialog(Path.Combine(output,"missing-audio.wav"),false);Dialog();CloseNativeDialogs();if(repo.ListMeetingsAsync().Result.Count!=before)throw new Exception("Missing source created meeting");});
        Case("UiSesDosyasYukle / native Open","Import invalid WAV","No meeting or orphan recording directory on validation failure",()=>{var before=repo.ListMeetingsAsync().Result.Count;var dirs=Directory.GetDirectories(Path.Combine(data,"recordings")).Length;Invoke("UiSesDosyasYukle");FileDialog(Path.Combine(output,"invalid.wav"),false);Thread.Sleep(800);if(repo.ListMeetingsAsync().Result.Count!=before||Directory.GetDirectories(Path.Combine(data,"recordings")).Length!=dirs)throw new Exception("Invalid media created meeting or orphan directory");});
        Nav("NavigateCommand","Home");
        Case("UiSesDosyasYukle / native Open","Import synthetic valid WAV","Media Foundation output and SQLite FileImport meeting created",()=>{Invoke("UiSesDosyasYukle");FileDialog(Path.Combine(output,"synthetic.wav"),false);},()=>repo.ListMeetingsAsync().Result.Any(m=>m.Title=="synthetic"&&m.CaptureMode==CaptureMode.FileImport)&&Directory.GetFiles(Path.Combine(data,"recordings"),"imported.m4a",SearchOption.AllDirectories).Length>0);
        Case("TranscribeLocallyCommand","Retry non-silent local transcription with no installed model","Real job finishes Failed with error; SQLite timestamp changes; no API attempt",()=>{Wait(()=>Find("TranscribeLocallyCommand").Current.IsEnabled,"processing finished",20000);var before=repo.ListMeetingsAsync().Result.Single(m=>m.Title=="synthetic").UpdatedAt;Invoke("TranscribeLocallyCommand");Wait(()=>repo.ListMeetingsAsync().Result.Any(m=>m.Title=="synthetic"&&m.Status==MeetingStatus.Failed&&m.UpdatedAt>before&&m.ErrorMessage!=null),"missing-model failure persisted");},()=>!app.HasExited);
        Nav("NavigateCommand","Home");
        Case("UiSesDosyasYukle / NoSpeech transition","Import silent WAV","NoSpeech persisted; transcription/analysis disabled",()=>{Invoke("UiSesDosyasYukle");FileDialog(Path.Combine(output,"silent.wav"),false);},()=>repo.ListMeetingsAsync().Result.Any(m=>m.Title=="silent"&&m.Status==MeetingStatus.NoSpeech)&&!Find("TranscribeLocallyCommand").Current.IsEnabled&&!Find("RunOrRefreshAnalysisCommand").Current.IsEnabled);
        ActiveCancellation();
        // WAV export uses a dedicated raw PCM fixture; no playback command is invoked.
        Case("ExportRecordedWavCommand / native Save","Export raw PCM fixture as WAV","RIFF WAV written at requested path",()=>{Nav("NavigateCommand3","History");Set("HistorySearch","QA Meeting 1");Invoke("OpenMeetingCommand");screen="Detail";Wait(()=>Find("ExportRecordedWavCommand").Current.IsEnabled,"WAV export ready");Invoke("ExportRecordedWavCommand");FileDialog(Path.Combine(output,"export.wav"),true);},()=>File.Exists(Path.Combine(output,"export.wav"))&&System.Text.Encoding.ASCII.GetString(File.ReadAllBytes(Path.Combine(output,"export.wav")),0,4)=="RIFF");
        // Delete a representative populated meeting and assert relational/filesystem effects.
        Nav("NavigateCommand3","History");Set("HistorySearch","QA Renamed");Invoke("OpenMeetingCommand");screen="Detail";
        Case("DeleteSelectedMeetingCommand / CancelAction","Cancel destructive confirmation","Meeting preserved",()=>{Invoke("DeleteSelectedMeetingCommand");Dialog();CloseDialog("CancelAction");},()=>repo.GetMeetingAsync("qa-0").Result!=null);
        File.WriteAllText(Path.Combine(output,"before-delete.json"),JsonSerializer.Serialize(new{Meeting=Meeting(),Segments=Segments(),Speakers=repo.GetSpeakersAsync("qa-0").Result,Report=repo.GetLatestReportAsync("qa-0").Result},json));
        Case("DeleteSelectedMeetingCommand / ConfirmAction","Confirm meeting deletion","Meeting, transcript, reports and owned recording directory removed",()=>{Invoke("DeleteSelectedMeetingCommand");Dialog();CloseDialog("ConfirmAction");},()=>repo.GetMeetingAsync("qa-0").Result==null&&repo.GetSegmentsAsync("qa-0").Result.Count==0&&repo.GetLatestReportAsync("qa-0").Result==null&&!Directory.Exists(Path.Combine(data,"recordings","qa-0")));
    }

    void SettingsCases()
    {
        var initialName=AppSettings.LoadOrDefault(Path.Combine(data,"settings.json")).LocalUserDisplayName;
        Case("OpenSettingsCommand","Open modal settings","Modal settings controls present",()=>{Invoke("OpenSettingsCommand");Dialog();screen="SettingsDialog";},()=>Find("LocalNameBox").Current.IsEnabled);
        var language=AppSettings.LoadOrDefault(Path.Combine(data,"settings.json")).ApplicationLanguage;
        Case("SettingsWindow / layout","Capture normal and minimum modal layout","Settings content scrolls at minimum size",()=>{Capture(language+"-settings");var p=(TransformPattern)root.GetCurrentPattern(TransformPattern.Pattern);p.Resize(500,480);Thread.Sleep(250);Capture(language+"-settings-minimum");p.Resize(640,700);});
        foreach(var id in new[]{"LocalNameBox","OpenAiModelBox","InputBudgetBox","OutputBudgetBox"})
        {
            foreach(var value in id.Contains("Budget")?new[]{"2048","","abc","-1","999999999999999999999"}:new[]{"QA Türkçe English","","   ","<invalid> !",new string('x',130)})
                Case(id,"Set normal/invalid input: "+(value.Length>30?"long":value),"Exact input retained before save",()=>Set(id,value),()=>Value(id)==value);
        }
        foreach(var input in new[]{"sk-qa-synthetic-not-a-key","","   ","invalid-credential"})
            Case("OpenAiKeyBox","Set synthetic/empty/whitespace/invalid credential; never read password","Password accepts input without attempting authentication",()=>Set("OpenAiKeyBox",input));
        foreach(var id in new[]{"ModelCombo","RuntimeCombo","PrefLangCombo","MicComboBox"})Case(id,"Select first option","Selection changes without activating device or downloading",()=>Combo(id,0));
        Case("UiGelismisAyarlar","Expand advanced settings","Threshold slider enabled",()=>Expand("UiGelismisAyarlar"),()=>Find("MinSpkSlider").Current.IsEnabled);
        foreach(var id in new[]{"AutoDiarizationCheck","HpfCheck"})Case(id,"Toggle twice","Original checkbox state restored",()=>{Toggle(id);Toggle(id);});
        foreach(var id in new[]{"MaxMinSlider","MinSpkSlider"})
            Case(id,"Set lower/upper bounds; reject out of range","RangeValue respects bounds",()=>{var p=(RangeValuePattern)Find(id).GetCurrentPattern(RangeValuePattern.Pattern);Range(id,p.Current.Minimum);Range(id,p.Current.Maximum);try{Range(id,p.Current.Maximum+100);throw new Exception("Out-of-range accepted");}catch(ArgumentOutOfRangeException){}catch(ArgumentException){}});
        foreach(var id in new[]{"OnCancelDownload","OnCancelDiarizationDownload"})Case(id,"Cancel when idle","No download started",()=>Invoke(id));
        foreach(var id in new[]{"OnDeleteModel","OnDeleteDiarizationModels"})Case(id,"Open delete confirmation and cancel","Settings remains usable",()=>{var previous=root;Invoke(id);Dialog();Invoke("CancelAction");root=previous;screen="SettingsDialog";});
        foreach(var id in new[]{"OnDeleteModel","OnDeleteDiarizationModels"})Case(id,"Confirm deletion of invalid synthetic model sentinels","Only QA sentinel files removed",()=>{
            var directory=Path.Combine(data,"models");Directory.CreateDirectory(directory);
            var paths=id=="OnDeleteModel"?new[]{Path.Combine(directory,"ggml-base.bin")}:MeetingAssistant.Core.Providers.LocalModelManager.DiarizationCatalog.Select(m=>Path.Combine(directory,m.FileName)).ToArray();
            foreach(var path in paths)File.WriteAllText(path,"invalid synthetic QA sentinel");
            var previous=root;Invoke(id);Dialog();Invoke("ConfirmAction");root=previous;screen="SettingsDialog";Wait(()=>paths.All(p=>!File.Exists(p)),"sentinel deletion");
        });
        foreach(var id in new[]{"DownloadButton","DiarizationDownloadButton"})Case(id,"Attempt download in explicit offline session","Local refusal; button re-enabled; no weights downloaded",()=>Invoke(id),()=>Find(id).Current.IsEnabled&&Text().Contains(language=="en-US"?"offline session":"çevrimdışı"));
        Case("OnCancelClick","Cancel changed settings","Stored name unchanged",()=>{Invoke("OnCancelClick");root=main;screen="Settings";},()=>AppSettings.LoadOrDefault(Path.Combine(data,"settings.json")).LocalUserDisplayName==initialName);
        foreach(var pair in new[]{("InputBudgetBox","abc"),("OutputBudgetBox","-1"),("OpenAiModelBox","<invalid>"),("LocalNameBox",new string('x',121))})
        Case(pair.Item1+" / OnSaveClick","Attempt invalid save","Validation dialog; settings file unchanged",()=>{
            var before=File.ReadAllText(Path.Combine(data,"settings.json"));Invoke("OpenSettingsCommand");Dialog();screen="SettingsDialog";var settingsRoot=root;Set(pair.Item1,pair.Item2);Invoke("OnSaveClick");Dialog();Invoke("ConfirmAction");root=settingsRoot;screen="SettingsDialog";if(File.ReadAllText(Path.Combine(data,"settings.json"))!=before)throw new Exception("Invalid settings persisted");Invoke("OnCancelClick");root=main;screen="Settings";
        });
        Case("OnSaveClick","Save normal settings","Settings persisted and modal closes",()=>{Invoke("OpenSettingsCommand");Dialog();screen="SettingsDialog";Set("LocalNameBox","QA Saved İpek");Set("InputBudgetBox","4096");Set("OutputBudgetBox","1024");Invoke("OnSaveClick");root=main;screen="Settings";},()=>AppSettings.LoadOrDefault(Path.Combine(data,"settings.json")).AnalysisInputTokenLimit==4096);
        Deferred("OpenRecordingsFolderCommand","Explorer can forward shell requests to the user's existing desktop broker. Invoking it cannot guarantee the required no-focus-interference boundary; no shell window was opened.");
        Deferred("DownloadButton / DiarizationDownloadButton successful online setup","Offline refusal executed. Successful download/SHA-256 installation needs an explicit setup action; no unnecessary 148+ MB download authorized or performed.");
    }
    bool VerifyExport(string path,string format)
    {
        if(!File.Exists(path))return false;
        if(format=="Markdown") {var text=File.ReadAllText(path);return text.Contains("QA Renamed İğüşöç & budget")&&text.Contains("Budget discussed.")&&text.Contains("segment 44");}
        using var doc=JsonDocument.Parse(File.ReadAllText(path));var r=doc.RootElement;
        return r.GetProperty("schemaVersion").GetString()=="meeting-export-v1"&&r.GetProperty("meeting").GetProperty("title").GetString()=="QA Renamed İğüşöç & budget"&&r.GetProperty("transcript").GetArrayLength()==45&&r.GetProperty("speakers").GetArrayLength()==3&&r.GetProperty("analysisMetadata").GetProperty("modelName").GetString()=="synthetic-fixture";
    }
    void LayoutProbe()
    {
        Nav("NavigateCommand5","Settings");
        for(int i=0;i<2;i++)
        {
            var index=i;var language=i==0?"tr-TR":"en-US";
            Case("ApplicationLanguage / MainWindow layout","Render "+language,"Actual WPF content rendered in selected language",()=>{Combo("ApplicationLanguage",index);Capture(language+"-main");});
            foreach(var page in new[]{("NavigateCommand","Home"),("NavigateCommand2","New"),("NavigateCommand3","History"),("NavigateCommand4","Tasks")})
                Case("Layout."+page.Item2,"Navigate and render "+language,"Page content rendered without overlap for review",()=>{Nav(page.Item1,page.Item2);if(page.Item2=="New")Expand("UiGelismisSecenekler");Capture(language+"-"+page.Item2.ToLowerInvariant());});
            OpenPrimary();
            foreach(var tab in new[]{"UiTranskript","UiKonusmaclar","UiAiRaporu","UiKantlar"})
                Case("Layout."+tab,"Render selected detail tab "+language,"Seeded detail content rendered",()=>{Select(tab);if(tab=="UiAiRaporu")Combo("ReportLanguage",index);Capture(language+"-"+tab);});
            Nav("NavigateCommand5","Settings");
            Case("SettingsWindow layout","Render normal and minimum "+language,"Actual modal WPF content rendered",()=>{Invoke("OpenSettingsCommand");Dialog();screen="SettingsDialog";Capture(language+"-settings");var p=(TransformPattern)root.GetCurrentPattern(TransformPattern.Pattern);p.Resize(500,480);Thread.Sleep(300);Capture(language+"-settings-minimum");Invoke("OnCancelClick");root=main;screen="Settings";});
        }
    }
    void ActiveCancellation()
    {
        Case("CancelProcessingCommand","Cancel real local audio preparation job","Cancellation persisted as Recorded before model inference; no API request",()=>{
            var path=Path.Combine(output,"cancel-preparation.wav");
            var buffer=new byte[32000];for(int i=0;i<16000;i++)System.Buffers.Binary.BinaryPrimitives.WriteInt16LittleEndian(buffer.AsSpan(i*2,2),(short)(3000*Math.Sin(2*Math.PI*440*i/16000)));
            using(var writer=new NAudio.Wave.WaveFileWriter(path,new NAudio.Wave.WaveFormat(16000,16,1)))for(int second=0;second<1200;second++)writer.Write(buffer,0,buffer.Length);
            Nav("NavigateCommand","Home");Invoke("UiSesDosyasYukle");FileDialog(path,false,false);
            Wait(()=>repo.ListMeetingsAsync().Result.Any(m=>m.Title=="cancel-preparation"&&m.Status is MeetingStatus.Encoding or MeetingStatus.Transcribing)&&Find("CancelProcessingCommand").Current.IsEnabled,"active preparation job",120_000);
            Invoke("CancelProcessingCommand");
            Wait(()=>repo.ListMeetingsAsync().Result.Any(m=>m.Title=="cancel-preparation"&&m.Status==MeetingStatus.Recorded&&m.ErrorMessage!=null),"cancellation persisted",60_000);
        },()=>repo.GetAggregateUsageSummaryAsync().Result.TotalAttempts==0,"Real 20-minute synthetic tone fixture; bounded local conversion/preparation; no capture/playback/model download");
    }
    void CloseNativeDialogs()
    {
        for(int i=0;i<5;i++)
        {
            var windows=AutomationElement.RootElement.FindAll(TreeScope.Descendants,new AndCondition(new PropertyCondition(AutomationElement.ProcessIdProperty,app.Id),new PropertyCondition(AutomationElement.ClassNameProperty,"#32770"))).Cast<AutomationElement>().OrderByDescending(e=>e.Current.IsEnabled).ToArray();
            if(windows.Length==0)break;
            Native.PostMessage(new IntPtr(windows[0].Current.NativeWindowHandle),0x0010,IntPtr.Zero,IntPtr.Zero);Thread.Sleep(150);
        }
        root=main;screen="Detail";
    }
    void SelectRow(string listId,bool last=false)
    {
        var list=Find(listId);
        if(last&&list.TryGetCurrentPattern(ScrollPattern.Pattern,out var scroll))((ScrollPattern)scroll).SetScrollPercent(ScrollPattern.NoScroll,100);
        var items=list.FindAll(TreeScope.Descendants,new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.ListItem)).Cast<AutomationElement>().ToArray();
        var item=last?items.Last():items.First();Ensure(item);var selection=(SelectionItemPattern)item.GetCurrentPattern(SelectionItemPattern.Pattern);selection.Select();
        if(!selection.Current.IsSelected||item.Current.IsOffscreen)throw new Exception("List row not selected and visible");
    }
    void CoverageCases()
    {
        Nav("NavigateCommand3","History");
        Case("HistoryList","Select last virtualized meeting row after scrolling","Last row realized, visible and selected",()=>SelectRow("HistoryList",true));
        OpenPrimary();
        Case("TranscriptList","Select last transcript row using ScrollItem/SelectionItem","Last canonical segment visible and selected",()=>SelectRow("TranscriptList",true));
        Select("UiKantlar");
        Case("EvidenceList","Select evidence row","Evidence selection has no playback side effect",()=>SelectRow("EvidenceList"));
        Select("UiAiRaporu");
        GridCase();
        Nav("NavigateCommand4","Tasks");Case("TaskList","Select saved task row","Task selected without changing persisted data",()=>SelectRow("TaskList"));
        Nav("NavigateCommand3","History");Set("HistorySearch","QA Meeting 1");Invoke("OpenMeetingCommand");screen="Detail";
        Case("PlaybackPositionMs","Seek while stopped; check bounds","Position changes without starting playback",()=>{Wait(()=>Find("PlaybackPositionMs").Current.IsEnabled,"playable PCM fixture loaded");var range=(RangeValuePattern)Find("PlaybackPositionMs").GetCurrentPattern(RangeValuePattern.Pattern);Range("PlaybackPositionMs",range.Current.Maximum/2);if(range.Current.Value<=0)throw new Exception("Seek position unchanged");try{Range("PlaybackPositionMs",range.Current.Maximum+1);throw new Exception("Invalid seek accepted");}catch(ArgumentException){}});
        Case("StopPlaybackCommand","Stop paused player","Position reset to zero; no Play action",()=>Invoke("StopPlaybackCommand"),()=>((RangeValuePattern)Find("PlaybackPositionMs").GetCurrentPattern(RangeValuePattern.Pattern)).Current.Value==0);
        Case("MainWindow / Minimize / Maximize / Restore","Change window states on private desktop","Minimized and maximized states observed, then Normal",()=>{var window=(WindowPattern)main.GetCurrentPattern(WindowPattern.Pattern);window.SetWindowVisualState(WindowVisualState.Minimized);Wait(()=>window.Current.WindowVisualState==WindowVisualState.Minimized,"minimized");window.SetWindowVisualState(WindowVisualState.Normal);window.SetWindowVisualState(WindowVisualState.Maximized);Wait(()=>window.Current.WindowVisualState==WindowVisualState.Maximized,"maximized");window.SetWindowVisualState(WindowVisualState.Normal);});
        Nav("NavigateCommand5","Settings");Invoke("OpenSettingsCommand");Dialog();screen="SettingsDialog";
        foreach(var id in new[]{"ModelCombo","RuntimeCombo","PrefLangCombo"})Case(id,"Change selection to another valid option, then restore","Constrained input changes without downloading or device activation",()=>{Combo(id,1);Snapshot();Combo(id,0);});
        Invoke("OnCancelClick");root=main;screen="Settings";
    }
    void GridCase()
    {
        Case("DataGrid#ActionItems / column headers","Inspect read-only action grid and invoke sorting headers","One action row, four columns; sortable header state changes",()=>{
            var grid=root.FindFirst(TreeScope.Descendants,new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.DataGrid));
            var table=(GridPattern)grid.GetCurrentPattern(GridPattern.Pattern);if(table.Current.RowCount!=1||table.Current.ColumnCount!=4)throw new Exception("Unexpected action table shape");
            var headers=grid.FindAll(TreeScope.Descendants,new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.HeaderItem)).Cast<AutomationElement>().Where(h=>!string.IsNullOrWhiteSpace(h.Current.Name)).ToArray();
            Capture("grid-before");
            for(int i=0;i<3;i++)
            {
                var header=headers[i];Ensure(header);Console.WriteLine("Invoke sort header: "+header.Current.Name);((InvokePattern)header.GetCurrentPattern(InvokePattern.Pattern)).Invoke();Thread.Sleep(200);
                Capture("grid-sort-"+i);
                using var doc=JsonDocument.Parse(File.ReadAllText(Path.Combine(output,"grid-sort-"+i+"-render.json")));
                var state=doc.RootElement.GetProperty("DataGridStates")[0];
                if(!state.GetProperty("IsReadOnly").GetBoolean()||state.GetProperty("Columns")[i].GetProperty("Direction").GetString()!="Ascending"||state.GetProperty("Sorts").GetArrayLength()!=1)throw new Exception("Actual WPF sort/read-only state incorrect");
                Snapshot();
            }
        });
    }
    void OwnedDeletionCase()
    {
        OpenPrimary();var directory=Path.Combine(data,"recordings","qa-0");Directory.CreateDirectory(directory);var sentinel=Path.Combine(directory,"qa-owned-sentinel.txt");File.WriteAllText(sentinel,"synthetic QA ownership evidence");
        Case("DeleteSelectedMeetingCommand / CancelAction","Cancel deletion of an existing owned directory","Meeting, report, 45 segments and sentinel preserved",()=>{Invoke("DeleteSelectedMeetingCommand");Dialog();CloseDialog("CancelAction");},()=>File.Exists(sentinel)&&Segments().Count==45&&repo.GetLatestReportAsync("qa-0").Result!=null,"qa-0 selected; real QA-owned directory and sentinel exist");
        Case("DeleteSelectedMeetingCommand / ConfirmAction","Confirm deletion of populated meeting and owned files","Directory, meeting, speakers, segments and report all removed",()=>{Invoke("DeleteSelectedMeetingCommand");Dialog();CloseDialog("ConfirmAction");},()=>!Directory.Exists(directory)&&repo.GetMeetingAsync("qa-0").Result==null&&repo.GetSpeakersAsync("qa-0").Result.Count==0&&Segments().Count==0&&repo.GetLatestReportAsync("qa-0").Result==null,"qa-0 selected; 45 canonical segments, report and existing owned file");
    }
    void RowCases()
    {
        NavigationCases();
        OpenPrimary();Select("UiKonusmaclar");Expand("UiRaporDsKonusmaclar");
        var speakers=repo.GetSpeakersAsync("qa-0").Result.ToArray();
        foreach(var speaker in speakers)
        {
            int Index(){Expand("UiRaporDsKonusmaclar");var editors=root.FindAll(TreeScope.Descendants,new PropertyCondition(AutomationElement.AutomationIdProperty,"DisplayName")).Cast<AutomationElement>().ToArray();return Array.FindIndex(editors,e=>((ValuePattern)e.GetCurrentPattern(ValuePattern.Pattern)).Current.Value==speaker.DisplayName);}
            Case("DisplayName / SaveSpeakerNameCommand / speakerId="+speaker.Id,"Rename this speaker, then restore original name","Both SQLite name changes verified",()=>{var index=Index();Set("DisplayName","QA Name "+speaker.Id,index);Invoke("SaveSpeakerNameCommand",index);Wait(()=>repo.GetSpeakersAsync("qa-0").Result.Single(s=>s.Id==speaker.Id).DisplayName=="QA Name "+speaker.Id,"speaker rename persisted");Set("DisplayName",speaker.DisplayName,index);Invoke("SaveSpeakerNameCommand",index);},()=>repo.GetSpeakersAsync("qa-0").Result.Single(s=>s.Id==speaker.Id).DisplayName==speaker.DisplayName);
            Case("ToggleSpeaker / speakerId="+speaker.Id,"Toggle this speaker exclusion, then restore","Both database flag changes verified",()=>{Invoke("ToggleSpeaker",Index());Wait(()=>repo.GetSpeakersAsync("qa-0").Result.Single(s=>s.Id==speaker.Id).IsFiltered!=speaker.IsFiltered,"speaker flag changed");Invoke("ToggleSpeaker",Index());},()=>repo.GetSpeakersAsync("qa-0").Result.Single(s=>s.Id==speaker.Id).IsFiltered==speaker.IsFiltered);
            Case("MergeSpeakerCommand / speakerId="+speaker.Id,"Open this row's merge confirmation, then cancel","Speaker identities and 45 segments preserved",()=>{Combo("MergeTargetSpeaker",speaker.Id=="sp-0-0"?1:0);Invoke("MergeSpeakerCommand",Index());Dialog();CloseDialog("CancelAction");},()=>repo.GetSpeakersAsync("qa-0").Result.Count==3&&Segments().Count==45);
        }
        Select("UiTranskript");
        var originalSegments=Segments().ToArray();var report=repo.GetLatestReportAsync("qa-0").Result!.ReportJson;
        foreach(var segment in originalSegments)
        {
            Case("AssignSegmentSpeakerCommand / ToggleSegment / segmentId="+segment.Id,"Exercise this row's eligibility, attribution and exclusion toggle","Canonical ID preserved, speaker reassigned, exclusion restored; report unchanged",()=>{
                Set("TranscriptSearchQuery",segment.Text);Wait(()=>Count("TranscriptList")==1,"exact transcript row");
                var enabled=Find("ToggleSegment").Current.IsEnabled;var originalSpeaker=speakers.Single(s=>s.Id==segment.SpeakerId);
                if(enabled!=( !segment.IsFiller&&!originalSpeaker.IsFiltered))throw new Exception("Wrong row eligibility");
                if(!enabled){try{Invoke("ToggleSegment");throw new Exception("Disabled exclusion invoked");}catch(ElementNotEnabledException){}}
                var target=segment.SpeakerId=="sp-0-0"?"sp-0-1":"sp-0-0";var name=speakers.Single(s=>s.Id==target).DisplayName;
                Set("ManualSpeakerName",name);Invoke("AssignSegmentSpeakerCommand");Wait(()=>Segments().Single(s=>s.Id==segment.Id).SpeakerId==target,"row attribution persisted");
                if(!segment.IsFiller){Wait(()=>Find("ToggleSegment").Current.IsEnabled,"attributed row eligible");Invoke("ToggleSegment");Wait(()=>Segments().Single(s=>s.Id==segment.Id).IsExcludedFromReport!=segment.IsExcludedFromReport,"row exclusion changed");Invoke("ToggleSegment");}
                if(Segments().Single(s=>s.Id==segment.Id).IsExcludedFromReport!=segment.IsExcludedFromReport)throw new Exception("Row exclusion not restored");
                if(repo.GetLatestReportAsync("qa-0").Result!.ReportJson!=report)throw new Exception("Manual edit rewrote saved report");
            },()=>Segments().Count==45&&repo.GetAggregateUsageSummaryAsync().Result.TotalAttempts==0,$"Canonical row id={segment.Id}; filler={segment.IsFiller}; original exclusion={segment.IsExcludedFromReport}");
        }
    }
    void NavigationCases()
    {
        foreach(var meeting in repo.ListMeetingsAsync().Result)
            Case("OpenMeetingCommand / meetingId="+meeting.Id,"Open this representative meeting row","Correct editor and page heading loaded; exports enabled",()=>{Nav("NavigateCommand3","History");Set("HistorySearch",meeting.Title);Invoke("OpenMeetingCommand");screen="Detail";},()=>Value("EditTitleBox")==meeting.Title&&Find("SelectedMeetingHeading").Current.Name==meeting.Title&&Find("ExportJsonCommand").Current.IsEnabled,"Seeded meeting "+meeting.Id+"; persisted status="+meeting.Status);
    }
    void InstallCachedModel(AppSettings settings)
    {
        var model=MeetingAssistant.Core.Providers.LocalModelManager.Catalog.Single(m=>m.Id=="base");
        var source=Path.GetFullPath(Path.Combine(Environment.CurrentDirectory,".tmp","models","ggml-base.bin"));
        using var input=File.OpenRead(source);var digest=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(input));
        if(input.Length!=model.Bytes||!digest.Equals(model.Sha256,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("Cached base model SHA-256 mismatch.");
        Directory.CreateDirectory(settings.ModelsDirectory);var destination=Path.Combine(settings.ModelsDirectory,"ggml-base.bin");
        var linked=Native.CreateHardLink(destination,source,IntPtr.Zero);if(!linked)File.Copy(source,destination);
        File.WriteAllText(Path.Combine(output,"model-setup.json"),JsonSerializer.Serialize(new{Model=model.Id,Bytes=model.Bytes,Sha256=digest,HardLink=linked,NetworkDownloads=0,Threads=2,Runtime="cpu",Fixture=".tmp/fixtures/jfk.wav",Provenance="docs/SPRINT_3_1_IMPLEMENTATION_REPORT.md"},json));
    }
    void InferenceCases()
    {
        var fixture=Path.GetFullPath(Path.Combine(Environment.CurrentDirectory,".tmp","fixtures","jfk.wav"));
        Case("PrefLangCombo / OnSaveClick","Persist English recognition language through actual settings dialog","Preference saved as en before importing",()=>{Nav("NavigateCommand5","Settings");Invoke("OpenSettingsCommand");Dialog();screen="SettingsDialog";Combo("PrefLangCombo",1);Combo("PrefLangCombo",2);Invoke("OnSaveClick");root=main;screen="Settings";Nav("NavigateCommand","Home");},()=>AppSettings.LoadOrDefault(Path.Combine(data,"settings.json")).PreferredLanguage=="en");
        var watch=Stopwatch.StartNew();
        Case("UiSesDosyasYukle / Whisper.NET local inference","Import public-domain JFK fixture via real OpenFileDialog","Real CPU inference persists canonical transcript containing reference words",()=>{
            Invoke("UiSesDosyasYukle");FileDialog(fixture,false);
            Wait(()=>repo.ListMeetingsAsync().Result.Any(m=>m.Title=="jfk"&&m.Status==MeetingStatus.TranscriptReady),"actual local inference",90_000);
            var meeting=repo.ListMeetingsAsync().Result.Single(m=>m.Title=="jfk");var segments=repo.GetSegmentsAsync(meeting.Id).Result;
            var text=string.Join(" ",segments.Select(s=>s.Text));if(!text.Contains("country",StringComparison.OrdinalIgnoreCase)||!text.Contains("Americans",StringComparison.OrdinalIgnoreCase))throw new Exception("Native inference reference words missing");
            if(meeting.TranscriptSource!=TranscriptSourceMode.AsyncRefined||segments.Count==0||meeting.PreferredLanguage!="en")throw new Exception("Canonical transcript or recognition language not persisted");
        },()=>repo.GetAggregateUsageSummaryAsync().Result.TotalAttempts==0,"SHA-256-verified existing base weights; CPU only, 2 threads; existing public fixture; isolated data; credentials disabled");
        var stored=repo.ListMeetingsAsync().Result.FirstOrDefault(m=>m.Title=="jfk");
        var transcript=stored==null?Array.Empty<TranscriptSegment>():repo.GetSegmentsAsync(stored.Id).Result.ToArray();
        File.WriteAllText(Path.Combine(output,"inference-evidence.json"),JsonSerializer.Serialize(new{ElapsedMs=watch.ElapsedMilliseconds,AppCpuMs=app.TotalProcessorTime.TotalMilliseconds,PeakWorkingSetBytes=app.PeakWorkingSet64,AudioDurationMs=stored?.DurationMs,Meeting=stored,Segments=transcript,ApiAttempts=repo.GetAggregateUsageSummaryAsync().Result.TotalAttempts,NetworkModelDownloads=0,Runtime="cpu",Threads=2},json));
        Case("TranscriptSearchQuery / real canonical transcript","Search actual inferred text","Country reference visible in actual application",()=>Set("TranscriptSearchQuery","country"),()=>Count("TranscriptList")>0);
        Case("RunOrRefreshAnalysisCommand / explicit offline boundary","Request report after real local transcription","No API attempt or report is created",()=>Invoke("RunOrRefreshAnalysisCommand"),()=>stored!=null&&repo.GetAnalysisAttemptsAsync(stored.Id).Result.Count==0&&repo.GetLatestReportAsync(stored.Id).Result==null);
        Capture("real-local-transcript");
    }
    void SeedBoundaries(AppSettings settings)
    {
        new DpapiSecretStore(settings).Save(new ApiSecrets("qa-synthetic-original"));
        var dir=Path.Combine(settings.RecordingsDirectory,"qa-dual");Directory.CreateDirectory(dir);
        var tracks=new List<RecordedTrackMetadata>();
        foreach(var channel in new[]{AudioChannelKind.RemoteLoopback,AudioChannelKind.LocalMic})
        {
            var pcm=Path.Combine(dir,channel+".pcm");var meta=Path.ChangeExtension(pcm,".meta.json");File.WriteAllBytes(pcm,new byte[32000]);
            File.WriteAllText(meta,JsonSerializer.Serialize(new PcmTrackMeta(channel,16000,1,16,0,Stopwatch.Frequency)));
            tracks.Add(new(channel,pcm,meta,null,16000,1,16,0,16000));
        }
        repo.UpsertMeetingAsync(new(){Id="qa-dual",Title="QA Dual WAV",Status=MeetingStatus.TranscriptReady,TranscriptSource=TranscriptSourceMode.AsyncRefined,AudioTracksJson=JsonSerializer.Serialize(tracks)}).GetAwaiter().GetResult();
        File.WriteAllText(Path.Combine(output,"boundary-setup.json"),JsonSerializer.Serialize(new{AdditionalMeetings=1,Channels=2,SyntheticEncryptedCredential=true},json));
    }
    void BoundaryCases()
    {
        Nav("NavigateCommand3","History");Set("HistorySearch","QA Dual WAV");Invoke("OpenMeetingCommand");screen="Detail";
        Case("ExportRecordedWavCommand / native Cancel / dual tracks","Cancel both native WAV save dialogs","No WAV output and no false missing-audio warning",()=>{Invoke("ExportRecordedWavCommand");Dialog();CloseNativeDialogs();Thread.Sleep(200);CloseNativeDialogs();},()=>!Text().Contains(MeetingAssistant.Core.Localization.AppText.Get("Message135","tr-TR"))&&Directory.GetFiles(Path.Combine(data,"recordings","qa-dual"),"*.wav").Length==0);
        Case("ExportRecordedWavCommand / dual tracks","Save both PCM channels through successive native dialogs","Both requested RIFF files created without opening Explorer",()=>{Invoke("ExportRecordedWavCommand");FileDialog(Path.Combine(output,"remote.wav"),true);FileDialog(Path.Combine(output,"microphone.wav"),true);},()=>new[]{"remote.wav","microphone.wav"}.All(f=>File.Exists(Path.Combine(output,f))&&System.Text.Encoding.ASCII.GetString(File.ReadAllBytes(Path.Combine(output,f)),0,4)=="RIFF"));
        var secretPath=Path.Combine(data,"secrets.dpapi");
        string Digest()=>Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(secretPath)));
        void Settings(Action edit){Nav("NavigateCommand5","Settings");Invoke("OpenSettingsCommand");Dialog();screen="SettingsDialog";edit();Invoke("OnSaveClick");root=main;screen="Settings";}
        var before=Digest();
        Case("OpenAiKeyBox / blank offline Save","Save unrelated preference with an existing synthetic encrypted key","Existing ciphertext preserved byte for byte",()=>Settings(()=>Set("LocalNameBox","QA Credential Boundary")),()=>Digest()==before,"Existing QA-only encrypted synthetic credential; offline discovery disabled");
        Case("OpenAiKeyBox / explicit replacement","Save a synthetic replacement key using the real password field","DPAPI decrypts to synthetic replacement; plaintext absent from disk bytes",()=>Settings(()=>Set("OpenAiKeyBox","qa-synthetic-replacement")),()=>{
            var encrypted=File.ReadAllBytes(secretPath);if(System.Text.Encoding.UTF8.GetString(encrypted).Contains("qa-synthetic-replacement"))return false;
            var plain=System.Security.Cryptography.ProtectedData.Unprotect(encrypted,null,System.Security.Cryptography.DataProtectionScope.CurrentUser);
            try{using var doc=JsonDocument.Parse(plain);return doc.RootElement.GetProperty("OpenAiApiKey").GetString()=="qa-synthetic-replacement";}finally{System.Security.Cryptography.CryptographicOperations.ZeroMemory(plain);}
        },"Synthetic QA password only; no authentication or paid request");
        before=Digest();
        Case("OpenAiKeyBox / whitespace Save","Save whitespace password after synthetic replacement","Existing encrypted replacement preserved; no API request",()=>Settings(()=>Set("OpenAiKeyBox","   ")),()=>Digest()==before&&repo.GetAggregateUsageSummaryAsync().Result.TotalAttempts==0);
    }
    void CaptureProtocolCase()
    {
        Case("Diagnostic rendering / atomic file protocol","Render 20 sequential request IDs with atomic replacement","20 distinct PNGs and matching acknowledgments; no sharing violations",()=>{for(int i=0;i<20;i++)Capture("protocol-"+i);},()=>Directory.GetFiles(output,"protocol-*.png").Length==20);
        Nav("NavigateCommand5","Settings");
        Case("MainWindow / layout","Resize to minimum, capture, restore, maximize and restore","Minimum main layout rendered; final normal state",()=>{var transform=(TransformPattern)main.GetCurrentPattern(TransformPattern.Pattern);try{transform.Resize(680,480);Thread.Sleep(300);Capture("tr-minimum-main");}finally{transform.Resize(1280,820);}var window=(WindowPattern)main.GetCurrentPattern(WindowPattern.Pattern);window.SetWindowVisualState(WindowVisualState.Maximized);window.SetWindowVisualState(WindowVisualState.Normal);});
    }
    void ValidationCases()
    {
        Nav("NavigateCommand5","Settings");
        for(int i=0;i<2;i++)
        {
            Combo("ApplicationLanguage",i);var language=i==0?"tr-TR":"en-US";
            Case("InputBudgetBox / validation dialog / "+language,"Submit nonnumeric budget and inspect localized feedback","Localized settings title/body; no partial save",()=>{
                var before=File.ReadAllText(Path.Combine(data,"settings.json"));Invoke("OpenSettingsCommand");Dialog();var settingsRoot=root;Set("InputBudgetBox","abc");Invoke("OnSaveClick");Dialog();
                if(root.Current.Name!=MeetingAssistant.Core.Localization.AppText.Get("SettingsTitle",language)||Find("MessageText").Current.Name!=MeetingAssistant.Core.Localization.AppText.Get("Settings.InvalidInput",language))throw new Exception("Wrong validation dialog localization");
                Capture(language+"-validation");Invoke("ConfirmAction");root=settingsRoot;screen="SettingsDialog";if(File.ReadAllText(Path.Combine(data,"settings.json"))!=before)throw new Exception("Invalid budget partially persisted");Invoke("OnCancelClick");root=main;screen="Settings";
            });
        }
    }
}
