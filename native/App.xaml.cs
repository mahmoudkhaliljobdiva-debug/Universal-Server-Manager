using System.Windows;
namespace UniversalServerManager;
public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (e.Args.Length > 0 && e.Args[0] == "--apply-update") { Shutdown(NativeUpdater.Apply(e.Args)); return; }
        if (e.Args.Contains("--smoke-test"))
        {
            try { var window = new MainWindow(new StateStore(memoryOnly: true)); window.Close(); Shutdown(0); }
            catch { Shutdown(1); }
            return;
        }
        try { MainWindow = new MainWindow(new StateStore()); MainWindow.Show(); }
        catch (Exception ex) { MessageBox.Show(ex.Message, "Startup failed"); Shutdown(1); }
    }
}
