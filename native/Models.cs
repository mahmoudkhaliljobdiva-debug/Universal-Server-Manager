using System.IO;
using System.Text.Json;
namespace UniversalServerManager;
public sealed class Server
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    public string Host { get; set; } = "";
    public string User { get; set; } = "";
    public int Port { get; set; } = 22;
    public string Env { get; set; } = "Development";
    public string Type { get; set; } = "Linux";
    public string Authentication { get; set; } = "OpenSSH";
    public string KeyPath { get; set; } = "";
    public string HostFingerprint { get; set; } = "";
    public string Elevation { get; set; } = "None";
    public string ElevationUser { get; set; } = "root";
    public bool ElevateMonitoring { get; set; }
    public bool AutoCleanup { get; set; } // Legacy policy; not used by the runbook scheduler.
    public bool RunbookScheduleEnabled { get; set; }
    public DateTimeOffset? LastAutoCleanupAttempt { get; set; }
    public int? Disk { get; set; }
    public int? Inodes { get; set; }
    public int? Ram { get; set; }
    public string Status { get; set; } = "Not checked";
    public string Last { get; set; } = "";
}
public sealed record CleanupScript(string Id,string Title,string Body)
{
    public string TargetHost { get; init; } = "";
    public int TargetPort { get; init; } = 22;
    public string Notes { get; init; } = "";
    public bool RequiresElevation { get; init; }
    public bool ReviewOnly { get; init; }
    public bool AppliesTo(Server s)=>string.IsNullOrEmpty(TargetHost)||(string.Equals(TargetHost,s.Host,StringComparison.OrdinalIgnoreCase)&&TargetPort==s.Port);
}
public sealed record Entry(string Time, string Server, string Action, string Status, string Output);
public sealed class State
{
    public int SchemaVersion { get; set; } = 1;
    public string Theme { get; set; } = "System";
    public List<Server> Servers { get; set; } = new();
    public List<CleanupScript> CleanupScripts { get; set; } = new();
    public List<Entry> History { get; set; } = new();
    public int Warning { get; set; } = 75;
    public int Critical { get; set; } = 85;
    public bool ScheduleEnabled { get; set; }
    public int ScheduleMinutes { get; set; } = 15;
}
public sealed class StateStore
{
    readonly bool memoryOnly;
    readonly string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "UniversalServerManager", "native-state.json");
    static readonly JsonSerializerOptions Options = new() { PropertyNameCaseInsensitive = true, WriteIndented = true };
    public State Data { get; }
    public StateStore(bool memoryOnly = false)
    {
        this.memoryOnly = memoryOnly;
        if (memoryOnly) { Data = new(); return; }
        string legacy = Path.Combine(Path.GetDirectoryName(path)!, "state.json");
        string source = File.Exists(path) ? path : legacy;
        Data = File.Exists(source) ? JsonSerializer.Deserialize<State>(File.ReadAllText(source), Options) ?? throw new InvalidDataException("Invalid state") : new();
        if (Data.SchemaVersion != 1) throw new InvalidDataException("Unsupported state schema. Preserve the data and use the compatible version.");
        if (source == legacy)
        {
            foreach (var s in Data.Servers) { s.Disk = s.Inodes = s.Ram = null; s.Status = "Not checked"; s.Last = ""; }
            Save();
        }
    }
    public void Save()
    {
        if (memoryOnly) return;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(Data, Options));
        if (File.Exists(path)) File.Replace(temp, path, path + ".bak");
        else File.Move(temp, path);
    }
}
