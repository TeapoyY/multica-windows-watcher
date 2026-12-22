using Watcher;

var cfg=new Settings{EnableRecovery=true,ConfirmSeconds=5,VerifySeconds=15};
if(args is ["--live-read"]) {
    var result=await new LocalDocker(cfg with {EnableRecovery=false,DatabaseProbe=true}).Read();
    Console.WriteLine(Codec.Print(result.Data));
    return result.Data.Problem==Reason.None?0:1;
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
string row(string id,string service,string ports)=>$"{id}|multica|{service}|False|running||{ports}";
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
var temp=Directory.CreateTempSubdirectory("watcher-tests-");
try {
    async Task<Observation> Scenario(Fake target,Settings? config=null,Attempt? attempt=null,bool bind=true) {
        var store=new Store(Guid.NewGuid().ToString("N"),temp.FullName);
        using var lease=store.Lock();
        if(bind)Store.Write(store.BindingPath,bound);
        if(attempt!=null)Store.Write(store.AttemptPath,attempt);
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
    public Task<int> Execute(Plan plan,Binding bound) {Actions++;return Task.FromResult(exit);}
}
