using System.Windows;
namespace UniversalServerManager;
public partial class App : Application
{
    System.Threading.Mutex? instance;
    bool ownsInstance;
    protected override void OnExit(ExitEventArgs e)
    {
        if(ownsInstance)instance?.ReleaseMutex();
        instance?.Dispose();base.OnExit(e);
    }
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (e.Args.Length > 0 && e.Args[0] == "--apply-update") { Shutdown(NativeUpdater.Apply(e.Args)); return; }
        if (e.Args.Contains("--smoke-test"))
        {
            try
            {
                var testStore=new StateStore(memoryOnly:true);
                testStore.Data.Servers.Add(new Server{Name="Smoke server",Host="localhost",User="tester",Env="Development",Disk=56,Inodes=5,Ram=9,Status="Connected"});
                testStore.Data.Servers.Add(new Server{Name="Smoke staging",Host="localhost",User="tester",Env="Staging",Disk=20,Inodes=5,Ram=9,Status="Connected"});
                var window = new MainWindow(testStore,smokeMode:true);
                MainWindow=window;
                window.Show();window.UpdateLayout();
                window.SmokeTestPages();
                if(window.Icon is null || AppAppearance.Logo.Width<=0)throw new InvalidOperationException("Logo unavailable");
                AppAppearance.Apply("Dark");
                if(AppAppearance.Canvas.Color.ToString()!="#FF111827")throw new InvalidOperationException("Dark palette");
                AppAppearance.Apply("Light");
                if(AppAppearance.Canvas.Color.ToString()!="#FFF7F8FA")throw new InvalidOperationException("Light palette");
                AppAppearance.Apply("System");
                // Force template realization before repeated palette updates.
                for(int i=0;i<3;i++)
                {
                    AppAppearance.Apply("Dark");window.UpdateLayout();
                    if(AppAppearance.Ink.IsFrozen||AppAppearance.Surface.IsFrozen||AppAppearance.Backdrop.IsFrozen||AppAppearance.BackStart.IsFrozen)throw new InvalidOperationException("Theme resources frozen");
                    if(AppAppearance.Ink.Color.ToString()!="#FFE5E7EB")throw new InvalidOperationException("Dark foreground did not refresh");
                    AppAppearance.Apply("Light");window.UpdateLayout();
                    if(AppAppearance.Ink.Color.ToString()!="#FF253447")throw new InvalidOperationException("Light foreground did not refresh");
                }
                AppAppearance.Apply("System");
                var test=new Server{Name="Smoke",Host="localhost",User="tester",Authentication="Password",Elevation="Su"};
                if(!LinuxAdapter.Valid(test))throw new InvalidOperationException("Valid server rejected");
                var secret=new ServerSecrets("smoke-test-login","","smoke-test-elevation");
                try{CredentialVault.Save(test,secret);if(CredentialVault.Get(test)!=secret)throw new InvalidOperationException("Credential roundtrip failed");if(CredentialVault.Redact("smoke-test-login",secret)!="[REDACTED]")throw new InvalidOperationException("Redaction failed");}finally{CredentialVault.Delete(test);}
                var sample=new LinuxAdapter().ParseHealth("/dev/sda 100 40 60 40% /\n__INODES__\n/dev/sda 100 20 80 20% /\n__MEMORY__\nMem: 100 50 20 0 30 60\n");
                if(sample.Disk!=40||sample.Inodes!=20||sample.Ram!=40)throw new InvalidOperationException("Metric parser failed");
                var now=DateTimeOffset.UtcNow;
                if(CleanupPolicy.Eligible(test,now))throw new InvalidOperationException("Cleanup must default to off");
                test.AutoCleanup=true;test.Disk=79;test.Status="Connected";
                if(CleanupPolicy.Eligible(test,now))throw new InvalidOperationException("Cleanup threshold failure");
                test.Disk=80;
                if(!CleanupPolicy.Eligible(test,now))throw new InvalidOperationException("80 percent must qualify");
                test.Env="Production";if(CleanupPolicy.Eligible(test,now))throw new InvalidOperationException("Production exclusion failure");
                test.Env="Staging";test.LastAutoCleanupAttempt=now.AddHours(-1);if(CleanupPolicy.Eligible(test,now))throw new InvalidOperationException("Cooldown failure");
                test.LastAutoCleanupAttempt=now.AddHours(-25);if(!CleanupPolicy.Eligible(test,now))throw new InvalidOperationException("Cooldown expiry failure");
                test.Status="Failed";if(CleanupPolicy.Eligible(test,now))throw new InvalidOperationException("Invalid health must not qualify");
                SecretField.SmokeTest();
                CleanupScriptRules.SmokeTest();
                var cleanDialog=new CleanScriptsDialog(window,testStore,testStore.Data.Servers[0],(_,_)=>throw new InvalidOperationException("Smoke test must not execute scripts"));
                cleanDialog.Close();
                if(!window.ShowInTaskbar||window.Topmost)throw new InvalidOperationException("Main window taskbar settings incorrect");
                if(window.WindowStyle!=WindowStyle.SingleBorderWindow||window.WindowStartupLocation!=WindowStartupLocation.CenterScreen||System.Windows.Shell.WindowChrome.GetWindowChrome(window)!=null)throw new InvalidOperationException("Native main window configuration missing");
                if(!Resources.Contains("GlassAccent"))throw new InvalidOperationException("Glass palette missing");
                var probe=new System.Windows.Controls.Button{Content="Smoke"};
                var box=new System.Windows.Controls.TextBox{Text="Smoke"};
                var password=new System.Windows.Controls.PasswordBox();
                var progress=new System.Windows.Controls.ProgressBar{Value=50};
                foreach(var c in new System.Windows.Controls.Control[]{probe,box,password,progress})
                {
                    c.Style=(Style)FindResource(c.GetType());c.ApplyTemplate();
                    if(c.Template==null)throw new InvalidOperationException("Glass control template missing: "+c.GetType().Name);
                }
                // Native ComboBox templates resolve in the visual tree, not on detached probes.
                AppAppearance.Apply("Dark");window.SmokeTestDropdown();
                AppAppearance.Apply("Light");window.SmokeTestDropdown();
                AppAppearance.Apply("System");
                window.WindowState=WindowState.Maximized;
                window.Dispatcher.Invoke(()=>{},System.Windows.Threading.DispatcherPriority.ApplicationIdle);window.UpdateLayout();
                if(window.WindowState!=WindowState.Maximized||window.ActualWidth<=0||window.ActualHeight<=0)throw new InvalidOperationException("Maximized window layout failed");
                window.WindowState=WindowState.Normal;
                window.Dispatcher.Invoke(()=>{},System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                window.Width=Math.Max(window.MinWidth,600);window.Height=Math.Max(window.MinHeight,400);
                window.UpdateLayout();window.SmokeTestPages();
                if(window.Content is not System.Windows.Controls.ScrollViewer viewport||viewport.ViewportWidth<=0||viewport.ViewportHeight<=0||viewport.ExtentWidth>viewport.ViewportWidth+2)throw new InvalidOperationException("Compact viewport layout failed");
                window.Close(); Shutdown(0);
            }
            catch(Exception ex) { System.IO.File.WriteAllText(System.IO.Path.Combine(AppContext.BaseDirectory,"smoke-error.txt"),ex.ToString()); Shutdown(1); }
            return;
        }
        try {
            instance=new System.Threading.Mutex(false,@"Local\UniversalServerManager-"+System.Security.Principal.WindowsIdentity.GetCurrent().User!.Value);
            try{ownsInstance=instance.WaitOne(0);}catch(System.Threading.AbandonedMutexException){ownsInstance=true;}
            if(!ownsInstance){GlassDialog.Show("Universal Server Manager is already running.","Already open");Shutdown(0);return;}
            MainWindow = new MainWindow(new StateStore()); MainWindow.Show();
        }
        catch (Exception ex) { GlassDialog.Show(ex.Message, "Startup failed"); Shutdown(1); }
    }
}
