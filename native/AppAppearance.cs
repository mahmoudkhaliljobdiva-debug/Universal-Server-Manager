using Microsoft.Win32;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
namespace UniversalServerManager;

public static class AppAppearance
{
    public static readonly SolidColorBrush Canvas=Make("#F7F8FA"), Surface=Make("#FFFFFF"),
        Ink=Make("#253447"), Muted=Make("#64748B"), Border=Make("#E1E5EB"), Track=Make("#E8EBF0"),
        Success=Make("#15803D"), Warning=Make("#A16207"), Danger=Make("#DC2626"),
        Selected=Make("#DBEAFE"), Update=Make("#DCFCE7");
    public static ImageSource Logo { get; } = ReadLogo();
    static SolidColorBrush Make(string hex)=>new((Color)ColorConverter.ConvertFromString(hex));
    static void Set(SolidColorBrush brush,string hex)=>brush.Color=(Color)ColorConverter.ConvertFromString(hex);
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
        lastDark=dark;lastMode=mode;
#pragma warning disable WPF0001
        Application.Current.ThemeMode=dark?ThemeMode.Dark:ThemeMode.Light;
#pragma warning restore WPF0001
        Set(Canvas,dark?"#111827":"#F7F8FA");
        Set(Surface,dark?"#1F2937":"#FFFFFF");
        Set(Ink,dark?"#E5E7EB":"#253447");
        Set(Muted,dark?"#A9B7C8":"#64748B");
        Set(Border,dark?"#3A4657":"#E1E5EB");
        Set(Track,dark?"#354255":"#E8EBF0");
        Set(Success,dark?"#4ADE80":"#15803D");
        Set(Warning,dark?"#FBBF24":"#A16207");
        Set(Danger,dark?"#F87171":"#DC2626");
        Set(Selected,dark?"#254669":"#DBEAFE");
        Set(Update,dark?"#184D37":"#DCFCE7");
        return true;
    }
}
