using Microsoft.Win32;
using System.ComponentModel;
using System.Windows.Data;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
namespace UniversalServerManager;

public static class AppAppearance
{
    // WPF may freeze shared Freezables when styles and templates use them.
    // A live binding keeps each theme brush and gradient stop non-freezable.
    public sealed class PaletteColor : INotifyPropertyChanged
    {
        Color color;
        public PaletteColor(Color initial) => color=initial;
        public Color Color
        {
            get=>color;
            set { if(color==value)return; color=value; PropertyChanged?.Invoke(this,new PropertyChangedEventArgs(nameof(Color))); }
        }
        public event PropertyChangedEventHandler? PropertyChanged;
    }
    static readonly Dictionary<DependencyObject,PaletteColor> colors=new();
    static Color Parse(string hex)=>(Color)ColorConverter.ConvertFromString(hex);
    static T Live<T>(T target,DependencyProperty property,Color color) where T:DependencyObject
    {
        var source=new PaletteColor(color);
        colors.Add(target,source);
        BindingOperations.SetBinding(target,property,new Binding(nameof(PaletteColor.Color)){Source=source,Mode=BindingMode.OneWay});
        return target;
    }
    static GradientStop Stop(string hex,double offset)=>Live(new GradientStop(Parse(hex),offset),GradientStop.ColorProperty,Parse(hex));
    public static readonly SolidColorBrush Canvas=Make("#F7F8FA"), Surface=Make("#FFFFFF"),
        Ink=Make("#253447"), Muted=Make("#64748B"), Border=Make("#E1E5EB"), Track=Make("#E8EBF0"),
        Success=Make("#15803D"), Warning=Make("#A16207"), Danger=Make("#DC2626"),
        Selected=Make("#DBEAFE"), Update=Make("#DCFCE7");
    public static readonly SolidColorBrush Solid=Make("#F8FAFF"), Field=Make("#BFFFFFFF"), Hover=Make("#2589B6FF"), Accent=Make("#2563EB"), AccentInk=Make("#FFFFFF");
    public static readonly GradientStop BackStart=Stop("#E8F0FF",0), BackMiddle=Stop("#F7F8FA",0.55), BackEnd=Stop("#E9F6F8",1);
    public static readonly LinearGradientBrush Backdrop=new(new GradientStopCollection{BackStart,BackMiddle,BackEnd},new Point(0,0),new Point(1,1));
    static ResourceDictionary? styles;
    static void InstallStyles()
    {
        var resources=Application.Current.Resources;
        foreach(var (key,brush) in new (string,Brush)[]{
            ("GlassInk",Ink),("GlassMuted",Muted),("GlassBorder",Border),("GlassField",Field),("GlassHover",Hover),
            ("GlassAccent",Accent),("GlassTrack",Track),("GlassSelected",Selected),("GlassSolid",Solid)})
            resources[key]=brush;
        if(styles==null){styles=new ResourceDictionary{Source=new Uri("pack://application:,,,/ServerManager;component/GlassControls.xaml",UriKind.Absolute)};resources.MergedDictionaries.Add(styles);}
    }
    public static ImageSource Logo { get; } = ReadLogo();
    static SolidColorBrush Make(string hex)=>Live(new SolidColorBrush(Parse(hex)),SolidColorBrush.ColorProperty,Parse(hex));
    static void Set(DependencyObject item,string hex)=>colors[item].Color=Parse(hex);
    static ImageSource ReadLogo()
    {
        using var resource=Assembly.GetExecutingAssembly().GetManifestResourceStream("USM.BrandIcon")??throw new InvalidDataException("Brand icon missing.");
        using var reader=new StreamReader(resource);
        byte[] icon=Convert.FromBase64String(reader.ReadToEnd().Trim());
        // The generated ICO contains one PNG image. Decode that frame directly to avoid legacy icon decoder restrictions.
        int count=BitConverter.ToInt32(icon,14), offset=BitConverter.ToInt32(icon,18);
        using var stream=new MemoryStream(icon,offset,count,false);
        var decoder=new PngBitmapDecoder(stream,BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad);
        var frame=decoder.Frames.OrderByDescending(f=>f.PixelWidth).First();
        frame.Freeze();return frame;
    }
    public static string Normalize(string? mode)=>mode is "Light" or "Dark" or "System"?mode:"System";
    static bool SystemDark()
    {
        try{return Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize","AppsUseLightTheme",1) is int n&&n==0;}
        catch{return false;}
    }
    static bool? lastDark;
    static string? lastMode;
    public static bool Apply(string? preference)
    {
        string mode=Normalize(preference);bool dark=mode=="Dark"||(mode=="System"&&SystemDark());
        if(lastDark==dark&&lastMode==mode)return false;
#pragma warning disable WPF0001
        Application.Current.ThemeMode=dark?ThemeMode.Dark:ThemeMode.Light;
#pragma warning restore WPF0001
        Set(Canvas,dark?"#111827":"#F7F8FA");
        Set(Surface,dark?"#C929354B":"#CCFFFFFF");
        Set(Ink,dark?"#E5E7EB":"#253447");
        Set(Muted,dark?"#A9B7C8":"#64748B");
        Set(Border,dark?"#53657790":"#B5FFFFFF");
        Set(Track,dark?"#45536C":"#DDE5F1");
        Set(Success,dark?"#4ADE80":"#15803D");
        Set(Warning,dark?"#FBBF24":"#A16207");
        Set(Danger,dark?"#F87171":"#DC2626");
        Set(Selected,dark?"#254669":"#DBEAFE");
        Set(Update,dark?"#184D37":"#DCFCE7");
        Set(Solid,dark?"#243047":"#F8FAFF");
        Set(Field,dark?"#A6324058":"#BFFFFFFF");
        Set(Hover,dark?"#407AA2E8":"#2589B6FF");
        Set(Accent,dark?"#86B6FF":"#2563EB");
        Set(AccentInk,dark?"#101827":"#FFFFFF");
        Set(BackStart,dark?"#101B31":"#E8F0FF");
        Set(BackMiddle,dark?"#212D43":"#F7F8FA");
        Set(BackEnd,dark?"#172C39":"#E9F6F8");
        InstallStyles();
        lastDark=dark;lastMode=mode;
        return true;
    }
}
