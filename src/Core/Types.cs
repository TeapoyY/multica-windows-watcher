using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Watcher;

public enum Role { Database, Backend, Frontend }
public enum State { Unknown, Running, Exited, Unhealthy, Starting, Other }
public enum Result { Unknown, Healthy, Alert, Recovered, Blocked, InProgress }
public enum ActionKind { None, Start, Restart, StartDesktop, RestartDesktop, RecoverStalledDesktop }
public enum Reason {
    None, InvalidSettings, MissingSettings, Locked, InvalidContext, EngineOffline, InventoryUnavailable,
    MissingService, DuplicateService, WrongProject, MissingPort, StartupInProgress, NotRunning,
    DatabaseUnhealthy, BackendUnavailable, FrontendUnavailable, AgentUnavailable, DatabaseProbeFailed,
    DatabaseWaits, Unbound, BindingChanged, Cooldown, TimedOut, UnconfirmedCommand, CommandFailed,
    ReadOnly, EvidenceChanged, VerificationFailed, StorageError, UnexpectedError, PreviousRunInterrupted,
    AgentBusy, DatabaseBusy, MigrationOrReadiness, DesktopStillRunning, SharedOrUnknownEngine,
    ListFailed, InspectFailed, InspectTimeout, NoRecentScope, ScopeChanged, WaitingForRepeat,
    HostBusy, WslScopeUnknown, WslResetFailed, DesktopStartFailed, RestartNotVerified
}

public sealed record Settings
{
    public string Project { get; init; } = "multica";
    public string Context { get; init; } = "desktop-linux";
    public string DatabaseService { get; init; } = "postgres";
    public string BackendService { get; init; } = "backend";
    public string FrontendService { get; init; } = "frontend";
    public int BackendContainerPort { get; init; } = 8080;
    public int FrontendContainerPort { get; init; } = 3000;
    public string ReadyPath { get; init; } = "/readyz";
    public string WebPath { get; init; } = "/health";
    public string ApiPath { get; init; } = "/api/config";
    public string[] Profiles { get; init; } = [];
    public bool DatabaseProbe { get; init; }
    public bool EnableRecovery { get; init; }
    public bool AllowDatabaseRestart { get; init; }
    public bool AllowDesktopStart { get; init; }
    public bool AllowDedicatedDesktopRestart { get; init; }
    public bool AllowStalledDesktopRecovery { get; init; }
    public bool AllowDedicatedWslReset { get; init; }
    public int IntervalMinutes { get; init; } = 60;
    public int ConfirmSeconds { get; init; } = 20;
    public int CooldownMinutes { get; init; } = 15;
    public int VerifySeconds { get; init; } = 90;
    public string Service(Role role) => role switch {
        Role.Database => DatabaseService, Role.Backend => BackendService, _ => FrontendService
    };

    public static bool Name(string? s) => s is not null && Regex.IsMatch(s,@"\A[a-zA-Z0-9][a-zA-Z0-9_.-]{0,62}\z")
        && !s.EndsWith('.') && !Regex.IsMatch(s,@"\A(con|prn|aux|nul|com[0-9]|lpt[0-9])(\.|\z)",RegexOptions.IgnoreCase);
    public bool Valid() {
        var services = Enum.GetValues<Role>().Select(Service).ToArray();
        return (!AllowDedicatedWslReset || AllowStalledDesktopRecovery) &&
            (!AllowStalledDesktopRecovery || (AllowDedicatedDesktopRestart && Context=="desktop-linux")) &&
            Name(Project) && Name(Context) && services.All(Name) && services.Distinct().Count()==3 &&
            BackendContainerPort is >0 and <=65535 && FrontendContainerPort is >0 and <=65535 &&
            new[]{ReadyPath,WebPath,ApiPath}.All(x=>x!=null && Regex.IsMatch(x,@"\A/[a-zA-Z0-9_./-]{0,150}\z")
                    && !x.Contains("//") && !x.Contains("..")) &&
            Profiles is {Length: <=12} && Profiles.All(Name) && Profiles.Distinct(StringComparer.OrdinalIgnoreCase).Count()==Profiles.Length &&
            IntervalMinutes is >=1 and <=1440 && ConfirmSeconds is >=5 and <=120 &&
            CooldownMinutes is >=1 and <=1440 && VerifySeconds is >=15 and <=300;
    }
}

public static class Codec
{
    public static readonly JsonSerializerOptions Format = new(JsonSerializerDefaults.General) {
        PropertyNamingPolicy=JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling=JsonUnmappedMemberHandling.Disallow,
        Converters={ new JsonStringEnumConverter(allowIntegerValues:false) }
    };
    public static string Print<T>(T data,bool pretty=false) => JsonSerializer.Serialize(data,
        pretty ? new JsonSerializerOptions(Format){WriteIndented=true}:Format);
}

public sealed record Sample {
    public DateTimeOffset At { get; init; } = DateTimeOffset.UtcNow;
    public Reason Probe { get; init; }
    public int? ProbeExit { get; init; }
    public int? KernelWaits { get; init; }
    public Reason? ScopeCheck { get; init; }
    public State Database {get; init;}
    public State Backend {get; init;}
    public State Frontend {get; init;}
    public int? Ready {get; init;}
    public int? Api {get; init;}
    public int? Web {get; init;}
    public int? Proxy {get; init;}
    public int Agents {get; init;}
    public int Online {get; init;}
    public int Active {get; init;}
    public int Pending {get; init;}
    public int? Locks {get; init;}
    public int? Wal {get; init;}
    public int? LongQueries {get; init;}
    [JsonIgnore] public int Running => new[]{Database,Backend,Frontend}.Count(v=>v==State.Running);
    public State For(Role r) => r switch {Role.Database=>Database,Role.Backend=>Backend,_=>Frontend};
    [JsonIgnore] public Reason Problem {
        get {
            if(Probe!=Reason.None)return Probe;
            if(new[]{Backend,Database,Frontend}.Contains(State.Starting))return Reason.StartupInProgress;
            if(Database==State.Unhealthy)return Reason.DatabaseUnhealthy;
            if(Running!=3)return Reason.NotRunning;
            if(Ready!=200 && Api==200)return Reason.MigrationOrReadiness;
            if(Ready!=200 || Api!=200)return Reason.BackendUnavailable;
            if(Web!=200 || Proxy!=200)return Reason.FrontendUnavailable;
            if(Wal>0 || LongQueries>0 || Locks>0)return Reason.DatabaseWaits;
            if(Online!=Agents || Pending>0)return Reason.AgentUnavailable;
            return Reason.None;
        }
    }
}

// IDs are used only for local binding. They are absent from Sample and every report.
public sealed record Binding(string Context,string Engine,string Project,string Database,string Backend,string Frontend) {
    public string Id(Role r)=>r switch {Role.Database=>Database, Role.Backend=>Backend, _=>Frontend};
    public bool Valid(Settings s) => Context==s.Context && Project==s.Project && Settings.Name(Engine)
        && Enum.GetValues<Role>().All(r=>Regex.IsMatch(Id(r)??"",@"\A[a-f0-9]{64}\z"))
        && new[]{Backend,Frontend,Database}.Distinct().Count()==3;
}
// Dedicated scope is local control data. Partial inventory must never populate Stack.
public sealed record DedicatedScope(Binding Stack,string Layout,Guid? Vm=null);
public sealed record Witness(DateTimeOffset At,DedicatedScope Scope,DateTimeOffset? FirstStall=null,string? WaitGroup=null);
public sealed record Reading(Sample Data, Binding? Stack=null,DedicatedScope? Scope=null,
                             string? WaitGroup=null,DateTimeOffset? OldestStart=null);
public sealed record Plan(ActionKind Action=ActionKind.None,Role? Service=null);
public sealed record Observation(DateTimeOffset At, Result Status, Reason Reason, Sample Before, Sample Current, Plan Plan,
                                 int? Exit=null,int StartedOriginals=0) {
    public static Observation Failure(Reason reason) {
        var empty=new Sample{ Probe=reason };
        return new(DateTimeOffset.UtcNow,Result.Blocked,reason,empty,empty,new());
    }
    [JsonIgnore] public int ExitCode => Status switch {Result.Healthy or Result.Recovered=>0,Result.Alert=>2,_=>3};
}
public sealed record Attempt(DateTimeOffset At,bool Uncertain,Role? FailedRestart=null,Binding? RestartTarget=null);
