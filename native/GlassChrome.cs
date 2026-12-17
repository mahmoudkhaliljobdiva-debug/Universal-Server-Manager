using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shell;

namespace UniversalServerManager;

public static class GlassChrome
{
    [DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(IntPtr hwnd,int attribute,ref int value,int size);

    [StructLayout(LayoutKind.Sequential)]
    struct NativeRect { public int Left,Top,Right,Bottom; }
    [StructLayout(LayoutKind.Sequential)]
    struct MonitorInfo { public int Size; public NativeRect Monitor,Work; public uint Flags; }
    [DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr hwnd,uint flags);
    [DllImport("user32.dll",CharSet=CharSet.Auto)] static extern bool GetMonitorInfo(IntPtr monitor,ref MonitorInfo info);

    // Dialog dimensions are expressed in WPF DIPs, not native screen pixels.
    // Use the owner's actual monitor instead of SystemParameters.WorkArea (primary monitor).
    static void FitDialogToOwner(Window window)
    {
        if(window.Owner is not Window owner)return;
        var monitor=MonitorFromWindow(new WindowInteropHelper(owner).Handle,2);
        var info=new MonitorInfo{Size=Marshal.SizeOf<MonitorInfo>()};
        if(monitor==IntPtr.Zero||!GetMonitorInfo(monitor,ref info))return;
        var dpi=VisualTreeHelper.GetDpi(owner);
        double width=Math.Max(100,(info.Work.Right-info.Work.Left)/dpi.DpiScaleX-24);
        double height=Math.Max(100,(info.Work.Bottom-info.Work.Top)/dpi.DpiScaleY-24);
        window.MaxWidth=width;window.MaxHeight=height;
        if(!double.IsNaN(window.Width))window.Width=Math.Min(window.Width,width);
        if(!double.IsNaN(window.Height))window.Height=Math.Min(window.Height,height);
    }

    // The main window deliberately uses the Windows-managed non-client frame.
    // Native maximize, restore, snapping, taskbar insets and monitor changes
    // must not compete with a custom WM_GETMINMAXINFO handler.
    static void AttachMain(Window window,UIElement content)
    {
        window.WindowStyle=WindowStyle.SingleBorderWindow;
        window.ResizeMode=ResizeMode.CanResize;
        window.ShowInTaskbar=true;
        window.Topmost=false;
        window.WindowStartupLocation=WindowStartupLocation.CenterScreen;
        window.Background=AppAppearance.Backdrop;
        window.Foreground=AppAppearance.Ink;
        window.FontFamily=new FontFamily("Segoe UI");
        window.UseLayoutRounding=true;
        window.SnapsToDevicePixels=true;
        window.Content=content;
        window.SourceInitialized+=(_,_)=>{
            try{int rounded=2;DwmSetWindowAttribute(new WindowInteropHelper(window).Handle,33,ref rounded,sizeof(int));}
            catch(DllNotFoundException){}catch(EntryPointNotFoundException){}
        };
    }
    public static void Attach(Window window,UIElement content,bool main=false)
    {
        if(main){AttachMain(window,content);return;}
        FitDialogToOwner(window);
        window.WindowStyle=WindowStyle.None;
        window.Background=AppAppearance.Backdrop;
        window.Foreground=AppAppearance.Ink;
        window.WindowStartupLocation=window.Owner==null?WindowStartupLocation.CenterScreen:WindowStartupLocation.CenterOwner;
        window.FontFamily=new FontFamily("Segoe UI");
        window.UseLayoutRounding=true;
        window.SnapsToDevicePixels=true;
        window.ResizeMode=ResizeMode.NoResize;window.ShowInTaskbar=false;
        WindowChrome.SetWindowChrome(window,new WindowChrome{
            CaptionHeight=0,ResizeBorderThickness=new Thickness(0),GlassFrameThickness=new Thickness(0),
            CornerRadius=new CornerRadius(24),UseAeroCaptionButtons=false});
        window.SourceInitialized+=(_,_)=>{
            try{int rounded=2;DwmSetWindowAttribute(new WindowInteropHelper(window).Handle,33,ref rounded,sizeof(int));}
            catch(DllNotFoundException){}catch(EntryPointNotFoundException){}
        };
        var shell=new Border{Background=AppAppearance.Backdrop,BorderBrush=AppAppearance.Border,BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(24)};
        var layout=new DockPanel();shell.Child=layout;
        var titleBar=new Grid{Height=46,Background=System.Windows.Media.Brushes.Transparent,Margin=new Thickness(12,5,12,0)};
        double sideWidth=main?114:40;
        titleBar.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(sideWidth)});
        titleBar.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star)});
        titleBar.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(sideWidth)});
        var mark=new Image{Source=AppAppearance.Logo,Width=20,Height=20,Margin=new Thickness(9,0,12,0),VerticalAlignment=VerticalAlignment.Center,HorizontalAlignment=HorizontalAlignment.Left,IsHitTestVisible=false};
        titleBar.Children.Add(mark);
        var title=new TextBlock{Text=window.Title,FontSize=12,FontWeight=FontWeights.SemiBold,Foreground=AppAppearance.Muted,HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center,TextTrimming=TextTrimming.CharacterEllipsis,IsHitTestVisible=false};
        Grid.SetColumn(title,1);titleBar.Children.Add(title);
        var buttons=new StackPanel{Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center,HorizontalAlignment=HorizontalAlignment.Right};
        Button Control(string symbol,string label,Action click)
        {
            var b=new Button{Content=symbol,Width=34,Height=32,MinHeight=28,Padding=new Thickness(0),Margin=new Thickness(3,0,0,0),Background=AppAppearance.Field,FontSize=14,ToolTip=label};
            System.Windows.Automation.AutomationProperties.SetName(b,label);
            b.Click+=(_,_)=>click();
            WindowChrome.SetIsHitTestVisibleInChrome(b,true);return b;
        }
        void ToggleMax(){if(main)window.WindowState=window.WindowState==WindowState.Maximized?WindowState.Normal:WindowState.Maximized;}
        if(main)
        {
            buttons.Children.Add(Control("−","Minimize",()=>window.WindowState=WindowState.Minimized));
            var max=Control("□","Maximize or restore",ToggleMax);
            buttons.Children.Add(max);
            window.StateChanged+=(_,_)=>{max.Content=window.WindowState==WindowState.Maximized?"❐":"□";shell.CornerRadius=new CornerRadius(window.WindowState==WindowState.Maximized?0:24);};
        }
        buttons.Children.Add(Control("×","Close",window.Close));
        Grid.SetColumn(buttons,2);titleBar.Children.Add(buttons);
        titleBar.MouseLeftButtonDown+=(_,e)=>{
            if(e.OriginalSource is DependencyObject source && IsButton(source,titleBar))return;
            if(e.ClickCount==2&&main){ToggleMax();e.Handled=true;return;}
            if(window.WindowState==WindowState.Normal&&e.LeftButton==MouseButtonState.Pressed)
                try{window.DragMove();}catch(InvalidOperationException){}
        };
        DockPanel.SetDock(titleBar,Dock.Top);layout.Children.Add(titleBar);
        layout.Children.Add(content);window.Content=shell;
    }
    static bool IsButton(DependencyObject? item,DependencyObject stop)
    {
        while(item!=null&&item!=stop)
        {
            if(item is Button)return true;
            if(item is Visual||item is System.Windows.Media.Media3D.Visual3D)item=VisualTreeHelper.GetParent(item);
            else item=LogicalTreeHelper.GetParent(item);
        }
        return false;
    }
}

public static class GlassDialog
{
    public static MessageBoxResult Show(Window owner,string message,string title="Universal Server Manager",MessageBoxButton buttons=MessageBoxButton.OK,MessageBoxImage icon=MessageBoxImage.None)
        =>Present(owner,message,title,buttons,icon);
    public static MessageBoxResult Show(string message,string title="Universal Server Manager",MessageBoxButton buttons=MessageBoxButton.OK,MessageBoxImage icon=MessageBoxImage.None)
        =>Present(null,message,title,buttons,icon);

    static MessageBoxResult Present(Window? owner,string message,string title,MessageBoxButton buttons,MessageBoxImage icon)
    {
        if(!Application.Current.Resources.Contains("GlassInk"))AppAppearance.Apply("System");
        var confirm=buttons==MessageBoxButton.YesNo;
        var result=confirm?MessageBoxResult.No:MessageBoxResult.OK;
        var window=new Window{Title=title,Width=510,SizeToContent=SizeToContent.Height,MaxHeight=Math.Max(260,SystemParameters.WorkArea.Height-48),Icon=AppAppearance.Logo};
        if(owner?.IsVisible==true)window.Owner=owner;
        var layout=new StackPanel{Margin=new Thickness(24,10,24,24)};
        var panel=new Border{CornerRadius=new CornerRadius(22),BorderBrush=AppAppearance.Border,BorderThickness=new Thickness(1),Background=AppAppearance.Surface,Padding=new Thickness(24)};
        var stack=new StackPanel();panel.Child=stack;
        var glyph=new TextBlock{Text=icon==MessageBoxImage.Error?"!":confirm?"!":"i",FontWeight=FontWeights.SemiBold,FontSize=23,Foreground=icon==MessageBoxImage.Error?AppAppearance.Danger:confirm?AppAppearance.Warning:AppAppearance.Accent,HorizontalAlignment=HorizontalAlignment.Center};
        var symbol=new Border{Width=48,Height=48,CornerRadius=new CornerRadius(24),Background=AppAppearance.Field,Child=glyph,HorizontalAlignment=HorizontalAlignment.Center,Margin=new Thickness(0,0,0,14)};
        glyph.VerticalAlignment=VerticalAlignment.Center;stack.Children.Add(symbol);
        stack.Children.Add(new TextBlock{Text=title,FontSize=21,FontWeight=FontWeights.SemiBold,Foreground=AppAppearance.Ink,TextAlignment=TextAlignment.Center,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,12)});
        var text=new TextBlock{Text=message,Foreground=AppAppearance.Ink,FontSize=14,TextWrapping=TextWrapping.Wrap,TextAlignment=TextAlignment.Center,LineHeight=21};
        stack.Children.Add(new ScrollViewer{Content=text,MaxHeight=Math.Min(320,SystemParameters.WorkArea.Height*0.38),VerticalScrollBarVisibility=ScrollBarVisibility.Auto});
        var actions=new Grid{Margin=new Thickness(0,24,0,0)};
        actions.ColumnDefinitions.Add(new ColumnDefinition());
        if(confirm)actions.ColumnDefinitions.Add(new ColumnDefinition());
        var cancel=new Button{Content=confirm?"Cancel":"OK",IsCancel=true,IsDefault=true,MinHeight=42,Margin=new Thickness(0,0,confirm?6:0,0)};
        cancel.Click+=(_,_)=>{result=confirm?MessageBoxResult.No:MessageBoxResult.OK;window.Close();};actions.Children.Add(cancel);
        if(confirm)
        {
            var proceed=new Button{Content="Confirm",MinHeight=42,Margin=new Thickness(6,0,0,0),Background=AppAppearance.Accent,Foreground=AppAppearance.AccentInk};
            proceed.Click+=(_,_)=>{result=MessageBoxResult.Yes;window.Close();};Grid.SetColumn(proceed,1);actions.Children.Add(proceed);
        }
        stack.Children.Add(actions);layout.Children.Add(panel);
        GlassChrome.Attach(window,layout);
        window.Loaded+=(_,_)=>cancel.Focus();
        window.ShowDialog();return result;
    }
}
