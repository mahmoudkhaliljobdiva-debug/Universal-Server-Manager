using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
namespace UniversalServerManager;

public sealed record NativeRelease(Version Version, string Tag, long ExeId, long Size, long HashId, bool PublicAccess);
public sealed record DownloadProgress(long Received, long Total);
public static class NativeUpdater
{
    const string Repo = "mahmoudkhaliljobdiva-debug/Universal-Server-Manager";
    const long MaxSize = 500L * 1024 * 1024;
    static readonly HttpClient Http = new(new HttpClientHandler { AllowAutoRedirect = true, MaxAutomaticRedirections = 5 }) { Timeout = TimeSpan.FromMinutes(10) };
    public static Version Current => Assembly.GetExecutingAssembly().GetName().Version ?? new Version(0,0,0,0);
    static async Task<string> Token(CancellationToken ct)
    {
        string saved=CredentialVault.UpdateToken();
        if(!string.IsNullOrEmpty(saved))return saved;
        var psi = new ProcessStartInfo("gh") { UseShellExecute=false, CreateNoWindow=true, RedirectStandardOutput=true, RedirectStandardError=true };
        psi.ArgumentList.Add("auth"); psi.ArgumentList.Add("token"); psi.ArgumentList.Add("--hostname"); psi.ArgumentList.Add("github.com");
        try
        {
            using var p=Process.Start(psi) ?? throw new InvalidOperationException();
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct); timeout.CancelAfter(TimeSpan.FromSeconds(12));
            using var cancel=timeout.Token.Register(()=>{try{if(!p.HasExited)p.Kill(true);}catch{}});
            var stdout=p.StandardOutput.ReadToEndAsync(timeout.Token);
            var stderr=p.StandardError.ReadToEndAsync(timeout.Token);
            await p.WaitForExitAsync(timeout.Token); var token=(await stdout).Trim(); await stderr;
            if(p.ExitCode!=0||token.Length<10||token.Any(char.IsWhiteSpace))throw new InvalidOperationException();
            return token;
        }
        catch(OperationCanceledException) when(ct.IsCancellationRequested){throw;}
        catch{throw new InvalidOperationException("Update access is not configured. Open Settings → Configure update access to save your authorized read-only token, or use an existing GitHub CLI login.");}
    }
    static async Task<HttpResponseMessage> Get(string endpoint,string? token,string accept,CancellationToken ct)
    {
        using var request=new HttpRequestMessage(HttpMethod.Get,"https://api.github.com/repos/"+Repo+endpoint);
        if(!string.IsNullOrEmpty(token))request.Headers.Authorization=new AuthenticationHeaderValue("Bearer",token);
        request.Headers.UserAgent.ParseAdd("UniversalServerManager/1.0");
        request.Headers.Accept.ParseAdd(accept);
        request.Headers.Add("X-GitHub-Api-Version","2022-11-28");
        var response=await Http.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,ct);
        if(!response.IsSuccessStatusCode){int status=(int)response.StatusCode;response.Dispose();throw new HttpRequestException("Update service returned HTTP "+status+".",null,(System.Net.HttpStatusCode)status);}
        if(response.RequestMessage?.RequestUri?.Scheme!="https"){response.Dispose();throw new InvalidOperationException("Insecure redirect rejected.");}
        return response;
    }
    public static async Task<NativeRelease?> CheckAsync(CancellationToken ct)
    {
        string? token=null;
        HttpResponseMessage reply;
        try{reply=await Get("/releases?per_page=100",null,"application/vnd.github+json",ct);}
        catch(HttpRequestException e) when(e.StatusCode==System.Net.HttpStatusCode.NotFound||e.StatusCode==System.Net.HttpStatusCode.Unauthorized)
        {
            try{token=await Token(ct);}
            catch(InvalidOperationException){throw new InvalidOperationException("The update repository is not publicly accessible yet. Contact the application publisher.");}
            reply=await Get("/releases?per_page=100",token,"application/vnd.github+json",ct);
        }
        using var response=reply;
        using var stream=await response.Content.ReadAsStreamAsync(ct);
        using var json=await JsonDocument.ParseAsync(stream,cancellationToken:ct);
        NativeRelease? best=null;
        foreach(var release in json.RootElement.EnumerateArray())
        {
            if(release.GetProperty("draft").GetBoolean())continue;
            string tag=release.GetProperty("tag_name").GetString()??"";
            if(!Regex.IsMatch(tag,@"\Anative-v[0-9]+\.[0-9]+\.[0-9]+\z")||!Version.TryParse(tag[8..],out var v))continue;
            var normalized=new Version(v.Major,v.Minor,v.Build,0);
            if(normalized<=Current||(best!=null&&normalized<=best.Version))continue;
            long exe=0,hash=0,size=0;
            foreach(var asset in release.GetProperty("assets").EnumerateArray())
            {
                if(asset.GetProperty("state").GetString()!="uploaded")continue;
                string name=asset.GetProperty("name").GetString()??"";
                if(name=="ServerManager.exe"){exe=asset.GetProperty("id").GetInt64();size=asset.GetProperty("size").GetInt64();}
                if(name=="SHA256.txt"&&asset.GetProperty("size").GetInt64()<=1024)hash=asset.GetProperty("id").GetInt64();
            }
            if(exe>0&&hash>0&&size>0&&size<=MaxSize)best=new(normalized,tag,exe,size,hash,token==null);
        }
        return best;
    }
    public static async Task<(string File,string Hash)> DownloadAsync(NativeRelease release,IProgress<DownloadProgress> progress,CancellationToken ct)
    {
        string target=Environment.ProcessPath??throw new InvalidOperationException("Executable path is unavailable.");
        string staged=Path.Combine(Path.GetDirectoryName(target)!, ".usm-update-"+Guid.NewGuid().ToString("N")+".tmp");
        string? token=release.PublicAccess?null:await Token(ct);
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);timeout.CancelAfter(TimeSpan.FromMinutes(15));ct=timeout.Token;
        try
        {
            using var hashResponse=await Get("/releases/assets/"+release.HashId,token,"application/octet-stream",ct);
            using var hashStream=await hashResponse.Content.ReadAsStreamAsync(ct);
            byte[] hashBytes=new byte[1025];int hashCount=0,n;
            while(hashCount<hashBytes.Length&&(n=await hashStream.ReadAsync(hashBytes.AsMemory(hashCount),ct))>0)hashCount+=n;
            if(hashCount>1024)throw new InvalidDataException("Invalid checksum asset.");
            string expected=System.Text.Encoding.UTF8.GetString(hashBytes,0,hashCount).Trim().Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()??"";
            if(!Regex.IsMatch(expected,@"\A[a-fA-F0-9]{64}\z"))throw new InvalidDataException("Invalid checksum.");
            using var response=await Get("/releases/assets/"+release.ExeId,token,"application/octet-stream",ct);
            using var source=await response.Content.ReadAsStreamAsync(ct);
            using var digest=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            long total=0;
            await using(var dest=new FileStream(staged,FileMode.CreateNew,FileAccess.Write,FileShare.None,65536,true))
            {
                byte[] buffer=new byte[65536];
                var clock=Stopwatch.StartNew();
                while((n=await source.ReadAsync(buffer,ct))>0)
                {
                    total+=n;if(total>release.Size||total>MaxSize)throw new InvalidDataException("Unexpected download size.");
                    digest.AppendData(buffer,0,n);await dest.WriteAsync(buffer.AsMemory(0,n),ct);
                    if(clock.ElapsedMilliseconds>=80){progress.Report(new(total,release.Size));clock.Restart();}
                }
                await dest.FlushAsync(ct);
            }
            if(total!=release.Size||!Convert.ToHexString(digest.GetHashAndReset()).Equals(expected,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("Downloaded file failed SHA256 verification.");
            using(var f=File.OpenRead(staged)){if(f.ReadByte()!='M'||f.ReadByte()!='Z')throw new InvalidDataException("Not a Windows executable.");}
            progress.Report(new(total,release.Size));return(staged,expected);
        }
        catch{try{File.Delete(staged);}catch{}throw;}
    }
    public static void StartReplacement(string staged,string hash)
    {
        string target=Environment.ProcessPath??throw new InvalidOperationException("Executable path missing.");
        string helperDir=Path.Combine(Path.GetTempPath(),"USM-helper-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(helperDir);
        string helper=Path.Combine(helperDir,"Updater.exe");
        File.Copy(target,helper);
        using var parent=Process.GetCurrentProcess();
        var psi=new ProcessStartInfo(helper){UseShellExecute=false,CreateNoWindow=true};
        foreach(var a in new[]{"--apply-update",parent.Id.ToString(),parent.StartTime.ToUniversalTime().Ticks.ToString(),target,staged,hash})psi.ArgumentList.Add(a);
        if(Process.Start(psi)==null)throw new InvalidOperationException("Unable to start update helper.");
    }
    public static int Apply(string[] args)
    {
        try
        {
            if(args.Length!=6||!int.TryParse(args[1],out int pid)||!long.TryParse(args[2],out long start)||!Regex.IsMatch(args[5],@"\A[a-fA-F0-9]{64}\z"))throw new InvalidDataException("Invalid update arguments.");
            string target=Path.GetFullPath(args[3]),staged=Path.GetFullPath(args[4]);
            if(!string.Equals(Path.GetDirectoryName(target),Path.GetDirectoryName(staged),StringComparison.OrdinalIgnoreCase)||!Path.GetFileName(staged).StartsWith(".usm-update-",StringComparison.Ordinal)||!staged.EndsWith(".tmp",StringComparison.Ordinal)||!target.EndsWith(".exe",StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("Invalid update location.");
            Process? parent=null;
            try{parent=Process.GetProcessById(pid);}catch(ArgumentException){}
            using(parent)
            {
                if(parent!=null&&parent.StartTime.ToUniversalTime().Ticks==start&&!parent.WaitForExit(60000))throw new InvalidOperationException("Close the application before updating.");
            }
            using(var f=File.OpenRead(staged))
                if(!Convert.ToHexString(SHA256.HashData(f)).Equals(args[5],StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("Update checksum mismatch.");
            string backup=target+".bak";
            File.Replace(staged,target,backup);
            try
            {
                var psi=new ProcessStartInfo(target){UseShellExecute=false};
                if(Process.Start(psi)==null)throw new InvalidOperationException("Restart failed.");
            }
            catch
            {
                File.Replace(backup,target,null);
                Process.Start(new ProcessStartInfo(target){UseShellExecute=false});
                throw;
            }
            return 0;
        }
        catch(Exception e){GlassDialog.Show("Update could not be completed. Your previous EXE is retained if replacement occurred.\n"+e.Message,"Update failed",MessageBoxButton.OK,MessageBoxImage.Error);return 1;}
    }
}
public sealed class UpdateDialog : Window
{
    readonly NativeRelease release;
    readonly CancellationTokenSource cancel=new();
    readonly ProgressBar bar=new(){Height=12,Minimum=0,Maximum=100,IsIndeterminate=true};
    readonly TextBlock status=new(){Text="Connecting to update service…",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,12,0,12)};
    readonly Button button=new(){Content="Cancel",Padding=new Thickness(12,7,12,7),HorizontalAlignment=HorizontalAlignment.Right};
    bool ready,applying,failed,finished;
    string? file,hash;
    public bool RestartRequested {get;private set;}
    public UpdateDialog(Window owner,NativeRelease release)
    {
        this.release=release;Owner=owner;Icon=AppAppearance.Logo;Background=AppAppearance.Canvas;Foreground=AppAppearance.Ink;Title="Application update";Width=Math.Min(540,SystemParameters.WorkArea.Width-36);SizeToContent=SizeToContent.Height;ResizeMode=ResizeMode.NoResize;WindowStartupLocation=WindowStartupLocation.CenterOwner;
        var p=new StackPanel{Margin=new Thickness(0)};
        var glass=new Border{Background=AppAppearance.Surface,BorderBrush=AppAppearance.Border,BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(22),Padding=new Thickness(24),Child=p,Margin=new Thickness(20,10,20,20)};
        GlassChrome.Attach(this,glass);
        p.Children.Add(new TextBlock{Text="Update to "+release.Version.ToString(3),TextAlignment=TextAlignment.Center,FontSize=23,FontWeight=FontWeights.SemiBold,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,12)});
        p.Children.Add(new TextBlock{Text="Your settings and servers will be preserved. Downloading the new Windows executable.",TextAlignment=TextAlignment.Center,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,12)});
        status.TextAlignment=TextAlignment.Center;
        button.HorizontalAlignment=HorizontalAlignment.Stretch;
        bar.Height=12;
        p.Children.Add(bar);p.Children.Add(status);p.Children.Add(button);
        button.Click+=(_,_)=>{if(failed){Close();return;}if(!ready){cancel.Cancel();button.IsEnabled=false;status.Text="Cancelling…";}else{try{NativeUpdater.StartReplacement(file!,hash!);applying=true;RestartRequested=true;DialogResult=true;}catch(Exception e){status.Text=e.Message;}}};
        Closing+=(_,e)=>{if(!finished){cancel.Cancel();e.Cancel=true;}else if(!applying&&file!=null){try{File.Delete(file);}catch{}}};
        Loaded+=async(_,_)=>await Begin();
    }
    async Task Begin()
    {
        try
        {
            var progress=new Progress<DownloadProgress>(p=>{if(ready||finished)return;bar.IsIndeterminate=false;double percent=p.Received*100.0/p.Total;bar.BeginAnimation(ProgressBar.ValueProperty,new DoubleAnimation(percent,TimeSpan.FromMilliseconds(140)){EasingFunction=new QuadraticEase{EasingMode=EasingMode.EaseOut}});status.Text=$"{percent:0.0}% · {p.Received/1048576.0:0.0} / {p.Total/1048576.0:0.0} MB";});
            var result=await NativeUpdater.DownloadAsync(release,progress,cancel.Token);
            file=result.File;hash=result.Hash;ready=true;finished=true;bar.IsIndeterminate=false;bar.BeginAnimation(ProgressBar.ValueProperty,null);bar.Value=100;status.Text="Download verified. Ready to install and restart.";button.Content="Restart and update";button.IsEnabled=true;
        }
        catch(OperationCanceledException){finished=true;DialogResult=false;}
        catch(Exception e){finished=true;ready=true;failed=true;bar.IsIndeterminate=false;status.Text=e.Message;button.Content="Close";button.IsEnabled=true;}
    }
}
