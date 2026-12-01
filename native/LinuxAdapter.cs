using System.Diagnostics;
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
        ["inodes"] = "LC_ALL=C df -i",
        ["ram"] = "LC_ALL=C free -h",
        ["docker"] = "docker system df",
        ["logs"] = "find /var/log -type f -name '*.log' -size +100M -print",
        ["journal"] = "journalctl --disk-usage",
        ["prune"] = "docker builder prune -f"
    };
    public static bool Valid(Server s) =>
        !string.IsNullOrWhiteSpace(s.Name) && s.Name.Length <= 100 &&
        Regex.IsMatch(s.Host, @"\A[A-Za-z0-9][A-Za-z0-9.:-]{0,252}\z") &&
        Regex.IsMatch(s.User, @"\A[A-Za-z0-9_][A-Za-z0-9_.-]{0,63}\z") &&
        s.Port is >= 1 and <= 65535 && s.Type == "Linux";
    public async Task<Result> ExecuteAsync(Server s, string action, CancellationToken ct)
    {
        if (!Valid(s) || !Commands.TryGetValue(action, out var command))
            throw new ArgumentException("Invalid server or operation");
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
        return new(p.ExitCode, output);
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
