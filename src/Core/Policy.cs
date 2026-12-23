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
    static bool Unavailable(int? value)=>value is -1 or 0 or >=500 and <=599;

    public static Role? ResumeCandidate(Settings cfg,Binding bound,Reading r) {
        var s=r.Data;
        if(!cfg.EnableRecovery || !cfg.AllowStalledDesktopRecovery || !cfg.AllowDedicatedDesktopRestart ||
           r.Stack!=bound || s.Probe!=Reason.None || s.Agents!=cfg.Profiles.Length ||
           s.Active!=0 || s.Online!=s.Agents)return null;
        // All three were running just before this recovery. Some restart policies
        // leave a previously signalled service stopped after the engine comes back.
        foreach(Role role in Enum.GetValues<Role>()) {
            if(s.For(role)==State.Exited)return role;
            if(s.For(role)!=State.Running)return null;
        }
        return null;
    }

    public static Reason StallCheck(Settings cfg,Binding bound,Reading reading) {
        var s=reading.Data;
        if(!cfg.EnableRecovery || !cfg.AllowDedicatedDesktopRestart || !cfg.AllowStalledDesktopRecovery ||
           cfg.Context!="desktop-linux" || !bound.Valid(cfg))return Reason.ReadOnly;
        bool timedOut=s.Probe==Reason.InspectTimeout && s.ProbeExit==124 && reading.Stack==null;
        bool waiting=s.Probe==Reason.None && s.Running==3 && s.KernelWaits>0 &&
                     reading.WaitGroup!=null && reading.Stack==bound;
        if(!timedOut && !waiting)return Reason.EvidenceChanged;
        if(reading.Scope==null)return Reason.SharedOrUnknownEngine;
        if(reading.Scope.Stack!=bound)return Reason.BindingChanged;
        if(cfg.AllowDedicatedWslReset && reading.Scope.Vm==null)return Reason.WslScopeUnknown;
        if(s.Ready!=-1 || s.Api!=-1 || s.Proxy!=-1 || s.Web!=200)return Reason.EvidenceChanged;
        if(s.Active!=0 || s.Agents!=cfg.Profiles.Length || s.Online!=s.Agents)return Reason.AgentBusy;
        // Reports cannot drain until the API is back. This path never restarts a daemon.
        return Reason.None;
    }
}

public sealed class MonitorEngine(Settings settings,Store store,ITarget target,Func<TimeSpan,Task>? wait=null) {
    readonly Func<TimeSpan,Task> delay=wait??(t=>Task.Delay(t));

    // The caller owns the instance lock throughout the read, confirm and verify stages.
    public async Task<Observation> Run(bool scheduled) {
        var first=await target.Read();
        var last=first;
        var plan=new Plan();
        int? code=null;
        var resumed=new HashSet<Role>();
        var bound=scheduled && settings.EnableRecovery?Store.Read<Binding>(store.BindingPath):null;
        var attempt=scheduled?Store.Read<Attempt>(store.AttemptPath):null;
        Observation Finish(Result status,Reason why) {
            var result=new Observation(DateTimeOffset.UtcNow,status,why,first.Data,last.Data,plan,code,resumed.Count);
            if(scheduled)store.Record(result);
            return result;
        }
        bool stalled=scheduled && settings.EnableRecovery && settings.AllowStalledDesktopRecovery &&
                     (first.Data.Probe==Reason.InspectTimeout || first.Data.KernelWaits>0);
        var now=DateTimeOffset.UtcNow;
        bool priorBackend=bound!=null && attempt is {FailedRestart:Role.Backend} &&
            attempt.RestartTarget==bound && attempt.At<=now && now-attempt.At<TimeSpan.FromHours(24);
        // Only a completed timeout handler for this exact direct backend CLI qualifies.
        // Interrupted runs, legacy latches and unknown client exits remain manual.
        if(attempt?.Uncertain==true && !(stalled && priorBackend))
            return Finish(Result.Blocked,Reason.UnconfirmedCommand);
        if(scheduled && settings.EnableRecovery) {
            if(bound==null)return Finish(Result.Blocked,Reason.Unbound);
            if(!bound.Valid(settings) || (first.Stack!=null && bound!=first.Stack))return Finish(Result.Blocked,Reason.BindingChanged);
        }
        if(first.Data.Problem==Reason.None) {
            if(scheduled && attempt?.FailedRestart!=null)
                Store.Write(store.AttemptPath,attempt with{FailedRestart=null,RestartTarget=null});
            if(scheduled && settings.EnableRecovery)Remember(first,bound!);
            return Finish(Result.Healthy,Reason.None);
        }
        if(!scheduled || !settings.EnableRecovery)return Finish(Result.Alert,first.Data.Problem);

        Witness? witness=null;
        var initial=Policy.Decide(settings,bound,first);
        if(stalled) {
            var why=Policy.StallCheck(settings,bound!,first);
            if(why!=Reason.None)return Finish(Result.Blocked,why);
            witness=Store.Read<Witness>(store.ScopePath);
            if(witness==null || witness.At>now || now-witness.At>=TimeSpan.FromHours(24))
                return Finish(Result.Blocked,Reason.NoRecentScope);
            if(witness.Scope!=first.Scope)return Finish(Result.Blocked,Reason.ScopeChanged);
        } else if(initial.Plan.Action==ActionKind.None)return Finish(Result.Alert,initial.Why);
        if(attempt!=null && DateTimeOffset.UtcNow-attempt.At<TimeSpan.FromMinutes(settings.CooldownMinutes))
            return Finish(Result.Blocked,Reason.Cooldown);

        await delay(TimeSpan.FromSeconds(settings.ConfirmSeconds));
        last=await target.Read();
        if(last.Stack!=null && last.Stack!=bound)return Finish(Result.Blocked,Reason.BindingChanged);
        if(last.Data.Problem==Reason.None) {
            if(attempt?.Uncertain==true)return Finish(Result.Blocked,Reason.UnconfirmedCommand);
            Remember(last,bound!);
            return Finish(Result.Healthy,Reason.None);
        }
        if(stalled) {
            var why=Policy.StallCheck(settings,bound!,last);
            if(why!=Reason.None)return Finish(Result.Blocked,why);
            if(last.Scope!=witness!.Scope)return Finish(Result.Blocked,Reason.ScopeChanged);
            if(last.WaitGroup!=first.WaitGroup || first.Data.Probe!=last.Data.Probe)
                return Finish(Result.Blocked,Reason.EvidenceChanged);
            if(!priorBackend || attempt!.At<witness.At) {
                // An inspect hang may prevent even the first targeted restart.
                // Require another confirmed run after cooldown in that case.
                if(witness.FirstStall is not DateTimeOffset since || since<witness.At || since>now || witness.WaitGroup!=last.WaitGroup) {
                    Store.Write(store.ScopePath,witness with{FirstStall=DateTimeOffset.UtcNow,WaitGroup=last.WaitGroup});
                    return Finish(Result.Alert,Reason.WaitingForRepeat);
                }
                if(now-since<TimeSpan.FromMinutes(settings.CooldownMinutes))return Finish(Result.Blocked,Reason.Cooldown);
            }
            if(DateTimeOffset.UtcNow-witness.At>=TimeSpan.FromHours(24))return Finish(Result.Blocked,Reason.NoRecentScope);
            plan=new(ActionKind.RecoverStalledDesktop,Role.Backend);
        } else {
            var confirm=Policy.Decide(settings,bound,last);
            if(initial.Plan!=confirm.Plan)return Finish(Result.Blocked,Reason.EvidenceChanged);
            plan=confirm.Plan;
            if(Policy.Escalate(settings,plan,attempt))plan=new(ActionKind.RestartDesktop,plan.Service);
        }
        var issued=new Attempt(DateTimeOffset.UtcNow,true);
        Store.Write(store.AttemptPath,issued);
        Finish(Result.InProgress,last.Data.Problem);
        code=await target.Execute(plan,bound!,stalled?last:null);
        if(stalled && code is 125 or 128 or 130 or 131) {
            // A final precondition declined the action. Retain the original timeout latch.
            if(attempt==null)File.Delete(store.AttemptPath);
            else Store.Write(store.AttemptPath,attempt);
        } else if(!stalled && code!=129) {
            bool restartFailure=plan.Action==ActionKind.Restart && code is 1 or 124;
            Store.Write(store.AttemptPath,issued with {Uncertain=code==124,
                FailedRestart=restartFailure?plan.Service:null,RestartTarget=restartFailure?bound:null});
        }
        if(code!=0)return Finish(Result.Blocked,code switch {124 or 129=>Reason.TimedOut,125=>Reason.EvidenceChanged,
            127=>Reason.DesktopStillRunning,128=>Reason.SharedOrUnknownEngine,130=>Reason.HostBusy,
            131=>Reason.WslScopeUnknown,132=>Reason.WslResetFailed,133=>Reason.DesktopStartFailed,
            134=>Reason.RestartNotVerified,_=>Reason.CommandFailed});

        int consecutive=0;
        for(int seconds=0;seconds<settings.VerifySeconds;seconds+=5) {
            await delay(TimeSpan.FromSeconds(5));
            last=await target.Read();
            if(last.Stack==null){consecutive=0;continue;}
            if(last.Stack!=bound)return Finish(Result.Blocked,Reason.BindingChanged);
            if(stalled && Policy.ResumeCandidate(settings,bound!,last) is Role start && !resumed.Contains(start)) {
                consecutive=0;
                code=await target.Execute(new(ActionKind.Start,start),bound!,last);
                if(code!=0)return Finish(Result.Blocked,code is 124 or 129?Reason.TimedOut:
                    code==125?Reason.EvidenceChanged:code==128?Reason.SharedOrUnknownEngine:
                    code==130?Reason.HostBusy:Reason.CommandFailed);
                resumed.Add(start);
                continue;
            }
            if(last.Data.Problem==Reason.None) {
                if(stalled) {
                    if(last.Scope==null || last.Scope.Layout!=witness!.Scope.Layout || last.Scope.Stack!=bound)
                        return Finish(Result.Blocked,Reason.ScopeChanged);
                    if(last.OldestStart==null || last.OldestStart<issued.At.AddSeconds(-5) ||
                       last.OldestStart>DateTimeOffset.UtcNow.AddSeconds(5))
                        return Finish(Result.Blocked,Reason.RestartNotVerified);
                    if(settings.AllowDedicatedWslReset && (last.Scope.Vm==null || last.Scope.Vm==witness.Scope.Vm))
                        return Finish(Result.Blocked,Reason.RestartNotVerified);
                    if(++consecutive<3)continue;
                    Store.Write(store.AttemptPath,issued with{Uncertain=false});
                }
                Remember(last,bound!);
                return Finish(Result.Recovered,Reason.None);
            }
            consecutive=0;
            if(plan.Action==ActionKind.Start && plan.Service is Role role && last.Data.For(role)==State.Running &&
                Enum.GetValues<Role>().Any(r=>last.Data.For(r)==State.Exited))break;
        }
        return Finish(Result.Alert,Reason.VerificationFailed);
    }

    void Remember(Reading reading,Binding bound) {
        if(settings.AllowStalledDesktopRecovery && reading.Scope?.Stack==bound && reading.Stack==bound &&
           (!settings.AllowDedicatedWslReset || reading.Scope.Vm!=null))
            Store.Write(store.ScopePath,new Witness(DateTimeOffset.UtcNow,reading.Scope));
        else File.Delete(store.ScopePath);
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
