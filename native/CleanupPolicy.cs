namespace UniversalServerManager;

// A conservative, explicitly authorized policy; no arbitrary file deletion.
public static class CleanupPolicy
{
    public const int Threshold=80;
    public const int CooldownHours=24;
    public static bool Eligible(Server s,DateTimeOffset now)
    {
        if(!s.AutoCleanup||s.Type!="Linux"||string.Equals(s.Env,"Production",StringComparison.OrdinalIgnoreCase))return false;
        if(s.Disk is null||s.Disk<Threshold||s.Status!="Connected")return false;
        return s.LastAutoCleanupAttempt is null||now-s.LastAutoCleanupAttempt.Value>=TimeSpan.FromHours(CooldownHours);
    }
}
