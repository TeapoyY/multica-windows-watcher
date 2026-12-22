namespace Watcher;

public static class Policy {
    public static bool Escalate(Settings s,Plan next,Attempt? attempt) =>
        s.EnableRecovery && s.AllowDedicatedDesktopRestart && s.Context=="desktop-linux" &&
        next.Action==ActionKind.Restart && next.Service is Role.Backend or Role.Frontend &&
        attempt is { Uncertain:false } && attempt.FailedRestart==next.Service &&
        DateTimeOffset.UtcNow-attempt.At < TimeSpan.FromHours(6);

    public static (Plan Plan,Reason Why) Decide(Settings cfg,Binding? bound,Reading input) {
        var s=input.Data;
        var none=new Plan();
        if(!cfg.EnableRecovery)return (none,Reason.ReadOnly);
        if(bound==null)return (none,Reason.Unbound);
        if(!bound.Valid(cfg))return (none,Reason.BindingChanged);
        if(s.Probe==Reason.EngineOffline && cfg.AllowDesktopStart && cfg.Context=="desktop-linux")
            return (new(ActionKind.StartDesktop),Reason.None);
        if(s.Probe!=Reason.None)return (none,s.Probe);
        if(input.Stack!=bound)return (none,Reason.BindingChanged);
        if(s.Active>0 || s.Pending>0 || s.Online!=s.Agents)return (none,Reason.AgentBusy);
        if(s.Locks>0 || s.Wal>0 || s.LongQueries>0)return (none,Reason.DatabaseBusy);
        foreach(Role role in Enum.GetValues<Role>()) {
            var state=s.For(role);
            if(state==State.Exited)return (new(ActionKind.Start,role),Reason.None);
            if(state is not (State.Running or State.Unhealthy))return (none,s.Problem);
            if(role==Role.Database && state==State.Unhealthy) {
                return cfg.AllowDatabaseRestart && Unavailable(s.Ready) ?
                    (new(ActionKind.Restart,role),Reason.None):(none,Reason.DatabaseUnhealthy);
            }
        }
        // Do not restart on a single failed route, a wrong URL, or an auth error.
        if(Unavailable(s.Ready) && Unavailable(s.Api))return (new(ActionKind.Restart,Role.Backend),Reason.None);
        if(s.Ready==200 && s.Api==200 && Unavailable(s.Web) && Unavailable(s.Proxy))
            return (new(ActionKind.Restart,Role.Frontend),Reason.None);
        return (none,s.Problem);
    }
    static bool Unavailable(int? value)=>value is 0 or >=500 and <=599;
}

public sealed class MonitorEngine(Settings settings,Store store,ITarget target,Func<TimeSpan,Task>? wait=null) {
    readonly Func<TimeSpan,Task> delay=wait??(t=>Task.Delay(t));

    // The caller owns the instance lock throughout the read, confirm and verify stages.
    public async Task<Observation> Run(bool scheduled) {
        var first=await target.Read();
        var last=first;
        var plan=new Plan();
        int? code=null;
        var bound=scheduled && settings.EnableRecovery?Store.Read<Binding>(store.BindingPath):null;
        var attempt=scheduled?Store.Read<Attempt>(store.AttemptPath):null;
        Observation Finish(Result status,Reason why) {
            var result=new Observation(DateTimeOffset.UtcNow,status,why,first.Data,last.Data,plan,code);
            if(scheduled)store.Record(result);
            return result;
        }
        if(attempt?.Uncertain==true)return Finish(Result.Blocked,Reason.UnconfirmedCommand);
        if(scheduled && settings.EnableRecovery) {
            if(bound==null)return Finish(Result.Blocked,Reason.Unbound);
            if(!bound.Valid(settings) || (first.Stack!=null && bound!=first.Stack))return Finish(Result.Blocked,Reason.BindingChanged);
        }
        if(first.Data.Problem==Reason.None) {
            if(scheduled && attempt?.FailedRestart!=null)
                Store.Write(store.AttemptPath,attempt with{FailedRestart=null});
            return Finish(Result.Healthy,Reason.None);
        }
        if(!scheduled || !settings.EnableRecovery)return Finish(Result.Alert,first.Data.Problem);

        var initial=Policy.Decide(settings,bound,first);
        if(initial.Plan.Action==ActionKind.None)return Finish(Result.Alert,initial.Why);
        if(attempt!=null && DateTimeOffset.UtcNow-attempt.At<TimeSpan.FromMinutes(settings.CooldownMinutes))
            return Finish(Result.Blocked,Reason.Cooldown);

        await delay(TimeSpan.FromSeconds(settings.ConfirmSeconds));
        last=await target.Read();
        if(last.Stack!=null && last.Stack!=bound)return Finish(Result.Blocked,Reason.BindingChanged);
        if(last.Data.Problem==Reason.None)return Finish(Result.Healthy,Reason.None);
        var confirm=Policy.Decide(settings,bound,last);
        if(initial.Plan!=confirm.Plan)return Finish(Result.Blocked,Reason.EvidenceChanged);

        plan=confirm.Plan;
        if(Policy.Escalate(settings,plan,attempt))plan=new(ActionKind.RestartDesktop,plan.Service);
        var issued=new Attempt(DateTimeOffset.UtcNow,true);
        Store.Write(store.AttemptPath,issued);
        Finish(Result.InProgress,last.Data.Problem);
        code=await target.Execute(plan,bound!);
        if(code==124)return Finish(Result.Blocked,Reason.TimedOut);
        Store.Write(store.AttemptPath,issued with {Uncertain=false,
            FailedRestart=code==1 && plan.Action==ActionKind.Restart?plan.Service:null});
        if(code!=0)return Finish(Result.Blocked,code switch {125=>Reason.EvidenceChanged,127=>Reason.DesktopStillRunning,
            128=>Reason.SharedOrUnknownEngine,_=>Reason.CommandFailed});

        for(int seconds=0;seconds<settings.VerifySeconds;seconds+=5) {
            await delay(TimeSpan.FromSeconds(5));
            last=await target.Read();
            if(last.Stack==null)continue;
            if(last.Stack!=bound)return Finish(Result.Blocked,Reason.BindingChanged);
            if(last.Data.Problem==Reason.None)return Finish(Result.Recovered,Reason.None);
            if(plan.Action==ActionKind.Start && plan.Service is Role role && last.Data.For(role)==State.Running &&
                Enum.GetValues<Role>().Any(r=>last.Data.For(r)==State.Exited))break;
        }
        return Finish(Result.Alert,Reason.VerificationFailed);
    }
}

public static class Runner {
    public static async Task<Observation> Start(Store store,bool scheduled) {
        FileStream? handle=null;
        try {
            if(scheduled) {
                try {handle=store.Lock();}catch(IOException){return Observation.Failure(Reason.Locked);}
            }
            var cfg=store.Load();
            return await new MonitorEngine(cfg,store,new LocalDocker(cfg)).Run(scheduled);
        } catch(Exception error) {
            var failure=Observation.Failure(error switch {
                FileNotFoundException=>Reason.MissingSettings,
                System.Text.Json.JsonException=>Reason.InvalidSettings,
                UnauthorizedAccessException or IOException=>Reason.StorageError,_=>Reason.UnexpectedError
            });
            if(handle!=null)try{store.Record(failure);}catch{ }
            return failure;
        } finally {handle?.Dispose();}
    }
}
