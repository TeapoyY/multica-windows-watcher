using Watcher;

var cfg=new Settings{EnableRecovery=true,ConfirmSeconds=5,VerifySeconds=15};
if(args is ["--live-read"]) {
    var result=await new LocalDocker(cfg with {EnableRecovery=false,DatabaseProbe=true}).Read();
    Console.WriteLine(Codec.Print(result.Data));
    return result.Data.Problem==Reason.None?0:1;
}
if(args is ["--live-dedicated-read"]) {
    var options=cfg with {EnableRecovery=false,DatabaseProbe=true,AllowDedicatedDesktopRestart=true,
                           AllowStalledDesktopRecovery=true,AllowDedicatedWslReset=true};
    var reading=await new LocalDocker(options).Read();
    Console.WriteLine(Codec.Print(reading.Data));
    return reading.Data.Problem==Reason.None && reading.Scope?.Vm!=null && reading.Scope.Stack==reading.Stack?0:1;
}
int checks=0;
void Check(bool ok,string test){
    if(!ok)throw new Exception("FAILED: "+test);
    Console.WriteLine("PASS "+test);
    checks++;
}
string Id(char value)=>new(value,64);
var bound=new Binding(cfg.Context,"engine",cfg.Project,Id('a'),Id('b'),Id('c'));
var healthy=new Sample{Backend=State.Running,Database=State.Running,Frontend=State.Running,Api=200,Ready=200,Web=200,Proxy=200};
var broken=healthy with {Ready=0,Api=0,Proxy=0};
var expired=healthy with {Backend=State.Exited,Ready=null,Api=null};
var offline=new Sample{Probe=Reason.EngineOffline};
Plan Pick(Sample s)=>Policy.Decide(cfg,bound,new(s,bound)).Plan;
Check(new Settings().Valid()&&!new Settings().EnableRecovery,"safe defaults");
Check(!Settings.Name("../host")&&!Settings.Name("aux")&&!Settings.Name("--flag"),"name restrictions");
Check(!(cfg with {WebPath="//example.org"}).Valid(),"no URL redirect targets");
Check(Pick(healthy).Action==ActionKind.None,"healthy read only");
Check(Pick(broken)==new Plan(ActionKind.Restart,Role.Backend),"backend failure");
Check(Pick(expired)==new Plan(ActionKind.Start,Role.Backend),"start existing ID");
Check(Pick(broken with {Active=1}).Action==ActionKind.None,"active agent");
Check(Pick(broken with {Pending=1}).Action==ActionKind.None,"pending results");
Check(Pick(broken with {Wal=1}).Action==ActionKind.None,"database waits");
Check(Pick(broken with {Api=200}).Action==ActionKind.None,"readiness alone");
Check(Pick(broken with {Api=404}).Action==ActionKind.None,"wrong path");
Check(Pick(broken with {Database=State.Unhealthy}).Action==ActionKind.None,"no database restart by default");
Check(Pick(healthy with {Web=500,Proxy=0})==new Plan(ActionKind.Restart,Role.Frontend),"frontend failure");
Check(Policy.Decide(cfg,null,new(broken,bound)).Why==Reason.Unbound,"binding required");
Check(Policy.Decide(cfg,bound,new(broken,bound with {Engine="changed"})).Why==Reason.BindingChanged,"engine changed");
Check(Pick(offline).Action==ActionKind.None,"no desktop startup by default");
Check(Policy.Decide(cfg with{AllowDesktopStart=true},bound,new(offline)).Plan.Action==ActionKind.StartDesktop,"opt-in cold start");
string ids=string.Join("\n",new[]{bound.Database,bound.Backend,bound.Frontend});
string row(string id,string service,string ports)=>$"{id}|multica|{service}|False|running||{ports}|{DateTimeOffset.UtcNow:O}";
string rows=string.Join("\n",row(bound.Database,"postgres","{}"),
    row(bound.Backend,"backend","""{"8080/tcp":[{"HostIp":"127.0.0.1","HostPort":"9011"}]}"""),
    row(bound.Frontend,"frontend","""{"3000/tcp":[{"HostIp":"0.0.0.0","HostPort":"9077"}]}"""));
var parsed=LocalDocker.Parse(cfg,ids,rows);
Check(parsed.Item1==Reason.None&&parsed.Item2[Role.Backend].Port==9011&&parsed.Item2[Role.Frontend].Port==9077,"published ports");
var lastFailure=new Attempt(DateTimeOffset.UtcNow.AddMinutes(-80),false,Role.Backend);
var dedicated=cfg with{AllowDedicatedDesktopRestart=true};
Check(!Policy.Escalate(cfg,Pick(broken),lastFailure),"global restart is opt-in");
Check(Policy.Escalate(dedicated,Pick(broken),lastFailure),"same failed restart target");
Check(!Policy.Escalate(dedicated,Pick(broken),lastFailure with{FailedRestart=Role.Frontend}),"unrelated prior failure");
Check(!Policy.Escalate(dedicated,Pick(broken),lastFailure with{At=DateTimeOffset.UtcNow.AddDays(-2)}),"expired prior failure");
Check(LocalDocker.Dedicated(ids,bound),"exclusive inventory");
Check(!LocalDocker.Dedicated(ids+"\n"+Id('e'),bound),"fourth container blocks desktop restart");
Check(!LocalDocker.Dedicated("",bound),"unknown inventory blocks desktop restart");
Check(LocalDocker.Parse(cfg,ids,rows.Replace("multica","unknown")).Item1==Reason.WrongProject,"foreign project");
Check(LocalDocker.Parse(cfg,ids,rows.Replace("frontend","backend")).Item1==Reason.DuplicateService,"duplicate roles");
Check(LocalDocker.Parse(cfg,ids,rows.Replace("frontend","worker")).Item1==Reason.MissingService,"missing target");
Check(LocalDocker.Parse(cfg,ids,"").Item1==Reason.InventoryUnavailable,"empty inventory");
int runs=0;
var remote=new LocalDocker(cfg,(cmd,_)=>{runs++;return Task.FromResult(new Response(0,"tcp://example.org"));});
Check((await remote.Read()).Data.Probe==Reason.InvalidContext&&runs==1,"reject remote engine");
var silent=new LocalDocker(cfg,(cmd,_)=>Task.FromResult(new Response(0,cmd.Contains("context")?"npipe:////./pipe/docker_engine":"")));
Check((await silent.Read()).Data.Probe==Reason.EngineOffline,"empty version");
var advanced=dedicated with{AllowStalledDesktopRecovery=true};
Check(!cfg.AllowStalledDesktopRecovery && !cfg.AllowDedicatedWslReset,"stall recovery disabled by default");
Check(!(cfg with{AllowStalledDesktopRecovery=true}).Valid() &&
      !(dedicated with{AllowDedicatedWslReset=true}).Valid(),"independent opt-ins are required");
string ListRow(string id,string service,string mounts,string ports)=>
    $"{id}|multica|{service}|False|running|private-manifest|{mounts}|{ports}";
string listing=string.Join("\n",ListRow(bound.Database,"postgres","private-data","5432/tcp"),
    ListRow(bound.Backend,"backend","private-files","127.0.0.1:9011->8080/tcp"),
    ListRow(bound.Frontend,"frontend","","0.0.0.0:9077->3000/tcp, [::]:9077->3000/tcp"));
DedicatedInventory? Inventory(string raw)=>DedicatedInventory.Parse(advanced,bound.Engine,ids,raw);
var layout=Inventory(listing)!;
var scope=layout.Scope;
Check(layout.ApiPort==9011 && layout.WebPort==9077 && scope.Stack==bound,"independent published ports");
Check(Inventory(string.Join('\n',listing.Split('\n').Reverse()))==layout,"listing order independent");
Check(Inventory(listing.Replace("private-files","different"))?.Scope!=scope,"changed mount");
Check(Inventory(listing.Replace("private-manifest","different"))?.Scope!=scope,"changed manifest");
Check(Inventory(listing.Replace("9011","9022"))?.Scope!=scope,"changed port");
Check(Inventory(listing.Replace("9011->8080/tcp","9011->8080/tcp, 127.0.0.1:9022->8080/tcp"))==null,"ambiguous port");
Check(Inventory(listing.Replace("127.0.0.1","example.org"))==null,"no remote HTTP target");
Check(Inventory(listing.Replace("False","True"))==null && Inventory(listing.Replace("running","exited"))==null,"no one-off or exited fallback");
Check(Inventory(listing.Replace("multica","other"))==null && Inventory(listing.Replace("backend","postgres"))==null,"reject foreign or duplicate role");
Check(Inventory(listing+"\nextra")==null && Inventory(listing.Replace(bound.Backend,Id('e')))==null,"complete matching IDs");
Check(!Codec.Print(scope).Contains("private-"),"local scope excludes raw labels and mounts");
var custom=advanced with{Project="custom",DatabaseService="db",BackendService="app",FrontendService="web",
                         BackendContainerPort=8123,FrontendContainerPort=3456};
Check(DedicatedInventory.Parse(custom,bound.Engine,ids,listing.Replace("multica","custom").Replace("postgres","db")
      .Replace("backend","app").Replace("frontend","web").Replace("8080","8123").Replace("3000","3456"))
      is {ApiPort:9011,WebPort:9077},"custom project, roles and ports");
var vm=Guid.NewGuid();
int mutations=0,hostChanges=0;
string allContainers=listing,engine="engine";
bool hostBusy=false;
int inspectCode=124;
Task<Response> Command(string[] cmd,int seconds) {
    Response result=cmd[2] switch {
        "context"=>new(0,"npipe:////./pipe/dockerDesktopLinuxEngine"),
        "info"=>new(0,cmd[^1].Contains("ServerVersion")?$"28.0.0|linux|{engine}":$"Docker Desktop|inactive|{engine}"),
        "ps"=>new(0,cmd.Contains("--filter")?ids:allContainers),
        "inspect"=>new(inspectCode,inspectCode==0?rows:"private-error"),
        "desktop"=>new(0,""),
        _=>throw new Exception("unexpected command")
    };
    if(cmd[2]=="desktop")mutations++;
    return Task.FromResult(result);
}
Task<Response> Host(string step,Guid? expected) {
    if(step=="Retire"){Check(expected==vm,"reset bound to approved VM");hostChanges++;}
    return Task.FromResult(new Response(hostBusy?1:0,step=="Check"?vm.ToString():""));
}
Task<int?> Http(int? port,string path)=>Task.FromResult<int?>(port==9077 && path==cfg.WebPath?200:-1);
var docker=new LocalDocker(advanced,Command,Http,Host);
var partial=await docker.Read();
Check(partial.Stack==null && partial.Scope==scope && partial.Data is
    {Probe:Reason.InspectTimeout,ProbeExit:124,Ready:-1,Api:-1,Web:200,Proxy:-1,Backend:State.Unknown},
    "inspect timeout retains probes without a bindable stack");
Check(Policy.Decide(advanced,bound,partial).Plan.Action==ActionKind.None,"partial inventory cannot restart containers");
var recover=new Plan(ActionKind.RecoverStalledDesktop,Role.Backend);
hostBusy=true;
Check(await docker.Execute(recover,bound,partial)==130 && mutations==0,"concurrent client blocks before command");
hostBusy=false;
allContainers=listing.Replace("private-data","new-volume");
Check(await docker.Execute(recover,bound,partial)==125 && mutations==0,"fresh layout checked before mutation");
allContainers=listing;
Check(await docker.Execute(recover,bound,partial)==0 && mutations==1 && hostChanges==0,"normal Desktop restart without WSL permission");
inspectCode=1;
Check((await docker.Read()).Data is {Probe:Reason.InspectFailed,ProbeExit:1,Api:null},"non-timeout inspect failure stays unknown");
inspectCode=0;
var full=await new LocalDocker(advanced,Command,(_,_)=>Task.FromResult<int?>(200),Host).Read();
Check(full.Scope==scope && full.Stack==bound && full.Data.Problem==Reason.None,"full healthy inventory corroborates layout");
inspectCode=124;
var withVm=advanced with{AllowDedicatedWslReset=true};
var isolated=new LocalDocker(withVm,Command,Http,Host);
var pinned=await isolated.Read();
Check(await isolated.Execute(recover,bound,pinned)==0 && mutations==3 && hostChanges==1,"simulated stop, retirement and start");
vm=Guid.NewGuid();
Check(await isolated.Execute(recover,bound,pinned)==125 && mutations==3 && hostChanges==1,"VM change cancels reset");
Check(Reports.Http(-1)=="timeout" && Reports.Http(0)=="unreachable" && Reports.Http(null)=="unknown","HTTP diagnostics");
var temp=Directory.CreateTempSubdirectory("watcher-tests-");
try {
    async Task<Observation> Scenario(Fake target,Settings? config=null,Attempt? attempt=null,bool bind=true,Witness? witness=null) {
        var store=new Store(Guid.NewGuid().ToString("N"),temp.FullName);
        using var lease=store.Lock();
        if(bind)Store.Write(store.BindingPath,bound);
        if(attempt!=null)Store.Write(store.AttemptPath,attempt);
        if(witness!=null)Store.Write(store.ScopePath,witness);
        var result=await new MonitorEngine(config??cfg,store,target,_=>Task.CompletedTask).Run(true);
        if(store.History().Single()!=result)throw new Exception("History mismatch");
        return result;
    }
    Reading H(Sample s)=>new(s,bound);
    var ok=new Fake(0,H(broken),H(broken),H(healthy));
    var record=await Scenario(ok);
    Check(record.Status==Result.Recovered && ok.Actions==1,"two samples and postcheck");
    var artifact=Reports.Draft(record)+Codec.Print(record);
    Check(!artifact.Contains(bound.Backend)&&!artifact.Contains(bound.Context)&&!artifact.Contains(temp.FullName),"report excludes identifiers");
    var monitor=new Fake(0,H(broken));
    Check((await Scenario(monitor,cfg with{EnableRecovery=false})).Status==Result.Alert&&monitor.Actions==0,"monitor mode");
    var changed=new Fake(0,H(broken),new(broken,bound with{Backend=Id('d')}));
    Check((await Scenario(changed)).Reason==Reason.BindingChanged&&changed.Actions==0,"binding changed mid-run");
    var transient=new Fake(0,H(broken),H(healthy));
    Check((await Scenario(transient)).Status==Result.Healthy&&transient.Actions==0,"spontaneous recovery");
    var diff=new Fake(0,H(broken),H(expired));
    Check((await Scenario(diff)).Reason==Reason.EvidenceChanged&&diff.Actions==0,"changed symptom");
    var timeout=new Fake(124,H(broken),H(broken));
    Check((await Scenario(timeout)).Reason==Reason.TimedOut&&timeout.Actions==1,"timeout");
    var uncertain=new Fake(0,H(healthy));
    Check((await Scenario(uncertain,attempt:new(DateTimeOffset.UtcNow.AddDays(-1),true))).Reason==Reason.UnconfirmedCommand&&uncertain.Actions==0,"persistent timeout latch");
    var recent=new Fake(0,H(broken));
    Check((await Scenario(recent,attempt:new(DateTimeOffset.UtcNow,false))).Reason==Reason.Cooldown&&recent.Actions==0,"cooldown");
    var failure=new Fake(1,H(broken),H(broken));
    Check((await Scenario(failure)).Reason==Reason.CommandFailed&&failure.Actions==1,"no repeated restart");
    var stillBad=new Fake(0,H(broken),H(broken),H(broken),H(broken),H(broken));
    Check((await Scenario(stillBad)).Reason==Reason.VerificationFailed&&stillBad.Actions==1,"postcheck required");
    var baseline=new Witness(DateTimeOffset.UtcNow.AddHours(-3),scope);
    var timedOut=new Attempt(DateTimeOffset.UtcNow.AddHours(-1),true,Role.Backend,bound);
    Reading Change(Sample data)=>partial with{Data=data};
    var waitingForApi=Change(partial.Data with{Pending=1});
    var bad=partial.Data;
    var good=full with{OldestStart=DateTimeOffset.UtcNow};
    Check((await Scenario(new Fake(0,partial),dedicated,timedOut,witness:baseline)).Reason==Reason.UnconfirmedCommand,
        "existing dedicated mode keeps timeout latch");
    Check((await Scenario(new Fake(0,partial),advanced,timedOut with{RestartTarget=null},witness:baseline)).Reason==Reason.UnconfirmedCommand,
        "no upgrade for legacy latches");
    Check((await Scenario(new Fake(0,partial),advanced,timedOut with{FailedRestart=Role.Frontend},witness:baseline)).Reason==Reason.UnconfirmedCommand,
        "other command timeout stays latched");
    Check((await Scenario(new Fake(0,partial),advanced,timedOut)).Reason==Reason.NoRecentScope,"missing witness");
    Check((await Scenario(new Fake(0,partial),advanced,timedOut,witness:baseline with{At=DateTimeOffset.UtcNow.AddDays(-2)}))
        .Reason==Reason.NoRecentScope,"expired witness");
    Check((await Scenario(new Fake(0,partial),advanced,timedOut,witness:baseline with{Scope=scope with{Layout="changed"}}))
        .Reason==Reason.ScopeChanged,"previous stock differs");
    Check((await Scenario(new Fake(0,partial),advanced,timedOut with{At=DateTimeOffset.UtcNow},witness:baseline))
        .Reason==Reason.Cooldown,"timeout escalation honors cooldown");
    Check((await Scenario(new Fake(0,partial,partial),advanced,witness:baseline)).Reason==Reason.WaitingForRepeat,
        "no previous attempt needs a second run");
    foreach(var weak in new[]{bad with{Api=403},bad with{Ready=0},bad with{Proxy=502},bad with{Web=null}}) {
        Check((await Scenario(new Fake(0,Change(weak)),advanced,timedOut,witness:baseline))
            .Reason==Reason.EvidenceChanged,"no stall escalation on ambiguous HTTP evidence");
    }
    Check((await Scenario(new Fake(0,Change(bad with{Active=1})),advanced,timedOut,witness:baseline))
        .Reason==Reason.AgentBusy,"active tasks block stall recovery");
    Check((await Scenario(new Fake(0,partial),advanced with{Profiles=["test"]},timedOut,witness:baseline))
        .Reason==Reason.AgentBusy,"incomplete profile check blocks stall recovery");
    Check((await Scenario(new Fake(0,partial,good),advanced,timedOut,witness:baseline))
        .Reason==Reason.UnconfirmedCommand,"late HTTP success cannot clear timeout latch");
    var replay=new Fake(0,waitingForApi,waitingForApi,good,good,good);
    var repaired=await Scenario(replay,advanced,timedOut,witness:baseline);
    Check(repaired.Status==Result.Recovered && repaired.Plan==recover && replay.Actions==1,
        "persistent timeout with pending delivery restores API and verifies three samples");
    var exported=Reports.Draft(repaired)+Codec.Print(repaired);
    Check(!new[]{bound.Engine,bound.Database,scope.Layout,"private-",temp.FullName,":9011"}.Any(exported.Contains)
          && exported.Contains("InspectTimeout") && exported.Contains("exit 124"),"diagnostics omit local inventory and command payloads");
    Check((await Scenario(new Fake(0,partial,partial,good,partial,good),advanced,timedOut,witness:baseline))
        .Reason==Reason.VerificationFailed,"unstable verification fails");
    var exited=H(expired with{Pending=1});
    var restore=new Fake(0,partial,partial,exited,exited,good,good,good);
    var resumed=await Scenario(restore,advanced with{VerifySeconds=25},timedOut,witness:baseline);
    Check(resumed.Status==Result.Recovered && resumed.StartedOriginals==1 && restore.Actions==2,
        "start a stopped original at most once, then verify");
    Check(Policy.ResumeCandidate(advanced,bound,exited with{Data=expired with{Database=State.Starting}})==null &&
          Policy.ResumeCandidate(advanced,bound,exited with{Data=expired with{Active=1}})==null,
        "wait for database and protect active tasks");
    Check((await Scenario(new Fake(0,partial,partial,good with{OldestStart=DateTimeOffset.UtcNow.AddDays(-1)}),
        advanced,timedOut,witness:baseline)).Reason==Reason.RestartNotVerified,"stale container generation");
    var dstate=new Reading(healthy with{Ready=-1,Api=-1,Proxy=-1,LongQueries=1,KernelWaits=2},bound,scope,"group");
    Check((await Scenario(new Fake(0,dstate,dstate with{WaitGroup="other"}),advanced,timedOut,witness:baseline))
        .Reason==Reason.EvidenceChanged,"different sleeping threads cancel escalation");
    Check((await Scenario(new Fake(0,dstate,dstate,good,good,good),advanced,timedOut,witness:baseline))
        .Status==Result.Recovered,"same server threads remain blocked");
    var oldVm=new Witness(baseline.At,pinned.Scope!);
    var sameVm=good with{Scope=pinned.Scope};
    var newVm=good with{Scope=scope with{Vm=Guid.NewGuid()}};
    Check((await Scenario(new Fake(0,pinned,pinned,sameVm),withVm,timedOut,witness:oldVm))
        .Reason==Reason.RestartNotVerified,"old VM cannot clear a timeout");
    Check((await Scenario(new Fake(0,pinned,pinned,newVm,newVm,newVm),withVm,timedOut,witness:oldVm))
        .Status==Result.Recovered,"same binding and new VM");
    var across=new Store("multi",temp.FullName);
    using var serial=across.Lock();
    Store.Write(across.BindingPath,bound);
    Task<Observation> Run(Fake driver)=>new MonitorEngine(advanced,across,driver,_=>Task.CompletedTask).Run(true);
    await Run(new Fake(0,good));
    Check(Store.Read<Witness>(across.ScopePath)?.Scope==scope,"healthy bound sample saved");
    await Run(new Fake(0,partial,partial));
    var firstStall=Store.Read<Witness>(across.ScopePath)!;
    Check(firstStall.FirstStall!=null,"first confirmed outage remembered");
    Check((await Run(new Fake(0,partial,partial))).Reason==Reason.Cooldown,"repeat must outlast cooldown");
    Store.Write(across.ScopePath,baseline with{FirstStall=DateTimeOffset.UtcNow.AddHours(-1)});
    Check((await Run(new Fake(0,partial,partial,good,good,good))).Status==Result.Recovered,
        "repeated scheduled outage can recover without a previous command");
    Check(Store.Read<Witness>(across.ScopePath)?.FirstStall==null && !Store.Read<Attempt>(across.AttemptPath)!.Uncertain,
        "verified recovery resets repeated fault");
    Store.Write(across.AttemptPath,timedOut);
    Store.Write(across.ScopePath,baseline);
    await Run(new Fake(130,partial,partial));
    Check(Store.Read<Attempt>(across.AttemptPath)==timedOut,"busy preflight preserves previous latch");
    await Run(new Fake(132,partial,partial));
    Check((await Run(new Fake(0,partial))).Reason==Reason.UnconfirmedCommand,"no repeated reset after unresolved host recovery");
    var instance=new Store("strict",temp.FullName);
    using var held=instance.Lock();
    Check((await Runner.Start(instance,true)).Reason==Reason.Locked,"instance exclusion");
    File.WriteAllText(instance.SettingsPath,"""{"enableRecovery":false,"typo":1}""");
    Check((await Runner.Start(instance,false)).Reason==Reason.InvalidSettings,"unknown config key");
} finally {
    // Only the unique directory just allocated by this test.
    foreach(var sub in temp.GetDirectories()){
        foreach(var file in sub.GetFiles())file.Delete();
        sub.Delete();
    }
    temp.Delete();
}
Console.WriteLine($"{checks} tests passed.");
return 0;

sealed class Fake(int exit,params Reading[] samples) : ITarget {
    public int Actions {get;private set;}
    private int index;
    public Task<Reading> Read()=>Task.FromResult(samples[index++]);
    public Task<int> Execute(Plan plan,Binding bound,Reading? confirmed=null) {Actions++;return Task.FromResult(exit);}
}
