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
                var window = new MainWindow(new StateStore(memoryOnly: true));
                if(window.Icon is null || AppAppearance.Logo.Width<=0)throw new InvalidOperationException("Logo unavailable");
                AppAppearance.Apply("Dark");
                if(AppAppearance.Canvas.Color.ToString()!="#FF111827")throw new InvalidOperationException("Dark palette");
                AppAppearance.Apply("Light");
                if(AppAppearance.Canvas.Color.ToString()!="#FFF7F8FA")throw new InvalidOperationException("Light palette");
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
                window.Close(); Shutdown(0);
            }
            catch(Exception ex) { System.IO.File.WriteAllText(System.IO.Path.Combine(AppContext.BaseDirectory,"smoke-error.txt"),ex.ToString()); Shutdown(1); }
            return;
        }
        try {
            instance=new System.Threading.Mutex(false,@"Local\UniversalServerManager-"+System.Security.Principal.WindowsIdentity.GetCurrent().User!.Value);
            try{ownsInstance=instance.WaitOne(0);}catch(System.Threading.AbandonedMutexException){ownsInstance=true;}
            if(!ownsInstance){MessageBox.Show("Universal Server Manager is already running.","Already open");Shutdown(0);return;}
            MainWindow = new MainWindow(new StateStore()); MainWindow.Show();
        }
        catch (Exception ex) { MessageBox.Show(ex.Message, "Startup failed"); Shutdown(1); }
    }
}
