using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
namespace UniversalServerManager;

internal static class CleanupScriptRules
{
    public const int MaxBytes=8192;
    public static string Normalize(string text)
    {
        var body=text.Replace("\r\n","\n").Replace('\r','\n').TrimStart('\uFEFF');
        if(string.IsNullOrWhiteSpace(body)||body.Any(c=>char.IsControl(c)&&c!='\n'&&c!='\t')||Encoding.UTF8.GetByteCount(body)>MaxBytes)
            throw new ArgumentException("Use nonempty UTF-8 Bash text, up to 8 KiB, without binary characters.");
        return body;
    }
    public static CleanupScript Create(string title,string body,string? id=null)
    {
        title=title.Trim();
        if(title.Length is <1 or >80||title.Any(char.IsControl))throw new ArgumentException("Enter a title of 1–80 characters.");
        return new(id??Guid.NewGuid().ToString("N"),title,Normalize(body));
    }
    internal static void SmokeTest()
    {
        var script=Create("Quick clean","echo test\r\n");
        if(script.Body!="echo test\n")throw new InvalidOperationException("Script normalization failed");
        var scoped=script with{TargetHost="example.invalid",TargetPort=22,RequiresElevation=true};
        var allowed=new Server{Host="example.invalid",Port=22};
        var other=new Server{Host="other.invalid",Port=22};
        if(!scoped.AppliesTo(allowed)||scoped.AppliesTo(other)||!script.AppliesTo(other))throw new InvalidOperationException("Script target scope failed");
        allowed.Port=2222;if(scoped.AppliesTo(allowed))throw new InvalidOperationException("Script port scope failed");
        var restored=System.Text.Json.JsonSerializer.Deserialize<CleanupScript>(System.Text.Json.JsonSerializer.Serialize(scoped));
        if(restored!=scoped)throw new InvalidOperationException("Scoped script persistence failed");
        foreach(var bad in new[]{"","a\0b",new string('x',MaxBytes+1)})
        {
            bool rejected=false;try{Normalize(bad);}catch(ArgumentException){rejected=true;}
            if(!rejected)throw new InvalidOperationException("Invalid script accepted");
        }
    }
}

internal sealed class CleanScriptsDialog : Window
{
    readonly StateStore store;
    readonly Server server;
    readonly Func<CleanupScript,bool,Task<string>> execute;
    readonly StackPanel library=new();
    readonly TextBox titleField=new(){MaxLength=80,Margin=new Thickness(0,5,0,12)};
    readonly TextBox bodyField=new(){AcceptsReturn=true,AcceptsTab=true,TextWrapping=TextWrapping.NoWrap,FontFamily=new FontFamily("Consolas"),FontSize=13,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Auto,MinHeight=160};
    readonly TextBlock notice=new(){TextWrapping=TextWrapping.Wrap,Foreground=AppAppearance.Muted,Margin=new Thickness(0,8,0,8)};
    readonly TextBox output=new(){IsReadOnly=true,TextWrapping=TextWrapping.Wrap,FontFamily=new FontFamily("Consolas"),FontSize=12,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,MinHeight=90,MaxHeight=150};
    readonly CheckBox elevate=new(){Content="Use configured privilege escalation",Margin=new Thickness(0,10,0,10)};
    readonly StackPanel editor=new();
    readonly WrapPanel tools=new();
    string? selected;
    bool busy;
    public CleanScriptsDialog(Window owner,StateStore store,Server server,Func<CleanupScript,bool,Task<string>> execute)
    {
        this.store=store;this.server=server;this.execute=execute;
        Owner=owner;Icon=AppAppearance.Logo;Title="Clean · "+server.Name;
        Width=Math.Min(920,SystemParameters.WorkArea.Width-40);Height=Math.Min(760,SystemParameters.WorkArea.Height-40);
        var root=new DockPanel{Margin=new Thickness(24,10,24,24)};
        var header=new StackPanel{Margin=new Thickness(0,0,0,14)};
        header.Children.Add(Label("Cleanup scripts",24,true));
        header.Children.Add(Label(server.Name+" · "+server.Host+" · "+server.User,13));
        header.Children.Add(Label("Server-specific library · Click a title to edit. Older shared scripts remain visible; new scripts are restricted to this host.",12));
        DockPanel.SetDock(header,Dock.Top);root.Children.Add(header);
        var layout=new Grid();
        layout.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(220)});
        layout.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star)});
        var left=new DockPanel{Margin=new Thickness(0,0,14,0)};
        var libraryButtons=new WrapPanel();
        libraryButtons.Children.Add(ActionButton("+ New",()=>Choose(null)));
        libraryButtons.Children.Add(ActionButton("Upload",Import));
        DockPanel.SetDock(libraryButtons,Dock.Top);left.Children.Add(libraryButtons);
        left.Children.Add(new ScrollViewer{Content=library,VerticalScrollBarVisibility=ScrollBarVisibility.Auto});
        layout.Children.Add(new Border{Background=AppAppearance.Surface,CornerRadius=new CornerRadius(18),BorderBrush=AppAppearance.Border,BorderThickness=new Thickness(1),Padding=new Thickness(12),Child=left,Margin=new Thickness(0,0,12,0)});
        var right=new ScrollViewer{VerticalScrollBarVisibility=ScrollBarVisibility.Auto,Content=editor};
        Grid.SetColumn(right,1);layout.Children.Add(right);
        editor.Children.Add(Label("Script title",12));editor.Children.Add(titleField);
        editor.Children.Add(Label("Bash script",12));editor.Children.Add(bodyField);
        editor.Children.Add(Label("Do not include passwords, tokens or other secrets. Scripts stay on this PC; they are not uploaded to GitHub.",12));
        elevate.IsEnabled=server.Elevation!="None";editor.Children.Add(elevate);
        tools.Children.Add(ActionButton("Save",()=>SaveDraft()));
        tools.Children.Add(ActionButton("Delete",Delete));
        var run=ActionButton("Run script",()=>{});run.Background=AppAppearance.Accent;run.Foreground=AppAppearance.AccentInk;
        run.Click+=async(_,_)=>await Run();tools.Children.Add(run);
        editor.Children.Add(tools);editor.Children.Add(notice);
        editor.Children.Add(Label("Execution output",12));editor.Children.Add(output);
        root.Children.Add(layout);GlassChrome.Attach(this,root);
        Closing+=(_,e)=>{if(busy){e.Cancel=true;return;}if(!CanDiscard())e.Cancel=true;};
        Load(Available().FirstOrDefault());
        RenderLibrary();
    }
    static TextBlock Label(string text,double size,bool bold=false)=>new(){Text=text,FontSize=size,FontWeight=bold?FontWeights.SemiBold:FontWeights.Normal,Foreground=bold?AppAppearance.Ink:AppAppearance.Muted,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,5)};
    static Button ActionButton(string title,Action click)
    {
        var b=new Button{Content=title,Margin=new Thickness(0,0,6,6)};b.Click+=(_,_)=>click();return b;
    }
    IEnumerable<CleanupScript> Available()=>store.Data.CleanupScripts.Where(s=>s.AppliesTo(server));
    CleanupScript? Current()=>Available().FirstOrDefault(s=>s.Id==selected);
    bool Dirty()
    {
        var old=Current();return titleField.Text!=(old?.Title??"")||bodyField.Text.Replace("\r\n","\n")!=(old?.Body??"");
    }
    bool CanDiscard()=>!Dirty()||GlassDialog.Show(this,"Discard unsaved changes to the current script?","Unsaved script",MessageBoxButton.YesNo,MessageBoxImage.Warning)==MessageBoxResult.Yes;
    void Choose(CleanupScript? script)
    {
        if(busy||script?.Id==selected&&selected!=null||!CanDiscard())return;
        Load(script);RenderLibrary();
    }
    void Load(CleanupScript? script)
    {
        selected=script?.Id;titleField.Text=script?.Title??"";bodyField.Text=script?.Body??"";
        elevate.IsChecked=script?.RequiresElevation==true&&server.Elevation!="None";output.Clear();
        notice.Text=script==null?"Upload a .sh or .txt file, or enter your first script here.":(script.ReviewOnly?"Reference only. ":"")+(script.TargetHost.Length>0?"Restricted to "+script.TargetHost+":"+script.TargetPort+". ":"")+script.Notes;
    }
    void RenderLibrary()
    {
        library.Children.Clear();
        if(!Available().Any())library.Children.Add(Label("No scripts for this server yet",13));
        foreach(var script in Available())
        {
            var b=ActionButton(script.Title,()=>Choose(script));b.HorizontalContentAlignment=HorizontalAlignment.Left;b.ToolTip="Edit "+script.Title;
            if(script.Id==selected)b.Background=AppAppearance.Selected;
            library.Children.Add(b);
        }
        library.IsEnabled=!busy;
    }
    bool SaveDraft()
    {
        if(busy)return false;
        try
        {
            var old=Current();var draft=CleanupScriptRules.Create(titleField.Text,bodyField.Text,old?.Id);
            var script=old==null?draft with{TargetHost=server.Host,TargetPort=server.Port}:old with{Title=draft.Title,Body=draft.Body};
            if(old==null&&store.Data.CleanupScripts.Count>=100)throw new InvalidOperationException("The library supports up to 100 scripts.");
            var index=old==null?-1:store.Data.CleanupScripts.IndexOf(old);
            if(index<0)store.Data.CleanupScripts.Add(script);else store.Data.CleanupScripts[index]=script;
            var enabled=store.Data.Servers.Where(s=>s.RunbookScheduleEnabled&&script.AppliesTo(s)).ToArray();foreach(var s in enabled)s.RunbookScheduleEnabled=false;
            try{store.Save();}
            catch{if(index<0)store.Data.CleanupScripts.Remove(script);else store.Data.CleanupScripts[index]=old!;foreach(var s in enabled)s.RunbookScheduleEnabled=true;throw;}
            selected=script.Id;titleField.Text=script.Title;bodyField.Text=script.Body;RenderLibrary();notice.Text="Saved locally. "+script.Notes;return true;
        }
        catch(Exception e){notice.Text=e.Message;return false;}
    }
    void Import()
    {
        if(busy||!CanDiscard())return;
        var picker=new Microsoft.Win32.OpenFileDialog{Title="Upload local Bash scripts",Filter="Bash and text scripts (*.sh;*.txt)|*.sh;*.txt",Multiselect=true,CheckFileExists=true};
        if(picker.ShowDialog(this)!=true)return;
        var added=new List<CleanupScript>();int rejected=0;
        foreach(string path in picker.FileNames)
        {
            if(store.Data.CleanupScripts.Count+added.Count>=100){rejected++;continue;}
            try
            {
                using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
                if(stream.Length>CleanupScriptRules.MaxBytes+3)throw new InvalidDataException();
                using var reader=new StreamReader(stream,new UTF8Encoding(false,true),detectEncodingFromByteOrderMarks:false);
                added.Add(CleanupScriptRules.Create(Path.GetFileNameWithoutExtension(path),reader.ReadToEnd()) with{TargetHost=server.Host,TargetPort=server.Port});
            }
            catch{rejected++;}
        }
        if(added.Count==0){notice.Text="No valid scripts imported. Use UTF-8 Bash text (up to 8 KiB).";return;}
        store.Data.CleanupScripts.AddRange(added);
        var enabled=store.Data.Servers.Where(s=>s.RunbookScheduleEnabled&&added.Any(x=>x.AppliesTo(s))).ToArray();foreach(var s in enabled)s.RunbookScheduleEnabled=false;
        try{store.Save();}
        catch{foreach(var script in added)store.Data.CleanupScripts.Remove(script);foreach(var s in enabled)s.RunbookScheduleEnabled=true;notice.Text="Unable to save imported scripts.";return;}
        Load(added[0]);RenderLibrary();notice.Text=$"Imported {added.Count} script(s). Skipped {rejected}. Nothing has been executed.";
    }
    void Delete()
    {
        if(busy||Current() is not CleanupScript script)return;
        if(GlassDialog.Show(this,"Delete the locally saved script “"+script.Title+"” and discard any edits?","Delete script",MessageBoxButton.YesNo,MessageBoxImage.Warning)!=MessageBoxResult.Yes)return;
        int index=store.Data.CleanupScripts.IndexOf(script);store.Data.CleanupScripts.RemoveAt(index);
        try{store.Save();}catch{store.Data.CleanupScripts.Insert(index,script);notice.Text="Unable to delete script.";return;}
        Load(Available().FirstOrDefault());RenderLibrary();
    }
    async Task Run()
    {
        if(busy)return;
        var script=Current();
        if(script==null||Dirty()){notice.Text="Save the script and review its contents before running.";return;}
        if(script.ReviewOnly){notice.Text="Reference only: complete the prerequisites manually. This entry cannot execute.";return;}
        bool privileged=elevate.IsChecked==true;
        if(script.RequiresElevation&&(!privileged||server.Elevation=="None")){notice.Text="This script requires configured privilege escalation. Configure it on the server and select the checkbox.";return;}
        if(GlassDialog.Show(this,"Run “"+script.Title+"” on "+server.Name+" ("+server.Host+") as "+(privileged?server.ElevationUser:server.User)+"? The displayed script may permanently alter or delete data. Confirm you have reviewed it, satisfied its prerequisites, and are authorized to run it.\n\n"+script.Notes,"Run cleanup script",MessageBoxButton.YesNo,MessageBoxImage.Warning)!=MessageBoxResult.Yes)return;
        busy=true;editor.IsEnabled=false;library.IsEnabled=false;notice.Text="Running on "+server.Name+"…";output.Clear();
        try{output.Text=await execute(script,privileged);notice.Text="Execution finished. See output and History for the result.";}
        catch(Exception e){notice.Text="Execution failed.";output.Text=e.Message;}
        finally{busy=false;editor.IsEnabled=true;elevate.IsEnabled=server.Elevation!="None";RenderLibrary();}
    }
}
