using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
namespace UniversalServerManager;

public sealed class MainWindow : Window
{
    readonly StateStore store;
    State Data => store.Data;
    readonly IServerAdapter adapter = new LinuxAdapter();
    readonly StackPanel body = new();
    readonly TextBlock message = new() { TextWrapping = TextWrapping.Wrap };
    readonly DispatcherTimer timer = new() { Interval = ScheduleClock.Heartbeat };
    readonly ScheduleClock scheduleClock=new();
    bool powerEventsAttached;
    int activeCycleGeneration;
    readonly CancellationTokenSource closing = new();
    readonly HashSet<string> running = new();
    readonly SemaphoreSlim slots = new(5);
    bool refreshing,scheduleRunning;
    string scheduleStatus="No scheduled cycle yet";
    int scheduleDone,scheduleTotal;
    bool bulkRunning;
    readonly HashSet<string> bulkSelected = new();
    string bulkAction = "scan";
    int bulkDone, bulkTotal;
    string bulkSummary = "";
    bool checkingUpdate, installingUpdate;
    NativeRelease? availableUpdate;
    readonly DispatcherTimer updateTimer = new() { Interval = TimeSpan.FromMinutes(30) };
    readonly Button updateButton = new() { Content = "Check for updates" };
    bool editingServer,cleanDialogOpen;
    readonly DispatcherTimer appearanceTimer = new() { Interval = TimeSpan.FromSeconds(2) };
    readonly Dictionary<string,Button> themeButtons = new();
    readonly Dictionary<string,Button> navButtons = new();
    string page = "Overview", search = "", filter = "All", lastOutput = "";
    string? target;
    string action = "health";
    static readonly string[] Environments = ["Development", "Testing", "Staging", "Production", "Personal", "Custom"];
    static readonly Dictionary<string,string> Actions = new() { ["health"]="Complete health check", ["disk"]="Disk · df -h", ["inodes"]="Inodes · df -i", ["ram"]="RAM · free -h", ["docker"]="Docker disk usage", ["logs"]="Inspect large logs", ["journal"]="Journal disk usage", ["prune"]="Docker build cache cleanup", ["scan"]="Scan disk / largest root directories", ["oldlogs"]="Inspect logs older than 30 days", ["dockerfs"]="Docker filesystem usage" };
    static readonly Brush Gray = AppAppearance.Muted, Green = AppAppearance.Success, Amber = AppAppearance.Warning, Red = AppAppearance.Danger, Ink = AppAppearance.Ink, BorderColor = AppAppearance.Border;
    static Brush Brush(string hex) => new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
    public MainWindow(StateStore store,bool smokeMode=false)
    {
        this.store = store;
        Data.Theme = AppAppearance.Normalize(Data.Theme); AppAppearance.Apply(Data.Theme);
        Icon = AppAppearance.Logo;
        Title = "Universal Server Manager";
        Width = Math.Min(1240,SystemParameters.WorkArea.Width-60); Height = Math.Min(860,SystemParameters.WorkArea.Height-60); MinWidth = Math.Min(500,Width); MinHeight = Math.Min(360,Height);
        FontFamily = new FontFamily("Segoe UI"); FontSize = 14; Foreground = Ink;
        Background = AppAppearance.Canvas;
        var root = new StackPanel{HorizontalAlignment=HorizontalAlignment.Stretch};
        var viewport=new ScrollViewer{Content=root,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,HorizontalContentAlignment=HorizontalAlignment.Stretch};
        GlassChrome.Attach(this,viewport,true);
        var header = new StackPanel { Margin = new Thickness(28,10,28,14),HorizontalAlignment=HorizontalAlignment.Stretch };
        root.Children.Add(header);
        var title = new DockPanel();
        updateButton.Click += async (_,_) => await UpdateClicked();
        DockPanel.SetDock(updateButton,Dock.Right); title.Children.Add(updateButton);
        var titleText = new StackPanel { VerticalAlignment=VerticalAlignment.Center };
        titleText.Children.Add(Text("Universal Server Manager",28,true));
        titleText.Children.Add(Text("Server operations · v" + Assembly.GetExecutingAssembly().GetName().Version?.ToString(3),12,false,Gray));
        title.Children.Add(titleText); header.Children.Add(title);
        var nav = new WrapPanel{HorizontalAlignment=HorizontalAlignment.Center};
        foreach(var name in new[]{"Overview","Maintenance","Disk Cleanup","Schedules","History","Settings"})
        {
            var b=Button(name,()=>{page=name;Render();});
            b.Margin=new Thickness(3);navButtons[name]=b;nav.Children.Add(b);
        }
        header.Children.Add(new Border{Background=AppAppearance.Surface,BorderBrush=BorderColor,BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(18),Padding=new Thickness(5),Child=nav,HorizontalAlignment=HorizontalAlignment.Center,Margin=new Thickness(0,18,0,8)});
        message.Foreground = Amber; message.TextAlignment=TextAlignment.Center;message.Margin=new Thickness(0,2,0,0);header.Children.Add(message);
        body.Margin=new Thickness(28,0,28,24);body.HorizontalAlignment=HorizontalAlignment.Stretch;root.Children.Add(body);
        timer.Tick += async (_,_) => {
            var now=DateTimeOffset.UtcNow;scheduleClock.Observe(now,scheduleRunning);
            if(scheduleClock.IsDue(now))await RefreshAll(true);
        };
        Loaded += async (_,_) => { if(smokeMode)return; appearanceTimer.Start(); updateTimer.Start();
            Microsoft.Win32.SystemEvents.PowerModeChanged+=PowerModeChanged;powerEventsAttached=true;
            scheduleClock.Reset(DateTimeOffset.UtcNow,Data.ScheduleMinutes);if(Data.ScheduleEnabled)timer.Start();await CheckUpdate(false); };
        appearanceTimer.Tick += (_,_) => { if(Data.Theme=="System" && AppAppearance.Apply(Data.Theme)) RefreshThemeButtons(); };
        updateTimer.Tick += async (_,_) => await CheckUpdate(false);
        Closed += (_,_) => { if(powerEventsAttached){Microsoft.Win32.SystemEvents.PowerModeChanged-=PowerModeChanged;powerEventsAttached=false;}timer.Stop(); updateTimer.Stop(); appearanceTimer.Stop(); closing.Cancel(); };
        SizeChanged+=(_,_)=>{
            bool compact=ActualWidth<780;
            header.Margin=compact?new Thickness(12,10,12,10):new Thickness(28,10,28,14);
            body.Margin=compact?new Thickness(12,0,12,16):new Thickness(28,0,28,24);
            titleText.Children[0].SetValue(TextBlock.FontSizeProperty,compact?20.0:26.0);
        };
        Render();
    }
    static TextBlock Text(string text,double size=14,bool bold=false,Brush? color=null) => new(){Text=text, FontSize=size, FontWeight=bold?FontWeights.SemiBold:FontWeights.Normal, Foreground=color??Ink, TextWrapping=TextWrapping.Wrap, VerticalAlignment=VerticalAlignment.Center};
    static StackPanel Row() => new(){Orientation=Orientation.Horizontal};
    static Button Button(string title, Action click)
    {
        var b = new Button{Content=title,Padding=new Thickness(14,8,14,8),Margin=new Thickness(0,0,8,4)}; b.Click += (_,_)=>click(); return b;
    }
    static Button AsyncButton(string title, Func<Task> click)
    {
        var b = new Button{Content=title,Padding=new Thickness(12,7,12,7),Margin=new Thickness(0,0,8,0)};
        b.Click += async (_,_) => { b.IsEnabled=false; try {await click();} finally {b.IsEnabled=true;} };
        return b;
    }
    static StackPanel Card(StackPanel parent)
    {
        var p = new StackPanel();
        parent.Children.Add(new Border{Background=AppAppearance.Surface,BorderBrush=BorderColor,BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(22),Padding=new Thickness(24),Margin=new Thickness(0,0,0,16),Child=p});
        return p;
    }
    static void Heading(StackPanel p,string name) {var t=Text(name,21,true);t.Margin=new Thickness(0,0,0,12);p.Children.Add(t);}
    static void Note(StackPanel p,string note) {var t=Text(note,12,false,Gray); t.Margin=new Thickness(0,10,0,4);p.Children.Add(t);}
    static void Line(StackPanel p) => p.Children.Add(new Border{Height=1,Background=BorderColor,Margin=new Thickness(0,14,0,12)});
    static Grid Columns(int n) { var g=new Grid();for(int i=0;i<n;i++)g.ColumnDefinitions.Add(new ColumnDefinition());return g;}
    static void Put(Grid g, UIElement item,int col){Grid.SetColumn(item,col);g.Children.Add(item);}
    static ComboBox Combo(IEnumerable<string> choices,string current)
    {
        var c=new ComboBox{ItemsSource=choices.ToArray(),SelectedItem=current,Margin=new Thickness(0,4,8,8)};return SizeDropdown(c);
    }
    static ComboBox SizeDropdown(ComboBox c)
    {
        // Set dimensions locally; never override the native theme style/template.
        c.MinWidth=170;c.MinHeight=44;c.FontSize=14;
        c.Padding=new Thickness(12,8,12,8);
        c.VerticalContentAlignment=VerticalAlignment.Center;
        c.MaxDropDownHeight=320;
        return c;
    }
    static TextBox Field(StackPanel p,string label,string value)
    {p.Children.Add(Text(label,12,false,Gray));var t=new TextBox{Text=value,Margin=new Thickness(0,4,0,12)};p.Children.Add(t);return t;}
    (string Label,Brush Color) Status(Server s)
    {
        if(s.Status!="Connected")return(s.Status,Amber);
        if(s.Disk is null||s.Inodes is null||s.Ram is null)return("Partial",Amber);
        int max=Math.Max(s.Disk.Value,Math.Max(s.Inodes.Value,s.Ram.Value));
        return max>=Data.Critical?("Attention",Red):max>=Data.Warning?("Warning",Amber):("Healthy",Green);
    }
    void Render()
    {
        body.Children.Clear();themeButtons.Clear();
        foreach(var (key,b) in navButtons)
        {
            b.Background=key==page?AppAppearance.Selected:AppAppearance.Field;
            b.FontWeight=key==page?FontWeights.SemiBold:FontWeights.Normal;
        }
        switch(page) {case "Maintenance":Maintenance();break;case "Disk Cleanup":DiskCleanup();break;case "Schedules":Schedules();break;case "History":History();break;case "Settings":Settings();break;default:Overview();break;}
    }
    internal void SmokeTestPages()
    {
        foreach(var name in navButtons.Keys)
        {
            page=name;Render();UpdateLayout();
        }
        page="Overview";Render();UpdateLayout();
    }
    // Verify the real, loaded filter rather than an isolated template.
    internal void SmokeTestDropdown()
    {
        page="Overview";filter="All";search="";Render();UpdateLayout();
        T? Find<T>(DependencyObject root,Func<T,bool> match) where T:DependencyObject
        {
            if(root is T found&&match(found))return found;
            for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
            {
                var child=Find<T>(VisualTreeHelper.GetChild(root,i),match);
                if(child!=null)return child;
            }
            return null;
        }
        var combo=Find<ComboBox>(body,c=>System.Windows.Automation.AutomationProperties.GetName(c)=="Environment filter")
            ??throw new InvalidOperationException("Overview filter missing");
        Dispatcher.Invoke(()=>{},DispatcherPriority.ApplicationIdle);
        combo.ApplyTemplate();combo.UpdateLayout();
        if(combo.Template==null)throw new InvalidOperationException("Native ComboBox template missing on loaded Overview filter");
        if(combo.ActualHeight<43||combo.ActualWidth<189)throw new InvalidOperationException("Filter size regression");
        var popup=combo.Template.FindName("PART_Popup",combo) as System.Windows.Controls.Primitives.Popup
            ??throw new InvalidOperationException("Native dropdown popup missing");
        var peer=new System.Windows.Automation.Peers.ComboBoxAutomationPeer(combo);
        var expand=(System.Windows.Automation.Provider.IExpandCollapseProvider?)peer.GetPattern(System.Windows.Automation.Peers.PatternInterface.ExpandCollapse)
            ??throw new InvalidOperationException("Dropdown expansion provider missing");
        expand.Expand();
        Dispatcher.Invoke(()=>{},DispatcherPriority.ApplicationIdle);
        if(!combo.IsDropDownOpen||!popup.IsOpen)throw new InvalidOperationException("Dropdown did not open");
        // Exercise real selection and the Overview SelectionChanged handler.
        combo.SelectedItem="Staging";
        if(combo.IsDropDownOpen)expand.Collapse();
        Dispatcher.Invoke(()=>{},DispatcherPriority.ApplicationIdle);UpdateLayout();
        if(combo.IsDropDownOpen||popup.IsOpen||filter!="Staging"||!Equals(combo.SelectedItem,"Staging"))throw new InvalidOperationException("Dropdown selection or collapse failed");
        bool HasServer(string name)=>Find<Button>(body,b=>System.Windows.Automation.AutomationProperties.GetName(b)=="Edit "+name)!=null;
        if(HasServer("Smoke server")||!HasServer("Smoke staging"))throw new InvalidOperationException("Environment filter did not update server rows");
        combo.SelectedItem="All";UpdateLayout();
        if(!HasServer("Smoke server")||!HasServer("Smoke staging"))throw new InvalidOperationException("All filter did not restore server rows");
    }
    void Overview()
    {
        var p=Card(body);Heading(p,"Server Management Center");
        var controls=new WrapPanel();
        controls.Children.Add(Button("+ Add server",()=>Edit(null)));
        controls.Children.Add(Button("+ GitLab Runner",GitLabRunnerPreset));
        controls.Children.Add(Button("Import local preset",ImportServerPreset));
        controls.Children.Add(AsyncButton("Refresh all",()=>RefreshAll()));
        p.Children.Add(controls);
        var list=Data.Servers;
        var kpis=Columns(3);int healthy=list.Count(s=>Status(s).Label=="Healthy");
        foreach(var (label,value,color,col) in new[]{("Total servers",list.Count,Ink,0),("Healthy",healthy,Green,1),("Needs attention",list.Count-healthy,Red,2)})
        {var k=new StackPanel();k.Children.Add(Text(label,12,false,Gray));k.Children.Add(Text(value.ToString(),34,true,color));Put(kpis,new Border{Background=AppAppearance.Field,BorderBrush=BorderColor,BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(18),Padding=new Thickness(18),Margin=new Thickness(0,18,col==2?0:12,8),Child=k},col);}
        p.Children.Add(kpis);
        var row=new WrapPanel();
        var q=new TextBox{Text=search,Width=280,Height=44,Margin=new Thickness(0,4,10,8),VerticalContentAlignment=VerticalAlignment.Center,ToolTip="Search by server name, IP or username"};
        var env=Combo(new[]{"All"}.Concat(Environments),filter);env.Width=190;env.Height=44;System.Windows.Automation.AutomationProperties.SetName(env,"Environment filter");
        row.Children.Add(q);row.Children.Add(env);p.Children.Add(row);
        var results=new StackPanel();p.Children.Add(results);
        void Fill()
        {
            results.Children.Clear();
            var matches=list.Where(s=>(filter=="All"||s.Env==filter)&&(s.Name.Contains(search,StringComparison.OrdinalIgnoreCase)||s.Host.Contains(search,StringComparison.OrdinalIgnoreCase)||s.User.Contains(search,StringComparison.OrdinalIgnoreCase))).ToArray();
            if(matches.Length==0)Note(results,list.Count==0?"No servers yet. Click + Add server or import a local preset.":"No servers match your filters.");
            foreach(var s in matches)
            {
                Line(results);
                var top=new StackPanel();
                var right=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Right};var status=Status(s);
                right.Children.Add(Text(running.Contains(s.Id)?"Running…":status.Label,12,true,status.Color));
                var refresh=AsyncButton("Refresh",()=>Run(s,"health"));refresh.Margin=new Thickness(12,0,6,0);right.Children.Add(refresh);
                var clean=Button("Clean",()=>OpenCleanScripts(s));clean.Margin=new Thickness(0);clean.IsEnabled=!running.Contains(s.Id)&&!bulkRunning&&!refreshing&&!installingUpdate;clean.ToolTip="Open cleanup script library";right.Children.Add(clean);
                
                var identity=new StackPanel{HorizontalAlignment=HorizontalAlignment.Stretch};
                var name=Text("▤  "+s.Name,15,true);
                var edit=Button("",()=>Edit(s));
                name.Foreground=AppAppearance.Accent;
                edit.Content=name;
                edit.HorizontalAlignment=HorizontalAlignment.Left;
                edit.HorizontalContentAlignment=HorizontalAlignment.Left;
                edit.Background=System.Windows.Media.Brushes.Transparent;
                edit.BorderThickness=new Thickness(0);
                edit.Padding=new Thickness(0); edit.MinHeight=24;
                edit.Margin=new Thickness(0);
                edit.Cursor=System.Windows.Input.Cursors.Hand;
                edit.ToolTip="Click to edit "+s.Name;
                name.TextDecorations=System.Windows.TextDecorations.Underline;
                System.Windows.Automation.AutomationProperties.SetName(edit,"Edit "+s.Name);
                identity.Children.Add(edit);
                identity.Children.Add(Text(s.Env+" · "+s.Type+" · "+s.Host,12,false,Gray));
                var headerGrid=new Grid();headerGrid.ColumnDefinitions.Add(new ColumnDefinition());headerGrid.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});
                headerGrid.Children.Add(identity);Grid.SetColumn(right,1);headerGrid.Children.Add(right);
                top.Children.Add(headerGrid);results.Children.Add(top);

                // Keep the metric grid outside the clickable header, using the entire row width.
                var metrics=Columns(3);
                metrics.HorizontalAlignment=HorizontalAlignment.Stretch;
                metrics.Margin=new Thickness(0,10,0,0);
                Put(metrics,Metric("Disk",s.Disk),0);
                Put(metrics,Metric("Inodes",s.Inodes),1);
                Put(metrics,Metric("RAM",s.Ram),2);
                results.Children.Add(metrics);
                if(!string.IsNullOrEmpty(s.Last))Note(results,"Last check: "+s.Last);
            }
        }
        q.TextChanged+=(_,_)=>{search=q.Text;Fill();};
        env.SelectionChanged+=(_,_)=>{filter=(string?)env.SelectedItem??"All";Fill();};
        Fill();
        Note(p,"Click a server name to edit its settings. Disk and inodes: highest reported non-excluded filesystem. N/A means unavailable.");
    }
    void OpenCleanScripts(Server s)
    {
        if(cleanDialogOpen||refreshing||bulkRunning||installingUpdate||editingServer||running.Contains(s.Id)||!Data.Servers.Contains(s))return;
        cleanDialogOpen=true;
        try
        {
            var dialog=new CleanScriptsDialog(this,store,s,(script,elevate)=>RunCleanupScript(s,script,elevate));
            dialog.ShowDialog();
        }
        finally{cleanDialogOpen=false;Render();}
    }
    async Task<string> RunCleanupScript(Server s,CleanupScript script,bool elevate)
    {
        if(!cleanDialogOpen||closing.IsCancellationRequested||installingUpdate||bulkRunning||refreshing||!Data.Servers.Contains(s)||running.Contains(s.Id)||!Data.CleanupScripts.Contains(script)||!script.AppliesTo(s)||script.ReviewOnly||(script.RequiresElevation&&!elevate))
            return "Skipped: the server or reviewed script is no longer available.";
        running.Add(s.Id);
        bool acquired=false;string status="Failed",output="";
        try
        {
            await slots.WaitAsync(closing.Token);acquired=true;
            var before=await adapter.ExecuteAsync(s,"health",closing.Token);
            ApplyHealth(s,before);output="BEFORE HEALTH\n"+before.Output;
            if(before.ExitCode!=0)throw new InvalidOperationException("Health preflight failed; script not executed.");
            if(adapter is not LinuxAdapter linux)throw new InvalidOperationException("This server does not support Bash scripts.");
            var result=await linux.ExecuteReviewedScriptAsync(s,script,elevate,closing.Token);
            output+="\nSCRIPT OUTPUT (exit "+result.ExitCode+")\n"+result.Output;
            var after=await adapter.ExecuteAsync(s,"health",closing.Token);
            ApplyHealth(s,after);output+="\nAFTER HEALTH\n"+after.Output;
            status=result.ExitCode==0&&after.ExitCode==0?"Completed":"Failed";
        }
        catch(Exception e){output+="\n"+e.Message;}
        finally
        {
            if(acquired)slots.Release();running.Remove(s.Id);
            if(output.Length>120000)output=output[..120000]+"\n[Output truncated]";
            if(!closing.IsCancellationRequested)
            {
                Data.History.Insert(0,new(DateTimeOffset.Now.ToString("u"),s.Name,"Script: "+script.Title,status,output));
                if(Data.History.Count>200)Data.History.RemoveRange(200,Data.History.Count-200);
                lastOutput=status+"\n"+output;message.Text=s.Name+" · "+script.Title+" · "+status;Save();Render();
            }
        }
        return status+"\n"+output;
    }
    StackPanel Metric(string label,int? value)
    {
        var p=new StackPanel{Margin=new Thickness(0,0,20,0)};
        var row=new DockPanel{HorizontalAlignment=HorizontalAlignment.Stretch};var v=Text(value is null?"N/A":value+"%",12);v.Margin=new Thickness(8,0,0,0);DockPanel.SetDock(v,Dock.Right);row.Children.Add(v);row.Children.Add(Text(label,12,false,Gray));p.Children.Add(row);
        var track=new Grid{Height=9,Margin=new Thickness(0,8,0,0)};
        track.Children.Add(new Border{Background=AppAppearance.Track,CornerRadius=new CornerRadius(5)});
        var fill=new Border{Background=value>=Data.Critical?Red:value>=Data.Warning?Amber:Green,CornerRadius=new CornerRadius(4),HorizontalAlignment=HorizontalAlignment.Left};
        track.Children.Add(fill);track.SizeChanged+=(_,_)=>fill.Width=track.ActualWidth*Math.Clamp(value??0,0,100)/100.0;p.Children.Add(track);return p;
    }
    bool RemoveServer(Server s,Window owner)
    {
        if(bulkRunning||running.Contains(s.Id)||installingUpdate){GlassDialog.Show(owner,"Wait for the operation to finish.");return false;}
        if(GlassDialog.Show(owner,"Remove "+s.Name+" from your local inventory? Its saved credentials will be removed. No remote files will be changed.","Confirm removal",MessageBoxButton.YesNo,MessageBoxImage.Warning)!=MessageBoxResult.Yes)return false;
        int index=Data.Servers.IndexOf(s);if(index<0)return false;
        Data.Servers.RemoveAt(index);
        try{store.Save();}
        catch{Data.Servers.Insert(index,s);GlassDialog.Show(owner,"Could not save the server inventory.");return false;}
        try{CredentialVault.Delete(s);}catch{message.Text="Server removed. Could not delete its encrypted credential file.";}
        bulkSelected.Remove(s.Id);
        if(target==s.Id)target=null;
        return true;
    }
    void ImportServerPreset()
    {
        var picker=new Microsoft.Win32.OpenFileDialog{Title="Import local server preset",Filter="Server preset (*.json)|*.json",CheckFileExists=true,Multiselect=false};
        if(picker.ShowDialog(this)!=true)return;
        try
        {
            var file=new System.IO.FileInfo(picker.FileName);
            if(file.Length>32768)throw new InvalidOperationException("Preset file is too large.");
            using var json=System.Text.Json.JsonDocument.Parse(System.IO.File.ReadAllText(file.FullName));
            var root=json.RootElement;
            string Read(string key,string fallback="")=>root.TryGetProperty(key,out var v)?v.GetString()??fallback:fallback;
            var preset=new Server{Name=Read("name"),Host=Read("host"),User=Read("user"),Env=Read("environment","Development"),Port=root.TryGetProperty("port",out var port)?port.GetInt32():22};
            if(string.IsNullOrWhiteSpace(preset.Name)||preset.Name.Length>100||string.IsNullOrWhiteSpace(preset.Host)||preset.Host.Length>253||preset.Port<1||preset.Port>65535||!Environments.Contains(preset.Env))throw new InvalidOperationException("Invalid server preset.");
            var existing=Data.Servers.FirstOrDefault(x=>string.Equals(x.Host,preset.Host,StringComparison.OrdinalIgnoreCase)&&x.Port==preset.Port);
            if(existing!=null){message.Text="This server already exists. Existing credentials and settings are preserved.";Edit(existing);return;}
            Edit(null,preset);
        }
        catch(Exception ex){GlassDialog.Show(this,"Could not import server preset: "+ex.Message,"Import failed");}
    }
    void GitLabRunnerPreset()
    {
        var existing=Data.Servers.FirstOrDefault(x=>string.Equals(x.Name,"GitLab Runner",StringComparison.OrdinalIgnoreCase));
        if(existing!=null){Edit(existing);return;}
        Edit(null,new Server{Name="GitLab Runner",Env="Staging"});
    }
    void Edit(Server? old, Server? preset = null)
    {
        if(editingServer||installingUpdate||scheduleRunning)return;
        if(old!=null&&(bulkRunning||running.Contains(old.Id))){message.Text="Wait for the operation to finish.";return;}
        ServerSecrets saved;
        try{saved=old==null?new():CredentialVault.Get(old);}
        catch{GlassDialog.Show(this,"Cannot read saved credentials. Check the Windows account and local credential vault.","Credentials");return;}
        var w=new Window{Owner=this,Icon=AppAppearance.Logo,Background=AppAppearance.Canvas,Foreground=Ink,Title=old==null?"Add server":"Edit server",Width=Math.Min(600,SystemParameters.WorkArea.Width-36),Height=Math.Min(800,SystemParameters.WorkArea.Height-36),MaxHeight=SystemParameters.WorkArea.Height-36,WindowStartupLocation=WindowStartupLocation.CenterOwner};
        var p=new StackPanel{Margin=new Thickness(26,12,26,26)};GlassChrome.Attach(w,new ScrollViewer{Content=p,VerticalScrollBarVisibility=ScrollBarVisibility.Auto});
        Heading(p,"Connection");
        var name=Field(p,"Server name",old?.Name??preset?.Name??"");var host=Field(p,"Host / IP",old?.Host??preset?.Host??"");var user=Field(p,"SSH username",old?.User??preset?.User??"");var port=Field(p,"SSH port",(old?.Port??preset?.Port??22).ToString());
        p.Children.Add(Text("Environment",12,false,Gray));var env=Combo(Environments,old?.Env??preset?.Env??"Development");p.Children.Add(env);
        Line(p);Heading(p,"SSH authentication");
        p.Children.Add(Text("Authentication method",12,false,Gray));
        var auth=Combo(new[]{"OpenSSH","Password","Private key file"},old?.Authentication??"OpenSSH");p.Children.Add(auth);
        SecretField Secret(string label,string existing)
        {
            p.Children.Add(Text(label,12,false,Gray));
            var field=new SecretField(existing);
            p.Children.Add(field);
            return field;
        }
        var ssh=Secret("SSH password (optional)",saved.SshPassword);
        var key=Field(p,"Private key file path (optional)",old?.KeyPath??"");
        var keyPass=Secret("Private key passphrase (optional)",saved.KeyPassphrase);
        var fingerprint=Field(p,"Verified host key fingerprint (SHA256)",old?.HostFingerprint??"");
        Note(p,"OpenSSH uses your existing keys/agent and known_hosts. Password or explicit key-file mode uses an independently verified SHA256 fingerprint. A first test with an empty fingerprint reports the offered fingerprint without sending credentials.");
        Line(p);Heading(p,"Privilege escalation");
        p.Children.Add(Text("Mode",12,false,Gray));var elevation=Combo(new[]{"None","Sudo","Su"},old?.Elevation??"None");p.Children.Add(elevation);
        var asUser=Field(p,"Switch to user",old?.ElevationUser??"root");
        var elevated=Secret("su / sudo password (optional for sudo)",saved.ElevationPassword);
        var monitoring=new CheckBox{Content="Also elevate read-only health checks",IsChecked=old?.ElevateMonitoring??false,Margin=new Thickness(0,8,0,8)};p.Children.Add(monitoring);
        Note(p,"None is recommended. Sudo can use the SSH password or a separate password; blank uses passwordless sudo when no SSH password is saved. Su requires the target user's password and password or explicit key-file SSH mode. Privileged operations must be authorized on the server.");
        var secretsFields=new[]{ssh,keyPass,elevated};
        var clearButton=Button("Clear password fields",()=>{foreach(var field in secretsFields)field.Clear();});
        p.Children.Add(clearButton);
        Note(p,"Saved passwords are prefilled and masked. Use Show to reveal them. Changing the connection identity clears the passwords and host fingerprint for safety.");
        // Changing the connection identity invalidates the prefilled credentials and pinned host key.
        var previousIdentity=(host.Text.Trim(),user.Text.Trim(),port.Text.Trim());
        void IdentityEdited(object sender,TextChangedEventArgs args)
        {
            var current=(host.Text.Trim(),user.Text.Trim(),port.Text.Trim());
            if(current==previousIdentity)return;
            previousIdentity=current;
            foreach(var field in secretsFields)field.Clear();
            fingerprint.Clear();
        }
        host.TextChanged+=IdentityEdited;user.TextChanged+=IdentityEdited;port.TextChanged+=IdentityEdited;
        asUser.TextChanged+=(_,_)=>elevated.Clear();
        key.TextChanged+=(_,_)=>keyPass.Clear();
        w.Deactivated+=(_,_)=>{foreach(var field in secretsFields)field.Hide();};
        w.Closed+=(_,_)=>{foreach(var field in secretsFields)field.Clear();};
        var footer=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Center,Margin=new Thickness(0,18,0,0)};p.Children.Add(footer);
        footer.Children.Add(Button("Save",()=>{
            try
            {
                if(!int.TryParse(port.Text,out var number)){GlassDialog.Show(w,"Invalid port.");return;}
                bool same=old!=null&&old.Host==host.Text.Trim()&&old.User==user.Text.Trim()&&old.Port==number;
                var method=(string?)auth.SelectedItem??"OpenSSH";
                var mode=(string?)elevation.SelectedItem??"None";

                var s=new Server{Name=name.Text.Trim(),Host=host.Text.Trim(),User=user.Text.Trim(),Port=number,Env=(string?)env.SelectedItem??"Development",
                    Authentication=method,KeyPath=key.Text.Trim(),HostFingerprint=fingerprint.Text.Trim(),Elevation=mode,ElevationUser=asUser.Text.Trim(),ElevateMonitoring=monitoring.IsChecked==true};
                if(same){s.Id=old!.Id;s.LastAutoCleanupAttempt=old.LastAutoCleanupAttempt;} // Editing requires reauthorizing automatic cleanup.

                if(!LinuxAdapter.Valid(s)){GlassDialog.Show(w,"Enter valid server details and, if provided, a SHA256 fingerprint.");return;}
                var secrets=new ServerSecrets(method=="Password"?ssh.Password:"",method=="Private key file"?keyPass.Password:"",mode=="None"?"":elevated.Password);
                if(method=="Password"&&secrets.SshPassword.Length==0){GlassDialog.Show(w,"Enter an SSH password, or select OpenSSH/key file.");return;}
                if(method=="Private key file"&&!System.IO.File.Exists(s.KeyPath)){GlassDialog.Show(w,"Select an existing private key file.");return;}
                if(mode=="Su"&&secrets.ElevationPassword.Length==0){GlassDialog.Show(w,"Enter the target user's su password.");return;}
                if(method=="OpenSSH"&&(mode=="Su"||mode=="Sudo"&&secrets.ElevationPassword.Length>0)){GlassDialog.Show(w,"Password-based elevation requires password or explicit private-key-file authentication. OpenSSH mode supports authorized passwordless sudo.");return;}
                CredentialVault.Save(s,secrets);
                int index=old==null?-1:Data.Servers.IndexOf(old);
                if(index>=0)Data.Servers[index]=s;else Data.Servers.Add(s);
                try{store.Save();}
                catch{if(index>=0)Data.Servers[index]=old!;else Data.Servers.Remove(s);if(same)CredentialVault.Save(old!,saved);else CredentialVault.Delete(s);throw;}
                if(old!=null&&!same)CredentialVault.Delete(old);
                ssh.Clear();keyPass.Clear();elevated.Clear();w.Close();Render();
            }
            catch(Exception){GlassDialog.Show(w,"Unable to save server settings or protected credentials. Check your local Windows profile.","Save failed");}
        }));
        if(old!=null)footer.Children.Add(Button("Remove server",()=>{if(RemoveServer(old,w)){w.Close();Render();}}));
        footer.Children.Add(Button("Cancel",()=>w.Close()));
        editingServer=true;
        try{w.ShowDialog();}finally{editingServer=false;}
    }
    void Maintenance()
    {
        var p=Card(body);Heading(p,"Maintenance center");
        var servers=SizeDropdown(new ComboBox{ItemsSource=Data.Servers.ToArray(),DisplayMemberPath="Name",SelectedValuePath="Id",SelectedValue=target,Padding=new Thickness(7),Margin=new Thickness(0,4,0,8)});
        p.Children.Add(Text("Target server",12,false,Gray));p.Children.Add(servers);servers.SelectionChanged+=(_,_)=>target=servers.SelectedValue as string;
        var ops=SizeDropdown(new ComboBox{ItemsSource=Actions.ToArray(),DisplayMemberPath="Value",SelectedValuePath="Key",SelectedValue=action,Padding=new Thickness(7),Margin=new Thickness(0,4,0,8)});
        p.Children.Add(Text("Approved operation",12,false,Gray));p.Children.Add(ops);ops.SelectionChanged+=(_,_)=>action=ops.SelectedValue as string??"health";
        p.Children.Add(AsyncButton("Execute",async()=>{if(servers.SelectedItem is Server s&&ops.SelectedValue is string a)await Run(s,a);else message.Text="Select a server and operation.";}));
        Note(p,"No unrestricted shell or recursive log deletion. Cache cleanup requires explicit approval.");
        var outCard=Card(body);Heading(outCard,"Terminal output");Output(outCard,lastOutput);
    }
    static void Output(StackPanel p,string output)
    {p.Children.Add(new TextBox{Text=string.IsNullOrEmpty(output)?"No command executed yet.":output,IsReadOnly=true,TextWrapping=TextWrapping.Wrap,FontFamily=new FontFamily("Consolas"),FontSize=12,Background=Brush("#18212F"),Foreground=Brushes.White,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,MaxHeight=350,AcceptsReturn=true});}
    void ImportMaintenanceRunbook()
    {
        if(bulkRunning||refreshing||installingUpdate||running.Count>0||cleanDialogOpen)return;
        var picker=new Microsoft.Win32.OpenFileDialog{Title="Import local maintenance runbook",Filter="Runbook JSON (*.json)|*.json",CheckFileExists=true};
        if(picker.ShowDialog(this)!=true)return;
        try
        {
            var file=new System.IO.FileInfo(picker.FileName);
            if(file.Length>524288)throw new InvalidOperationException("Runbook exceeds 512 KiB.");
            var entries=System.Text.Json.JsonSerializer.Deserialize<List<CleanupScript>>(System.IO.File.ReadAllText(file.FullName),new System.Text.Json.JsonSerializerOptions{PropertyNameCaseInsensitive=true})??throw new InvalidOperationException("Invalid runbook.");
            if(entries.Count is <1 or >100)throw new InvalidOperationException("Runbook must contain 1–100 operations.");
            var incoming=new List<CleanupScript>();
            foreach(var entry in entries)
            {
                if(entry==null||string.IsNullOrWhiteSpace(entry.TargetHost)||entry.TargetPort is <1 or >65535||!System.Text.RegularExpressions.Regex.IsMatch(entry.TargetHost,@"\A[A-Za-z0-9][A-Za-z0-9.:-]{0,252}\z")||entry.Notes==null||entry.Notes.Length>2000)
                    throw new InvalidOperationException("Every imported operation requires a valid exact host, port and notes.");
                var validated=CleanupScriptRules.Create(entry.Title,entry.Body) with{TargetHost=entry.TargetHost,TargetPort=entry.TargetPort,Notes=entry.Notes,RequiresElevation=entry.RequiresElevation,ReviewOnly=entry.ReviewOnly};
                if(Data.CleanupScripts.Concat(incoming).Any(x=>string.Equals(x.TargetHost,validated.TargetHost,StringComparison.OrdinalIgnoreCase)&&x.TargetPort==validated.TargetPort&&x.Title==validated.Title))continue;
                incoming.Add(validated);
            }
            if(Data.CleanupScripts.Count+incoming.Count>100)throw new InvalidOperationException("Script library limit exceeded.");
            if(incoming.Count==0){message.Text="All runbook operations already exist; no changes.";return;}
            if(GlassDialog.Show(this,"Import "+incoming.Count+" local server-scoped operations? Existing scripts and server credentials are preserved. Nothing will execute.","Import maintenance runbook",MessageBoxButton.YesNo,MessageBoxImage.Information)!=MessageBoxResult.Yes)return;
            var previouslyEnabled=Data.Servers.Where(s=>s.RunbookScheduleEnabled&&incoming.Any(x=>x.AppliesTo(s))).ToArray();
            foreach(var server in previouslyEnabled)server.RunbookScheduleEnabled=false;
            Data.CleanupScripts.AddRange(incoming);
            try{store.Save();}catch{foreach(var entry in incoming)Data.CleanupScripts.Remove(entry);foreach(var server in previouslyEnabled)server.RunbookScheduleEnabled=true;throw;}
            message.Text="Imported "+incoming.Count+" operations. Reauthorize affected schedules and add missing servers in Overview.";Render();
        }
        catch(Exception e){GlassDialog.Show(this,"Could not import runbook: "+e.Message,"Import failed");}
    }
    void DiskCleanup()
    {
        var profiles=Card(body);Heading(profiles,"Server maintenance profiles");
        Note(profiles,"Import a local runbook to assign operations to exact server addresses. Click a server to review scripts. Only recognized operations may run on the explicitly enabled schedule.");
        profiles.Children.Add(Button("Import maintenance runbook",ImportMaintenanceRunbook));
        foreach(var group in Data.CleanupScripts.Where(x=>!string.IsNullOrEmpty(x.TargetHost)).GroupBy(x=>(x.TargetHost,x.TargetPort)))
        {
            var server=Data.Servers.FirstOrDefault(s=>string.Equals(s.Host,group.Key.TargetHost,StringComparison.OrdinalIgnoreCase)&&s.Port==group.Key.TargetPort);
            var row=Row();
            if(server!=null)row.Children.Add(Button(server.Name+" · "+group.Count()+" operations",()=>OpenCleanScripts(server)));
            else row.Children.Add(Text(group.Key.TargetHost+":"+group.Key.TargetPort+" · "+group.Count()+" operations · Add server in Overview",13,false,Gray));
            profiles.Children.Add(row);
            Note(profiles,string.Join(" · ",group.Select(x=>x.Title)));
        }
        var p=Card(body);Heading(p,"Disk Cleanup · bulk actions");
        Note(p,"Select the servers to inspect or maintain. Scans may be I/O intensive. Only unused Docker build cache can be removed automatically; no arbitrary files, volumes, images or containers.");
        var controls=Row();
        controls.Children.Add(Button("Select all",()=>{if(bulkRunning)return;foreach(var s in Data.Servers)bulkSelected.Add(s.Id);Render();}));
        controls.Children.Add(Button("Clear selection",()=>{if(bulkRunning)return;bulkSelected.Clear();Render();}));
        p.Children.Add(controls);
        foreach(var s in Data.Servers.ToArray())
        {
            Line(p);var row=new DockPanel();
            var check=new CheckBox{Content=s.Name+" · "+s.Env+" · Disk "+(s.Disk is null?"N/A":s.Disk+"%"),IsChecked=bulkSelected.Contains(s.Id),IsEnabled=!bulkRunning,VerticalAlignment=VerticalAlignment.Center};
            check.Checked+=(_,_)=>bulkSelected.Add(s.Id);check.Unchecked+=(_,_)=>bulkSelected.Remove(s.Id);
            var auto=Button(s.RunbookScheduleEnabled?"Schedule: On":"Schedule: Off",()=>ToggleCleanup(s));auto.IsEnabled=!bulkRunning&&!refreshing&&!running.Contains(s.Id);
            DockPanel.SetDock(auto,Dock.Right);row.Children.Add(auto);row.Children.Add(check);p.Children.Add(row);
            if(s.LastAutoCleanupAttempt is DateTimeOffset at)Note(p,"Last automatic attempt: "+at.ToLocalTime().ToString("g"));
        }
        var options=Actions.Where(x=>x.Key is "health" or "disk" or "scan" or "docker" or "dockerfs" or "logs" or "oldlogs" or "journal" or "prune").ToArray();
        var op=SizeDropdown(new ComboBox{ItemsSource=options,DisplayMemberPath="Value",SelectedValuePath="Key",SelectedValue=bulkAction,IsEnabled=!bulkRunning,Padding=new Thickness(7),Margin=new Thickness(0,12,0,8)});
        op.SelectionChanged+=(_,_)=>bulkAction=op.SelectedValue as string??"scan";p.Children.Add(op);
        var run=AsyncButton("Run selected servers",RunBulk);run.IsEnabled=!bulkRunning;p.Children.Add(run);
        if(bulkTotal>0)
        {
            p.Children.Add(new ProgressBar{Minimum=0,Maximum=bulkTotal,Value=bulkDone,Height=10,Margin=new Thickness(0,12,0,6)});
            p.Children.Add(Text(bulkDone+" / "+bulkTotal+" finished · "+bulkSummary,12,false,Gray));
        }
        var policy=Card(body);Heading(policy,"Automatic cleanup policy");
        Note(policy,"Threshold: "+Data.Critical+"% (Settings) · Sequential runbook · 24-hour cooldown · Production excluded. Registry and unreviewed shell scripts remain manual. App must remain open and connected.");
        policy.Children.Add(Button(timer.IsEnabled?"Stop schedule":"Start schedule",ToggleSchedule));
        var output=Card(body);Heading(output,"Last operation output");Output(output,lastOutput);
    }
    void PowerModeChanged(object sender,Microsoft.Win32.PowerModeChangedEventArgs e)
    {
        if(e.Mode!=Microsoft.Win32.PowerModes.Suspend&&e.Mode!=Microsoft.Win32.PowerModes.Resume)return;
        void Apply()
        {
            if(closing.IsCancellationRequested)return;
            var now=DateTimeOffset.UtcNow;
            if(e.Mode==Microsoft.Win32.PowerModes.Suspend)
            {
                scheduleClock.Suspend(now,scheduleRunning);
                scheduleStatus="Paused for Windows sleep";
            }
            else
            {
                scheduleClock.Resume(now);
                scheduleStatus="Resumed · waiting for network reconnect";
            }
            if(page=="Schedules")Render();
        }
        if(Dispatcher.CheckAccess())Apply();else Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Send,new Action(Apply));
    }
    bool CanContinueSchedule()
    {
        var now=DateTimeOffset.UtcNow;scheduleClock.Observe(now,scheduleRunning);
        return timer.IsEnabled&&!closing.IsCancellationRequested&&scheduleClock.CanContinue(activeCycleGeneration,now);
    }
    void ToggleSchedule()
    {
        if(installingUpdate)return;
        bool enable=!timer.IsEnabled;
        if(enable&&GlassDialog.Show(this,"Start the sequential runbook schedule? Only authorized non-Production servers at or above the critical disk threshold will run recognized operations. Other scripts remain manual.","Start schedule",MessageBoxButton.YesNo,MessageBoxImage.Warning)!=MessageBoxResult.Yes)return;
        bool previous=Data.ScheduleEnabled;Data.ScheduleEnabled=enable;
        try{store.Save();}
        catch{Data.ScheduleEnabled=previous;message.Text="Could not save schedule state.";return;}
        if(enable){scheduleClock.Reset(DateTimeOffset.UtcNow,Data.ScheduleMinutes);timer.Start();}
        else timer.Stop();
        Render();
    }
    void ToggleCleanup(Server s)
    {
        if(running.Contains(s.Id)||refreshing||bulkRunning||installingUpdate)return;
        if(!s.RunbookScheduleEnabled)
        {
            if(string.Equals(s.Env,"Production",StringComparison.OrdinalIgnoreCase)){message.Text="Automatic cleanup is not allowed on Production.";return;}
            var actions=Data.CleanupScripts.Where(x=>CleanupPolicy.ScheduledAction(x,s)!=null).ToArray();
            if(actions.Length==0){message.Text="Import a runbook with recognized operations for this server first.";return;}
            if(GlassDialog.Show(this,"Authorize scheduled operations on "+s.Name+" ("+s.Host+") when disk is at or above the critical setting?\n\n"+string.Join("\n",actions.Select(x=>x.Title))+"\n\nOnly recognized operations run; build cache is restricted to unused cache older than 24 hours. Other scripts remain manual.","Authorize runbook schedule",MessageBoxButton.YesNo,MessageBoxImage.Warning)!=MessageBoxResult.Yes)return;
        }
        bool old=s.RunbookScheduleEnabled;s.RunbookScheduleEnabled=!old;
        try{store.Save();message.Text=s.Name+" · Schedule "+(s.RunbookScheduleEnabled?"enabled":"disabled");}
        catch{s.RunbookScheduleEnabled=old;message.Text="Could not persist schedule authorization.";}
        Render();
    }
    async Task RunBulk()
    {
        if(bulkRunning||refreshing||installingUpdate||running.Count>0){message.Text="Wait for existing operations to finish.";return;}
        var selected=Data.Servers.Where(s=>bulkSelected.Contains(s.Id)).ToArray();
        if(selected.Length==0){message.Text="Select at least one server.";return;}
        string a=bulkAction;
        if(a=="prune"&&GlassDialog.Show(this,"Remove unused Docker build cache on these "+selected.Length+" authorized servers?\n\n"+string.Join("\n",selected.Select(s=>s.Name+" · "+s.Host))+"\n\nFuture builds may take longer.","Confirm bulk cleanup",MessageBoxButton.YesNo,MessageBoxImage.Warning)!=MessageBoxResult.Yes)return;
        bulkRunning=true;bulkDone=0;bulkTotal=selected.Length;bulkSummary="Running";Render();
        int ok=0,failed=0,skipped=0;
        try
        {
            // Sequential destructive operations reduce blast radius; read-only checks use the same conservative queue.
            foreach(var s in selected)
            {
                if(closing.IsCancellationRequested)break;
                string outcome=await Run(s,a,true);
                if(outcome=="Completed")ok++;else if(outcome=="Skipped")skipped++;else failed++;
                bulkDone++;bulkSummary=$"{ok} completed · {failed} failed · {skipped} skipped";Render();
            }
        }
        finally{bulkRunning=false;message.Text="Bulk actions: "+bulkSummary;Render();}
    }
    async Task RefreshAll(bool scheduled=false)
    {
        if(refreshing||bulkRunning||installingUpdate||editingServer||cleanDialogOpen||running.Count>0)return;
        if(scheduled)
        {
            var now=DateTimeOffset.UtcNow;scheduleClock.Observe(now,false);
            activeCycleGeneration=scheduleClock.Generation;
            if(!CanContinueSchedule())return;
        }
        refreshing=true;scheduleRunning=scheduled;
        try
        {
            var servers=Data.Servers.ToArray();
            if(!scheduled){await Task.WhenAll(servers.Select(s=>Run(s,"health")));return;}
            scheduleDone=0;scheduleTotal=servers.Length;scheduleStatus="Checking servers sequentially";Render();
            foreach(var s in servers)
            {
                if(!CanContinueSchedule())break;
                if(!Data.Servers.Contains(s))continue;
                scheduleStatus="Checking "+s.Name;Render();
                string health=await Run(s,"health",true);
                if(health=="Completed"&&CanContinueSchedule()&&CleanupPolicy.Eligible(s,DateTimeOffset.UtcNow,Data.Critical))
                    await RunScheduledProfile(s);
                else if(health!="Completed")scheduleStatus=s.Name+" · Health check failed";
                scheduleDone++;Render();
            }
            if(CanContinueSchedule())
            {
                scheduleClock.Complete(activeCycleGeneration,DateTimeOffset.UtcNow,Data.ScheduleMinutes);
                scheduleStatus="Cycle finished · "+DateTimeOffset.Now.ToString("g");
            }
            else scheduleStatus=timer.IsEnabled?"Interrupted · fresh check after resume":"Schedule stopped";
        }
        finally{scheduleRunning=false;refreshing=false;Render();}
    }
    async Task RunScheduledProfile(Server s)
    {
        var scripts=Data.CleanupScripts.Where(x=>CleanupPolicy.ScheduledAction(x,s)!=null).ToArray();
        if(scripts.Length==0)return;
        // Reserve cooldown before any operation; a failure or restart does not repeat cleanup.
        var previous=s.LastAutoCleanupAttempt;s.LastAutoCleanupAttempt=DateTimeOffset.UtcNow;
        try{store.Save();}catch{s.LastAutoCleanupAttempt=previous;message.Text="Schedule aborted: cannot persist cooldown.";return;}
        if(adapter is not LinuxAdapter linux)return;
        int critical=Data.Critical;
        running.Add(s.Id);Render();
        try
        {
            foreach(var script in scripts)
            {
                if(!CanContinueSchedule()||!Data.Servers.Contains(s)||!s.RunbookScheduleEnabled||s.Status!="Connected"||s.Disk is null||s.Disk<critical)break;
                string status="Failed",output="";bool acquired=false;
                try
                {
                    scheduleStatus=s.Name+" · "+script.Title;Render();
                    await slots.WaitAsync(closing.Token);acquired=true;
                    if(!CanContinueSchedule()){status="Skipped";break;}
                    var before=await adapter.ExecuteAsync(s,"health",closing.Token);ApplyHealth(s,before);output="BEFORE HEALTH\n"+before.Output;
                    if(before.ExitCode!=0||s.Status!="Connected"||s.Disk is null||s.Disk<critical||!CanContinueSchedule()){status="Skipped";break;}
                    var result=await linux.ExecuteScheduledActionAsync(s,script,critical,closing.Token);
                    output+="\nOPERATION\n"+result.Output;
                    if(!CanContinueSchedule()){status="Interrupted";output+="\nPost-check deferred after sleep/stop; remote result must be verified.";break;}
                    var after=await adapter.ExecuteAsync(s,"health",closing.Token);ApplyHealth(s,after);output+="\nAFTER HEALTH\n"+after.Output;
                    status=result.ExitCode==0&&after.ExitCode==0?(result.Output.Contains("USM_AUTO_SKIPPED:")?"Skipped":"Completed"):"Failed";
                }
                catch(Exception e){output+="\n"+e.Message;}
                finally
                {
                    if(acquired)slots.Release();
                    if(output.Length>120000)output=output[..120000]+"\n[Output truncated]";
                    if(!closing.IsCancellationRequested)
                    {
                        Data.History.Insert(0,new(DateTimeOffset.Now.ToString("u"),s.Name,"Scheduled: "+script.Title,status,output));
                        if(Data.History.Count>200)Data.History.RemoveRange(200,Data.History.Count-200);
                        lastOutput=status+"\n"+output;Save();Render();
                    }
                }
                if(status=="Failed")break;
            }
        }
        finally{running.Remove(s.Id);Render();}
    }
    void ApplyHealth(Server s,Result result)
    {
        var m=result.ExitCode==0?adapter.ParseHealth(result.Output):new Metrics(null,null,null);
        s.Disk=m.Disk;s.Inodes=m.Inodes;s.Ram=m.Ram;
        s.Status=result.ExitCode!=0?"Failed":m.Disk is null||m.Inodes is null||m.Ram is null?"Partial":"Connected";
        s.Last=DateTimeOffset.Now.ToString("u");
    }
    async Task<string> Run(Server s,string a,bool approved=false)
    {
        if(closing.IsCancellationRequested||installingUpdate||!Data.Servers.Contains(s)||running.Contains(s.Id)||((bulkRunning||scheduleRunning)&&!approved))return "Skipped";
        if(a=="autoprune")return "Skipped";
        if(a=="prune"&&!approved&&GlassDialog.Show(this,"Remove unused Docker build cache on "+s.Name+" ("+s.Host+")? This can slow future builds. Confirm authorization.","Docker maintenance",MessageBoxButton.YesNo,MessageBoxImage.Warning)!=MessageBoxResult.Yes)return "Skipped";
        running.Add(s.Id);Render();bool acquired=false;string output="";string status="Failed";
        try
        {
            await slots.WaitAsync(closing.Token);acquired=true;
            if(scheduleRunning&&!CanContinueSchedule()){status="Skipped";return status;}
            Result result;
            if(a=="prune")
            {
                var before=await adapter.ExecuteAsync(s,"health",closing.Token);
                ApplyHealth(s,before);output="BEFORE HEALTH\n"+before.Output;
                if(before.ExitCode!=0)throw new InvalidOperationException("Health preflight failed; cleanup not executed.");
                var docker=await adapter.ExecuteAsync(s,"docker",closing.Token);output+="\nBEFORE DOCKER\n"+docker.Output;
                if(docker.ExitCode!=0)throw new InvalidOperationException("Docker preflight failed; cleanup not executed.");
                var cleanup=await adapter.ExecuteAsync(s,a,closing.Token);output+="\nCLEANUP\n"+cleanup.Output;
                var after=await adapter.ExecuteAsync(s,"health",closing.Token);ApplyHealth(s,after);output+="\nAFTER HEALTH\n"+after.Output;
                var dockerAfter=await adapter.ExecuteAsync(s,"docker",closing.Token);output+="\nAFTER DOCKER\n"+dockerAfter.Output;
                status=cleanup.ExitCode==0&&after.ExitCode==0&&dockerAfter.ExitCode==0?"Completed":"Failed";
            }
            else
            {
                result=await adapter.ExecuteAsync(s,a,closing.Token);
                output=result.Output;status=result.ExitCode==0?"Completed":"Failed";
                if(a=="health")ApplyHealth(s,result);
            }
        }
        catch(Exception ex){output+="\n"+ex.Message;if(a=="health"){s.Status="Failed";s.Disk=s.Inodes=s.Ram=null;s.Last=DateTimeOffset.Now.ToString("u");}}
        finally
        {
            if(acquired)slots.Release();
            running.Remove(s.Id);
            if(!closing.IsCancellationRequested)
            {
                if(output.Length>120000)output=output[..120000]+"\n[Output truncated]";
                Data.History.Insert(0,new(DateTimeOffset.Now.ToString("u"),s.Name,a,status,output));
                if(Data.History.Count>200)Data.History.RemoveRange(200,Data.History.Count-200);
                lastOutput=status+"\n"+output;message.Text=s.Name+" · "+a+" · "+status;Save();Render();
            }
        }
        return status;
    }
    void Schedules()
    {
        var p=Card(body);Heading(p,"Sequential maintenance schedule");
        var state=Text(timer.IsEnabled?(scheduleClock.Suspended?"○ Sleeping":"● Active"):"○ Paused",16,true,timer.IsEnabled?Green:Gray);p.Children.Add(state);
        Note(p,"Critical disk threshold: "+Data.Critical+"% · Interval: "+Math.Clamp(Data.ScheduleMinutes,1,1440)+" minutes · 24-hour cooldown");
        var controls=new WrapPanel();controls.Children.Add(Button(timer.IsEnabled?"Stop schedule":"Start schedule",ToggleSchedule));
        var now=AsyncButton("Run cycle now",()=>RefreshAll(true));now.IsEnabled=timer.IsEnabled&&!refreshing;controls.Children.Add(now);
        controls.Children.Add(Button("Import runbook",ImportMaintenanceRunbook));p.Children.Add(controls);
        p.Children.Add(Text(scheduleStatus,13,true));
        if(timer.IsEnabled)Note(p,"Next cycle: "+scheduleClock.NextDue.ToLocalTime().ToString("g")+" (while awake; missed cycles coalesce after resume).");
        if(scheduleTotal>0)p.Children.Add(new ProgressBar{Minimum=0,Maximum=scheduleTotal,Value=scheduleDone,Height=9,Margin=new Thickness(0,12,0,4)});
        Note(p,"Checks each server, runs its recognized operations only at or above the critical disk setting, rechecks disk, then moves to the next server. No concurrent scheduled servers. Stops scheduling a server once disk falls below critical or an operation fails.");
        foreach(var s in Data.Servers)
        {
            Line(p);var row=new DockPanel();
            var toggle=Button(s.RunbookScheduleEnabled?"Enabled":"Enable",()=>ToggleCleanup(s));toggle.IsEnabled=!refreshing&&!bulkRunning&&!running.Contains(s.Id);DockPanel.SetDock(toggle,Dock.Right);row.Children.Add(toggle);
            row.Children.Add(Text(s.Name+" · "+(s.Disk is null?"N/A":s.Disk+"%"),15,true));p.Children.Add(row);
            foreach(var script in Data.CleanupScripts.Where(x=>!string.IsNullOrEmpty(x.TargetHost)&&x.AppliesTo(s)))
                Note(p,(CleanupPolicy.ScheduledAction(script,s)!=null?"Scheduled eligible · ":"Manual only · ")+script.Title);
        }
        Note(p,"Production, registry garbage collection, remote sourced scripts and reference-only entries are not executed automatically. Works while minimized or the screen is off if Windows is awake. Sleep and hibernation pause the schedule; after wake one missed cycle is checked after a 30-second reconnect delay. Never forces Windows awake. Stop prevents new operations; a remote command already running may finish.");
    }
    void History()
    {
        var p=Card(body);Heading(p,"Execution history");
        foreach(var e in Data.History){var exp=new Expander{Header=e.Server+" · "+e.Action+" · "+e.Status+" · "+e.Time,Margin=new Thickness(0,6,0,6)};var outPanel=new StackPanel();Output(outPanel,e.Output);exp.Content=outPanel;p.Children.Add(exp);}
        if(Data.History.Count==0)Note(p,"No real executions yet.");
        Note(p,"Last 200 results stored locally; output may contain internal information.");
    }
    void Settings()
    {
        var appearance=Card(body);Heading(appearance,"Appearance");themeButtons.Clear();
        var themeRow=new WrapPanel();foreach(var mode in new[]{"Light","Dark","System"}){var b=Button(mode,()=>SelectTheme(mode));themeButtons[mode]=b;themeRow.Children.Add(b);}appearance.Children.Add(themeRow);RefreshThemeButtons();
        var p=Card(body);Heading(p,"Health thresholds");var warn=Field(p,"Warning (%)",Data.Warning.ToString());var crit=Field(p,"Critical (%)",Data.Critical.ToString());var interval=Field(p,"Schedule interval (minutes)",Math.Clamp(Data.ScheduleMinutes,1,1440).ToString());
        p.Children.Add(Button("Save settings",()=>{if(!int.TryParse(warn.Text,out int a)||!int.TryParse(crit.Text,out int b)||a<1||a>=b||b>100){message.Text="Thresholds must satisfy 1 ≤ warning < critical ≤ 100.";return;}if(refreshing){message.Text="Wait for the current cycle before changing thresholds.";return;}if(!int.TryParse(interval.Text,out int minutes)||minutes is <1 or >1440){message.Text="Interval must be 1–1440 minutes.";return;}Data.Warning=a;Data.Critical=b;Data.ScheduleMinutes=minutes;scheduleClock.Reset(DateTimeOffset.UtcNow,minutes);Save();message.Text="Settings saved.";}));
        Note(p,"Linux adapter available. Windows, databases, Kubernetes, and other adapters planned.");
        var updates=Card(body);Heading(updates,"Application updates");Note(updates,"Current version: "+Assembly.GetExecutingAssembly().GetName().Version?.ToString(3)+". Updates are checked at startup and every 30 minutes. Public releases download without an account or access token. Downloads and installation take place inside the application. Local server settings are preserved.");
        updates.Children.Add(AsyncButton("Check for updates",UpdateClicked));
        updates.Children.Add(Button("Private repository access (optional)",ConfigureUpdateAccess));
    }
    void ConfigureUpdateAccess()
    {
        var dialog=new Window{Owner=this,Icon=AppAppearance.Logo,Background=AppAppearance.Canvas,Foreground=Ink,Title="Update access",Width=500,SizeToContent=SizeToContent.Height,WindowStartupLocation=WindowStartupLocation.CenterOwner};
        var p=new StackPanel{Margin=new Thickness(26,12,26,26)};GlassChrome.Attach(dialog,p);
        Heading(p,"Private update access");
        Note(p,"Enter a fine-grained, read-only access token for this application's repository (Contents: Read). Ask the repository administrator for your own authorized token. It is encrypted for this Windows user and never included in the executable or logs. Existing GitHub CLI login is also supported. Downloads never open a browser.");
        var token=new PasswordBox{Padding=new Thickness(7),MaxLength=512,Margin=new Thickness(0,8,0,12)};p.Children.Add(token);
        p.Children.Add(Button("Save access",()=>{try{if(string.IsNullOrWhiteSpace(token.Password)){GlassDialog.Show(dialog,"Enter your authorized token.");return;}CredentialVault.SaveUpdateToken(token.Password.Trim());token.Clear();dialog.Close();message.Text="Update access saved. Click Check for updates.";}catch{GlassDialog.Show(dialog,"Could not save protected update access.");}}));
        p.Children.Add(Button("Clear saved access",()=>{try{CredentialVault.SaveUpdateToken("");dialog.Close();message.Text="Saved update token cleared.";}catch{GlassDialog.Show(dialog,"Could not clear protected update access.");}}));
        dialog.ShowDialog();
    }
    async Task CheckUpdate(bool interactive)
    {
        if(checkingUpdate||installingUpdate||closing.IsCancellationRequested)return;
        checkingUpdate=true;updateButton.IsEnabled=false;
        try
        {
            availableUpdate=await NativeUpdater.CheckAsync(closing.Token);
            updateButton.Content=availableUpdate==null?"Check for updates":"Update available · "+availableUpdate.Version.ToString(3);
            updateButton.Background=availableUpdate==null?AppAppearance.Surface:AppAppearance.Update; updateButton.Foreground=Ink;
            if(interactive)message.Text=availableUpdate==null?"You are using the latest available native version.":"New version "+availableUpdate.Version.ToString(3)+" is available.";
        }
        catch(OperationCanceledException) when(closing.IsCancellationRequested){}
        catch(Exception e){availableUpdate=null;updateButton.Content="Check for updates";updateButton.Background=AppAppearance.Surface; updateButton.Foreground=Ink;if(interactive)message.Text=e.Message;}
        finally{checkingUpdate=false;updateButton.IsEnabled=true;}
    }
    async Task UpdateClicked()
    {
        if(installingUpdate||checkingUpdate)return;
        await CheckUpdate(true);
        if(availableUpdate==null||closing.IsCancellationRequested)return;
        if(running.Count>0||refreshing||bulkRunning||cleanDialogOpen){message.Text="Wait for server operations to finish before updating.";return;}
        installingUpdate=true;bool monitoring=timer.IsEnabled;timer.Stop();updateTimer.Stop();
        try
        {
            var dialog=new UpdateDialog(this,availableUpdate);
            dialog.ShowDialog();
            if(dialog.RestartRequested){Close();return;}
        }
        finally{installingUpdate=false;if(!closing.IsCancellationRequested){if(monitoring)timer.Start();updateTimer.Start();}}
    }
    void SelectTheme(string mode)
    {
        Data.Theme=AppAppearance.Normalize(mode); AppAppearance.Apply(Data.Theme);
        RefreshThemeButtons(); Save();
    }
    void RefreshThemeButtons()
    {
        foreach(var (mode,b) in themeButtons)
        {
            b.Background=mode==Data.Theme?AppAppearance.Selected:AppAppearance.Surface;
            b.Foreground=Ink; b.BorderBrush=BorderColor;
            b.FontWeight=mode==Data.Theme?FontWeights.SemiBold:FontWeights.Normal;
            b.ToolTip=mode==Data.Theme?"Selected theme":"Switch to "+mode;
        }
    }
    void Save(){try{store.Save();}catch(Exception ex){message.Text="Unable to save settings: "+ex.Message;}}
}
