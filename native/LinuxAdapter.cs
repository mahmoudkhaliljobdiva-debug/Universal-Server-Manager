using System.Diagnostics;
using Renci.SshNet;
using Renci.SshNet.Common;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
namespace UniversalServerManager;
public record Result(int ExitCode, string Output);
public record Metrics(int? Disk, int? Inodes, int? Ram);
public interface IServerAdapter
{
    string Kind { get; }
    Task<Result> ExecuteAsync(Server server, string action, CancellationToken ct);
    Metrics ParseHealth(string output);
}
public sealed class LinuxAdapter : IServerAdapter
{
    public string Kind => "Linux";
    static readonly IReadOnlyDictionary<string,string> Commands = new Dictionary<string,string>
    {
        ["health"] = "LC_ALL=C df -P -k && printf '\\n__INODES__\\n' && LC_ALL=C df -P -i && printf '\\n__MEMORY__\\n' && LC_ALL=C free -k",
        ["disk"] = "LC_ALL=C df -h",
        ["disk-inodes"] = "LC_ALL=C df -h && LC_ALL=C df -i",
        ["containers"] = "docker --host unix:///var/run/docker.sock ps",
        ["candidate-logs"] = "tail -n 100 /var/local/jobdiva/log/candidate-module.log",
        ["scan"] = "LC_ALL=C df -h; printf '\\nLargest directories on root filesystem (KiB)\\n'; LC_ALL=C du -x -k --max-depth=1 / 2>/dev/null | sort -nr | head -20",
        ["oldlogs"] = "LC_ALL=C find /var/log -xdev -type f -name '*.log*' -mtime +30 -printf '%s %p\\n' | sort -nr | head -100",
        ["dockerfs"] = "root=$(docker --host unix:///var/run/docker.sock info --format '{{.DockerRootDir}}') && test -n \"$root\" && LC_ALL=C df -P -k -- \"$root\"",
        ["autoprune"] = "root=$(docker --host unix:///var/run/docker.sock info --format '{{.DockerRootDir}}') && test -n \"$root\" && report=$(LC_ALL=C df -P -k -- \"$root\") && printf '%s\\n' \"$report\" && pct=$(printf '%s\\n' \"$report\" | awk 'NR==2 {sub(/%$/, \"\", $5); print $5}') && case \"$pct\" in ''|*[!0-9]*) exit 2;; esac && if [ \"$pct\" -ge 80 ]; then docker --host unix:///var/run/docker.sock builder prune -f --filter until=24h; else printf 'USM_AUTO_SKIPPED: Docker filesystem below 80%%\\n'; fi",
        ["inodes"] = "LC_ALL=C df -i",
        ["ram"] = "LC_ALL=C free -h",
        ["docker"] = "docker --host unix:///var/run/docker.sock system df",
        ["logs"] = "find /var/log -type f -name '*.log' -size +100M -print",
        ["journal"] = "journalctl --disk-usage",
        ["prune"] = "docker --host unix:///var/run/docker.sock builder prune -f"
    };
    public static bool Valid(Server s) =>
        !string.IsNullOrWhiteSpace(s.Name) && s.Name.Length <= 100 &&
        Regex.IsMatch(s.Host, @"\A[A-Za-z0-9][A-Za-z0-9.:-]{0,252}\z") &&
        Regex.IsMatch(s.User, @"\A[A-Za-z0-9_][A-Za-z0-9_.-]{0,63}\z") &&
        s.Port is >= 1 and <= 65535 && s.Type == "Linux" &&
        s.Authentication is "OpenSSH" or "Password" or "Private key file" &&
        s.Elevation is "None" or "Sudo" or "Su" &&
        Regex.IsMatch(s.ElevationUser, @"\A[A-Za-z0-9_][A-Za-z0-9_.-]{0,63}\z") &&
        (string.IsNullOrEmpty(s.HostFingerprint)||Regex.IsMatch(s.HostFingerprint,@"\A(?:SHA256:)?[A-Za-z0-9+/]{43}\z"));
    public Task<Result> ExecuteAsync(Server s, string action, CancellationToken ct)
    {
        if(action=="autoprune")throw new ArgumentException("Scheduled cleanup requires a critical threshold.");
        if (!Valid(s) || !Commands.TryGetValue(action, out var command))
            throw new ArgumentException("Invalid server or operation");
        bool elevate=s.Elevation!="None" && (s.ElevateMonitoring || action is "docker" or "logs" or "journal" or "prune" or "scan" or "oldlogs" or "dockerfs" or "autoprune");
        return ExecuteCommandAsync(s,command,elevate,ct);
    }
    internal Task<Result> ExecuteScheduledActionAsync(Server s,CleanupScript script,int critical,CancellationToken ct)
    {
        if(!Valid(s)||critical is <1 or >100)throw new ArgumentException("Invalid server or threshold.");
        var action=CleanupPolicy.ScheduledAction(script,s)??throw new InvalidOperationException("Operation is manual only.");
        string command=Commands[action];
        if(action=="autoprune")command=command.Replace("-ge 80","-ge "+critical.ToString(System.Globalization.CultureInfo.InvariantCulture)).Replace("below 80%%","below "+critical.ToString(System.Globalization.CultureInfo.InvariantCulture)+"%%");
        bool elevate=script.RequiresElevation||s.ElevateMonitoring&&s.Elevation!="None";
        return ExecuteCommandAsync(s,command,elevate,ct);
    }
    // This path is called only by the manual script runner, never the scheduler.
    internal Task<Result> ExecuteReviewedScriptAsync(Server s,CleanupScript script,bool elevate,CancellationToken ct)
    {
        if(!Valid(s))throw new ArgumentException("Invalid server.");
        if(!script.AppliesTo(s)||script.ReviewOnly||(script.RequiresElevation&&!elevate))throw new InvalidOperationException("Script is not authorized for this target or privilege mode.");
        string body=CleanupScriptRules.Normalize(script.Body);
        if(elevate&&s.Elevation=="None")throw new InvalidOperationException("Configure privilege escalation on this server first.");
        // Encode the reviewed script as a single argument so line endings and quoting are preserved.
        // Bash is required on the remote Linux host. No uploaded script executes locally.
        string encoded=Convert.ToBase64String(Encoding.UTF8.GetBytes(body));
        string command="bash -c "+Quote("set -o pipefail; printf '%s' "+Quote(encoded)+" | base64 -d | bash");
        if(elevate&&Encoding.UTF8.GetByteCount(command)>2000)
            throw new InvalidOperationException("This script is too long for the interactive elevation channel. Use a shorter script or run without app-managed elevation.");
        return ExecuteCommandAsync(s,command,elevate,ct);
    }
    async Task<Result> ExecuteCommandAsync(Server s,string command,bool elevate,CancellationToken ct)
    {
        var secrets=CredentialVault.Get(s);
        string elevationPassword=secrets.ElevationPassword;
        if(s.Elevation=="Sudo"&&string.IsNullOrEmpty(elevationPassword))elevationPassword=secrets.SshPassword;
        bool interactive=elevate&&(s.Elevation=="Su"||!string.IsNullOrEmpty(elevationPassword));
        if(s.Authentication=="OpenSSH"&&interactive)throw new InvalidOperationException("Password-based elevation needs SSH password or an explicit private key file. For existing OpenSSH keys/agent, use passwordless sudo if authorized.");
        if(elevate&&s.Elevation=="Su"&&string.IsNullOrEmpty(elevationPassword))throw new InvalidOperationException("Enter the target user's su password in the server settings.");
        if(s.Authentication!="OpenSSH")
        {
            try { return await Task.Run(()=>RunManaged(s,command,elevate,elevationPassword,secrets,ct),ct); }
            catch(OperationCanceledException){throw;}
            catch(Exception ex){throw new InvalidOperationException(CredentialVault.Redact(ex.Message,secrets));}
        }
        if(elevate)command="sudo -n -u "+s.ElevationUser+" -- sh -c "+Quote(command);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(90));
        var exe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "System32", "OpenSSH", "ssh.exe");
        if (!File.Exists(exe)) throw new FileNotFoundException("Windows OpenSSH Client is required.");
        var psi = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (string arg in new[] {"-o","BatchMode=yes","-o","StrictHostKeyChecking=yes","-o","ConnectTimeout=10","-o","ClearAllForwardings=yes","-o","ForwardAgent=no","-o","PermitLocalCommand=no","-p",s.Port.ToString(),"-l",s.User,"--",s.Host,command}) psi.ArgumentList.Add(arg);
        using var p = Process.Start(psi) ?? throw new InvalidOperationException("Cannot start SSH.");
        using var kill = timeout.Token.Register(() => { try { if (!p.HasExited) p.Kill(true); } catch {} });
        var stdout = ReadLimited(p.StandardOutput);
        var stderr = ReadLimited(p.StandardError);
        await p.WaitForExitAsync(timeout.Token);
        var output = await stdout + "\n" + await stderr;
        return new(p.ExitCode, CredentialVault.Redact(output,secrets));
    }
    static string Quote(string value)=>"'"+value.Replace("'","'\"'\"'")+"'";
    static Result RunManaged(Server s,string command,bool elevate,string elevationPassword,ServerSecrets secrets,CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var key=s.Authentication=="Private key file"
            ? (string.IsNullOrEmpty(secrets.KeyPassphrase)?new PrivateKeyFile(s.KeyPath):new PrivateKeyFile(s.KeyPath,secrets.KeyPassphrase)) : null;
        AuthenticationMethod auth=s.Authentication=="Password"
            ? new PasswordAuthenticationMethod(s.User, !string.IsNullOrEmpty(secrets.SshPassword)?secrets.SshPassword:throw new InvalidOperationException("Enter an SSH password in server settings."))
            : new PrivateKeyAuthenticationMethod(s.User,key!);
        var info=new ConnectionInfo(s.Host,s.Port,s.User,auth){Timeout=TimeSpan.FromSeconds(15)};
        using var client=new SshClient(info);
        string? observed=null;
        client.HostKeyReceived+=(_,e)=>{
            string presented="SHA256:"+e.FingerPrintSHA256;
            string expected=s.HostFingerprint.StartsWith("SHA256:",StringComparison.Ordinal)?s.HostFingerprint:"SHA256:"+s.HostFingerprint;
            e.CanTrust=string.Equals(expected,presented,StringComparison.Ordinal);
            if(!e.CanTrust)observed=presented+" ("+e.HostKeyName+")";
        };
        using var cancel=ct.Register(()=>{try{client.Dispose();}catch{}});
        try{client.Connect();}
        catch when(observed!=null){throw new InvalidOperationException("SSH host key not trusted. Presented fingerprint: "+observed+". Verify independently with your administrator, then save the verified fingerprint in server settings. No password was sent.");}
        ct.ThrowIfCancellationRequested();
        Result result;
        if(elevate&&(s.Elevation=="Su"||!string.IsNullOrEmpty(elevationPassword)))
            result=RunElevated(client,s,command,elevationPassword,ct);
        else
        {
            if(elevate)command="sudo -n -u "+s.ElevationUser+" -- sh -c "+Quote(command);
            using var cmd=client.CreateCommand(command);
            cmd.CommandTimeout=TimeSpan.FromSeconds(75);
            var output=cmd.Execute();
            result=new(cmd.ExitStatus??1,output+"\n"+cmd.Error);
        }
        string clean=CredentialVault.Redact(result.Output,secrets);
        if(clean.Length>65536)clean=clean[..65536]+"\n[Output truncated]";
        return new(result.ExitCode,clean);
    }
    static Result RunElevated(SshClient client,Server s,string command,string password,CancellationToken ct)
    {
        // A PTY is required by many su/PAM installations. Never place passwords in command lines.
        using var shell=client.CreateShellStream("dumb",160,50,0,0,8192);
        string nonce=Guid.NewGuid().ToString("N");
        string ready="USM_READY_"+nonce, done="USM_DONE_"+nonce, prompt="USM_PASS_"+nonce;
        string Emit(string marker)=>"printf '\\n%s\\n' "+Quote(marker[..8])+Quote(marker[8..]);
        var timeout=TimeSpan.FromSeconds(12);
        shell.WriteLine("stty -echo && "+Emit(ready));
        if(shell.Expect(new Regex(@"(?m)^"+Regex.Escape(ready)+@"\r?$"),timeout)==null)throw new InvalidOperationException("Unable to establish a safe terminal for elevation.");
        ct.ThrowIfCancellationRequested();
        // Capture the exit status outside su/sudo. A random line marker avoids interpreting echoed commands.
        string invocation=s.Elevation=="Su"
            ? "LC_ALL=C su - "+s.ElevationUser+" -c "+Quote(command)
            : "LC_ALL=C sudo -S -k -p "+Quote(prompt)+" -u "+s.ElevationUser+" -- sh -c "+Quote(command);
        shell.WriteLine("printf '\\n'; "+invocation+"; usm_rc=$?; printf '\\n%s:%s\\n' "+Quote(done[..8])+Quote(done[8..])+" \"$usm_rc\"");
        string promptPattern=s.Elevation=="Su"?@"(?im)(?:^|\n)Password:[ \t]*":Regex.Escape(prompt);
        string donePattern=@"(?m)^"+Regex.Escape(done)+@":([0-9]+)\r?$";
        var combined=new Regex("(?:"+promptPattern+")|(?:"+donePattern+")");
        string? first=shell.Expect(combined,TimeSpan.FromSeconds(25));
        if(first==null)throw new InvalidOperationException("Elevation did not return a recognized password prompt or completion marker.");
        var completed=Regex.Match(first,donePattern);
        string output;
        if(completed.Success)output=first[..completed.Index];
        else
        {
            if(string.IsNullOrEmpty(password))throw new InvalidOperationException("An elevation password is required.");
            ct.ThrowIfCancellationRequested();
            shell.WriteLine(password);
            string? next=shell.Expect(combined,TimeSpan.FromSeconds(75));
            if(next==null)throw new InvalidOperationException("Elevated command timed out.");
            completed=Regex.Match(next,donePattern);
            if(!completed.Success)throw new InvalidOperationException("Elevation password rejected or additional authentication required.");
            output=next[..completed.Index]; // Never log the prompt transcript.
        }
        return new(int.Parse(completed.Groups[1].Value,System.Globalization.CultureInfo.InvariantCulture),output);
    }
    static async Task<string> ReadLimited(StreamReader reader)
    {
        var sb = new StringBuilder();
        char[] buffer = new char[4096];
        int n;
        while ((n = await reader.ReadAsync(buffer.AsMemory())) > 0)
            if (sb.Length < 32768) sb.Append(buffer, 0, Math.Min(n, 32768-sb.Length));
        return sb.ToString();
    }
    static int? MaxPercent(string text)
    {
        int? max = null;
        foreach (var line in text.Split('\n'))
        {
            var f = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (f.Length < 6 || f[0].StartsWith("tmpfs") || f[0] is "devtmpfs" or "overlay" or "udev") continue;
            if (f[4].EndsWith('%') && int.TryParse(f[4].TrimEnd('%'), out int n) && n >= 0)
                max = Math.Max(max ?? 0, n);
        }
        return max;
    }
    public Metrics ParseHealth(string output)
    {
        var p = output.Split("__INODES__");
        if (p.Length != 2) return new(null,null,null);
        var q = p[1].Split("__MEMORY__");
        if (q.Length != 2) return new(null,null,null);
        int? ram = null;
        foreach(var line in q[1].Split('\n'))
        {
            var f = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (f.Length >= 7 && f[0] == "Mem:" && long.TryParse(f[1], out long total) && long.TryParse(f[6], out long available) && total > 0 && available >= 0 && available <= total)
                ram = (int)((total-available)*100.0/total);
        }
        return new(MaxPercent(p[0]),MaxPercent(q[0]),ram);
    }
}
