using System.Windows;
using System.Windows.Controls;

namespace UniversalServerManager;

// Saved secrets are masked by default. The clear-text control is populated only on explicit reveal.
public sealed class SecretField : DockPanel
{
    readonly PasswordBox masked = new(){Padding=new Thickness(7),MaxLength=2048};
    readonly TextBox visible = new(){Padding=new Thickness(7),MaxLength=2048,Visibility=Visibility.Collapsed};
    readonly Button toggle = new(){Content="Show",MinWidth=64,Margin=new Thickness(8,0,0,0),Padding=new Thickness(9,6,9,6)};
    bool revealed;
    public SecretField(string initial)
    {
        Margin=new Thickness(0,3,0,8);
        masked.Password=initial;
        SetDock(toggle,Dock.Right);
        Children.Add(toggle);
        var grid=new Grid();grid.Children.Add(masked);grid.Children.Add(visible);Children.Add(grid);
        toggle.Click+=(_,_)=>{if(revealed)Hide();else Show();};
        System.Windows.Automation.AutomationProperties.SetName(toggle,"Show or hide password");
    }
    public string Password=>revealed?visible.Text:masked.Password;
    void Show()
    {
        visible.Text=masked.Password;
        masked.Clear();masked.Visibility=Visibility.Collapsed;
        visible.Visibility=Visibility.Visible;revealed=true;toggle.Content="Hide";
        visible.Focus();visible.CaretIndex=visible.Text.Length;
    }
    public void Hide()
    {
        if(!revealed)return;
        masked.Password=visible.Text;
        visible.Clear();visible.Visibility=Visibility.Collapsed;
        masked.Visibility=Visibility.Visible;revealed=false;toggle.Content="Show";
    }
    internal static void SmokeTest()
    {
        var field=new SecretField("test-only-password");
        if(field.Password!="test-only-password"||field.revealed||field.visible.Text.Length!=0)throw new InvalidOperationException("Password prefill failed");
        field.Show();
        if(!field.revealed||field.Password!="test-only-password"||field.masked.Password.Length!=0)throw new InvalidOperationException("Password reveal failed");
        field.visible.Text="edited-test-password";field.Hide();
        if(field.revealed||field.Password!="edited-test-password"||field.visible.Text.Length!=0)throw new InvalidOperationException("Password hide failed");
        field.Show();field.Clear();
        if(field.Password.Length!=0||field.revealed)throw new InvalidOperationException("Password clear failed");
    }
    public void Clear()
    {
        masked.Clear();visible.Clear();Hide();
    }
}
