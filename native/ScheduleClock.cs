namespace UniversalServerManager;

// Wall-clock schedule; no wake timers, no execution-state requests, no sleep overrides.
internal sealed class ScheduleClock
{
    public static readonly TimeSpan Heartbeat=TimeSpan.FromSeconds(15);
    static readonly TimeSpan Grace=TimeSpan.FromSeconds(30);
    DateTimeOffset lastObserved;
    public DateTimeOffset NextDue { get; private set; }
    public DateTimeOffset NotBefore { get; private set; }
    public bool Suspended { get; private set; }
    public int Generation { get; private set; }

    public void Reset(DateTimeOffset now,int minutes)
    {
        lastObserved=now;
        NextDue=now.AddMinutes(Math.Clamp(minutes,1,1440));
        NotBefore=now;
        Generation++;
    }
    public void Suspend(DateTimeOffset now,bool cycleActive)
    {
        if(Suspended)return;
        Suspended=true;Generation++;lastObserved=now;
        if(cycleActive)NextDue=now;
    }
    public void Resume(DateTimeOffset now)
    {
        if(!Suspended)return;
        Suspended=false;Generation++;lastObserved=now;
        NotBefore=now+Grace;
    }
    public void Observe(DateTimeOffset now,bool cycleActive)
    {
        if(Suspended)return;
        // Fallback if Windows/Modern Standby did not deliver a resume message.
        if(lastObserved!=default&&(now-lastObserved>Heartbeat+Grace||now<lastObserved))
        {
            Generation++;NotBefore=now+Grace;
            if(cycleActive)NextDue=now;
        }
        lastObserved=now;
    }
    public bool IsDue(DateTimeOffset now)=>!Suspended&&now>=NotBefore&&now>=NextDue;
    public bool CanContinue(int generation,DateTimeOffset now)=>!Suspended&&generation==Generation&&now>=NotBefore;
    public void Complete(int generation,DateTimeOffset now,int minutes)
    {
        if(generation==Generation&&!Suspended)NextDue=now.AddMinutes(Math.Clamp(minutes,1,1440));
    }
    public static void SmokeTest()
    {
        var clock=new ScheduleClock();
        var t=new DateTimeOffset(2026,1,1,0,0,0,TimeSpan.Zero);
        clock.Reset(t,15);
        if(clock.IsDue(t)||!clock.IsDue(t.AddMinutes(15)))throw new InvalidOperationException("Schedule due calculation failed");
        int old=clock.Generation;
        clock.Suspend(t.AddMinutes(14),true);
        if(clock.IsDue(t.AddHours(2))||clock.CanContinue(old,t.AddHours(2)))throw new InvalidOperationException("Suspended cycle not invalidated");
        var wake=t.AddHours(2);clock.Resume(wake);
        if(clock.IsDue(wake.AddSeconds(29))||!clock.IsDue(wake.AddSeconds(30)))throw new InvalidOperationException("Resume delay failed");
        int current=clock.Generation;clock.Complete(current,wake.AddSeconds(31),15);
        if(clock.IsDue(wake.AddMinutes(1)))throw new InvalidOperationException("Missed cycles not coalesced");
        clock.Observe(wake.AddSeconds(31),false);
        clock.Observe(wake.AddHours(1),true);
        if(clock.CanContinue(current,wake.AddHours(1))||clock.IsDue(wake.AddHours(1)))throw new InvalidOperationException("Resume gap fallback failed");
    }
}
