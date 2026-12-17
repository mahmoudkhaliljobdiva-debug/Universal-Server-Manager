namespace UniversalServerManager;

public static class CleanupPolicy
{
    public const int CooldownHours=24;
    public static bool Eligible(Server s,DateTimeOffset now,int critical)
    {
        if(critical is <1 or >100||!s.RunbookScheduleEnabled||s.Type!="Linux"||string.Equals(s.Env,"Production",StringComparison.OrdinalIgnoreCase))return false;
        if(s.Disk is null||s.Disk<critical||s.Status!="Connected")return false;
        return s.LastAutoCleanupAttempt is null||now-s.LastAutoCleanupAttempt.Value>=TimeSpan.FromHours(CooldownHours);
    }

    // Only exact, understood commands may be scheduled. Imported content is never
    // executed as arbitrary shell code by the scheduler.
    public static string? ScheduledAction(CleanupScript script,Server s)
    {
        if(script.ReviewOnly||string.IsNullOrWhiteSpace(script.TargetHost)||!script.AppliesTo(s))return null;
        if(script.RequiresElevation&&s.Elevation=="None")return null;
        return script.Body.Replace("\r\n","\n").Trim() switch
        {
            "docker --host unix:///var/run/docker.sock builder prune -f" => "autoprune",
            "df -h\ndf -i" => "disk-inodes",
            "find /var/log -xdev -type f -name '*.log*' -mtime +30 -print" => "oldlogs",
            "docker ps" => "containers",
            "tail -n 100 /var/local/jobdiva/log/candidate-module.log" => "candidate-logs",
            _=>null
        };
    }

    public static void SmokeTest()
    {
        var s=new Server{Host="example.invalid",RunbookScheduleEnabled=true,Disk=84,Status="Connected"};
        var now=DateTimeOffset.UtcNow;
        if(Eligible(s,now,85)||!Eligible(s,now,80))throw new InvalidOperationException("Configured disk threshold failed");
        s.Disk=85;if(!Eligible(s,now,85))throw new InvalidOperationException("Critical boundary failed");
        s.Env="Production";if(Eligible(s,now,85))throw new InvalidOperationException("Production exclusion failed");
        s.Env="Staging";s.LastAutoCleanupAttempt=now.AddHours(-1);if(Eligible(s,now,85))throw new InvalidOperationException("Cooldown failed");
        s.LastAutoCleanupAttempt=now.AddHours(-25);if(!Eligible(s,now,85))throw new InvalidOperationException("Cooldown expiry failed");
        var script=new CleanupScript("test","Cache","docker --host unix:///var/run/docker.sock builder prune -f"){TargetHost=s.Host};
        if(ScheduledAction(script,s)!="autoprune"||ScheduledAction(script with{TargetHost="other.invalid"},s)!=null||ScheduledAction(script with{ReviewOnly=true},s)!=null||ScheduledAction(script with{Body=". registrycleanup.sh"},s)!=null||ScheduledAction(script with{Body=script.Body+"; echo extra"},s)!=null)throw new InvalidOperationException("Schedule command isolation failed");
        s.RunbookScheduleEnabled=false;if(Eligible(s,now,85))throw new InvalidOperationException("Schedule authorization failed");
    }
}
