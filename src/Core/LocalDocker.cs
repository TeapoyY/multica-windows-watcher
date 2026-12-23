using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Watcher;

public interface ITarget {
    Task<Reading> Read();
    Task<int> Execute(Plan plan, Binding bound, Reading? confirmed=null);
}
public record Response(int Code,string Output);

public static class ProcessRunner {
    // Bounded pipes: a Docker plugin can outlive its parent. Do not wait for inherited handles.
    static async Task<string> Read(StreamReader reader,int limit,CancellationToken stop) {
        char[] buffer=new char[4096];
        var text=new StringBuilder();
        try {
            while(true) {
                int n=await reader.ReadAsync(buffer.AsMemory(),stop);
                if(n==0)break;
                if(text.Length+n>limit)limit=-1;
                if(limit>=0)text.Append(buffer,0,n);
            }
        } catch (Exception e) when (e is IOException or OperationCanceledException or ObjectDisposedException) {return "";}
        return limit<0?"":text.ToString().Trim();
    }
    public static async Task<Response> Run(string file,IEnumerable<string> args,int seconds) {
        var start=new ProcessStartInfo(file){UseShellExecute=false,CreateNoWindow=true,
            RedirectStandardOutput=true,RedirectStandardError=true,RedirectStandardInput=true};
        foreach(var arg in args)start.ArgumentList.Add(arg);
        foreach(string key in new[]{"DOCKER_HOST","DOCKER_CONTEXT","DOCKER_TLS_VERIFY","DOCKER_CERT_PATH"})start.Environment.Remove(key);
        using var child=new Process{StartInfo=start};
        using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(seconds));
        try {
            child.Start();
            child.StandardInput.Close();
            var output=Read(child.StandardOutput,1024*1024,stop.Token);
            var errors=Read(child.StandardError,0,stop.Token);
            await child.WaitForExitAsync(stop.Token);
            await Task.WhenAll(output,errors).WaitAsync(stop.Token);
            return new(child.ExitCode,await output);
        } catch(OperationCanceledException) {
            // Only a known exited direct CLI can qualify for later timeout recovery.
            // Never terminate a plugin tree or an unrelated process by name.
            try {
                if(!child.HasExited)child.Kill();
                await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(3));
            } catch {return new(129,"");}
            return new(124,"");
        } catch (Exception e) when (e is IOException or InvalidOperationException or System.ComponentModel.Win32Exception) {
            return new(126,"");
        }
    }
}

public record Container(string Id,string Service, State State, int? Port,DateTimeOffset? Started=null);
public sealed partial class LocalDocker : ITarget {
    private readonly Settings config;
    private readonly Func<string[],int,Task<Response>> command;
    private readonly Func<int?,string,Task<int?>> probe;
    private readonly Func<string,Guid?,Task<Response>> host;
    private static readonly HttpClient Web = new(new HttpClientHandler { UseProxy=false,AllowAutoRedirect=false,UseCookies=false })
        {Timeout=TimeSpan.FromSeconds(5),MaxResponseContentBufferSize=1048576};

    public LocalDocker(Settings config,Func<string[],int,Task<Response>>? runner=null,
                       Func<int?,string,Task<int?>>? http=null,Func<string,Guid?,Task<Response>>? hostRunner=null) {
        this.config=config;
        probe=http??Http;
        host=hostRunner??HostCommand;
        string path=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"Docker","Docker","resources","bin","docker.exe");
        command=runner??((args,seconds)=>ProcessRunner.Run(config.AllowDedicatedWslReset||File.Exists(path)?path:"docker.exe",args,seconds));
    }
    Task<Response> Docker(int timeout,params string[] args) => command(["--context",config.Context,..args],timeout);
    async Task<bool> LocalContext() {
        var r=await Docker(8,"context","inspect",config.Context,"--format","{{.Endpoints.docker.Host}}");
        return r.Code==0 && r.Output is "npipe:////./pipe/dockerDesktopLinuxEngine" or "npipe:////./pipe/docker_engine";
    }
    static int? PublishedPort(string json,int target) {
        using var doc=JsonDocument.Parse(json);
        if(doc.RootElement.ValueKind!=JsonValueKind.Object ||
            !doc.RootElement.TryGetProperty(target+"/tcp",out var port) || port.ValueKind!=JsonValueKind.Array)return null;
        var targets=new HashSet<int>();
        foreach(var item in port.EnumerateArray()) {
            var ip=item.GetProperty("HostIp").GetString();
            if(ip is "127.0.0.1" or "0.0.0.0" &&
               int.TryParse(item.GetProperty("HostPort").GetString(),out var n) && n is >0 and <=65535)targets.Add(n);
        }
        return targets.Count==1?targets.Single():null;
    }
    public static (Reason,Dictionary<Role,Container>) Parse(Settings cfg,string listing,string rows) {
        var table=new Dictionary<Role,Container>();
        string[] ids=listing.Split('\n',StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries);
        string[] detail=rows.Split('\n',StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries);
        if(ids.Length==0)return (Reason.MissingService,table);
        if(ids.Length!=detail.Length||ids.Distinct().Count()!=ids.Length)return (Reason.InventoryUnavailable,table);
        foreach(string line in detail) {
            var f=line.Split('|');
            if(f.Length!=8 || !ids.Contains(f[0]) || !Regex.IsMatch(f[0],@"\A[a-f0-9]{64}\z"))return (Reason.InventoryUnavailable,table);
            if(f[1]!=cfg.Project)return (Reason.WrongProject,table);
            if(f[3].Equals("True",StringComparison.OrdinalIgnoreCase))continue;
            foreach(Role k in Enum.GetValues<Role>()) {
                if(f[2]!=cfg.Service(k))continue;
                if(table.ContainsKey(k))return (Reason.DuplicateService,table);
                State state=f[4] switch {
                    "exited"=>State.Exited, "restarting"=>State.Starting,
                    "running"=> f[5] switch {"unhealthy"=>State.Unhealthy,"starting"=>State.Starting,"" or "healthy"=>State.Running,_=>State.Unknown},
                    _=>State.Other};
                int? port=k==Role.Database?null:PublishedPort(f[6],k==Role.Backend?cfg.BackendContainerPort:cfg.FrontendContainerPort);
                DateTimeOffset? started=DateTimeOffset.TryParse(f[7],CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal,out var when)?when:null;
                table.Add(k,new(f[0],f[2],state,port,started));
            }
        }
        return (table.Count==3?Reason.None:Reason.MissingService,table);
    }
    sealed record Inventory(Reason Error,Binding? Id=null,Dictionary<Role,Container>? Rows=null,
                            DedicatedInventory? Listed=null,int? Exit=null);
    async Task<Inventory> Inspect() {
        if(!await LocalContext())return new(Reason.InvalidContext);
        var info=await Docker(10,"info","--format","{{.ServerVersion}}|{{.OSType}}|{{.ID}}");
        string[] version=info.Output.Split('|');
        if(info.Code!=0 || version.Length!=3 || !Regex.IsMatch(version[0],@"^v?\d+\.\d+\.\d+[\w.+-]*$"))
            return new(Reason.EngineOffline);
        if(version[1]!="linux" || !Settings.Name(version[2]))return new(Reason.InvalidContext);
        var ps=await Docker(10,"ps","-a","--no-trunc","--filter","label=com.docker.compose.project="+config.Project,"--format","{{.ID}}");
        if(ps.Code!=0)return new(Reason.ListFailed,Exit:ps.Code);
        if(ps.Output=="")return new(Reason.MissingService);
        var ids=ps.Output.Split('\n',StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries);
        if(ids.Length is 0 or >100 || ids.Any(s=>!Regex.IsMatch(s,@"\A[a-f0-9]{64}\z")))return new(Reason.InventoryUnavailable);
        const string format="{{.Id}}|{{index .Config.Labels \"com.docker.compose.project\"}}|"+
            "{{index .Config.Labels \"com.docker.compose.service\"}}|{{index .Config.Labels \"com.docker.compose.oneoff\"}}|"+
            "{{.State.Status}}|{{with index .State \"Health\"}}{{.Status}}{{end}}|{{json .NetworkSettings.Ports}}|{{.State.StartedAt}}";
        var meta=await Docker(12,["inspect","--type","container","--format",format,..ids]);
        if(meta.Code!=0 && meta.Code!=124)return new(Reason.InspectFailed,Exit:meta.Code);
        DedicatedInventory? listed=null;
        if(meta.Code==124 || config.AllowStalledDesktopRecovery) {
            var all=await Docker(10,"ps","-a","--no-trunc","--format",DedicatedInventory.Format);
            if(all.Code==0)listed=DedicatedInventory.Parse(config,version[2],ps.Output,all.Output);
            if(listed!=null && !await DedicatedEngine(listed.Scope.Stack))listed=null;
            if(listed!=null && config.AllowDedicatedWslReset) {
                var vm=await host("Check",null);
                if(vm.Code==0 && Guid.TryParse(vm.Output,out var id) && id!=Guid.Empty)
                    listed=listed with{Scope=listed.Scope with{Vm=id}};
            }
        }
        if(meta.Code==124)return new(Reason.InspectTimeout,Listed:listed,Exit:124);
        var (reason,table)=Parse(config,ps.Output,meta.Output);
        if(reason!=Reason.None)return new(reason);
        var stack=new Binding(config.Context,version[2],config.Project,table[Role.Database].Id,
            table[Role.Backend].Id,table[Role.Frontend].Id);
        if(listed?.Scope.Stack!=stack || table[Role.Backend].Port!=listed.ApiPort ||
           table[Role.Frontend].Port!=listed.WebPort)listed=null;
        return new(reason,stack,table,listed);
    }

    static async Task<int?> Http(int? port,string path) {
        if(port==null)return null;
        try {
            using var resp=await Web.GetAsync($"http://127.0.0.1:{port}{path}",HttpCompletionOption.ResponseHeadersRead);
            return (int)resp.StatusCode;
        } catch (TaskCanceledException) {return -1;}
        catch (HttpRequestException) {return 0;}
    }
    static async Task<(int Online,int Active,int Pending)> Agent(string profile) {
        try {
            string dir=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),".multica","profiles",profile);
            using var file=JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(dir,"daemon.port")));
            int port=file.RootElement.GetProperty("port").GetInt32();
            int pid=file.RootElement.GetProperty("pid").GetInt32();
            if(port is <1 or >65535 || pid<1)return default;
            using var result=JsonDocument.Parse(await Web.GetStringAsync($"http://127.0.0.1:{port}/health"));
            var root=result.RootElement;
            if(root.GetProperty("profile").GetString()!=profile || root.GetProperty("pid").GetInt32()!=pid ||
                root.GetProperty("status").GetString()!="running")return default;
            using var proc=Process.GetProcessById(pid);
            if(!proc.ProcessName.Equals("multica",StringComparison.OrdinalIgnoreCase))return default;
            var a=root.GetProperty("active_task_count").GetInt32();
            var p=root.GetProperty("pending_terminal_report_count").GetInt32();
            var f=root.GetProperty("failed_terminal_report_count").GetInt32();
            if(a<0 || p<0 || f<0)return default;
            return (1,a,checked(p+f));
        } catch {return default;}
    }
    async Task<(int? Locks,int? Wal,int? Long)> Database(string id) {
        if(!config.DatabaseProbe)return default;
        const string sql="""
            BEGIN READ ONLY;
            SET LOCAL statement_timeout='3s';
            SELECT count(*) FILTER (WHERE wait_event_type='Lock'),
              count(*) FILTER (WHERE wait_event IN ('WALWrite','WALSync','WalSync')),
              count(*) FILTER (WHERE state='active' AND query_start < now()-interval '60 seconds')
            FROM pg_stat_activity WHERE datname=current_database() AND pid<>pg_backend_pid();
            ROLLBACK;
            """;
        const string shell="""exec psql -X -qAt --no-password -v ON_ERROR_STOP=1 -U "$POSTGRES_USER" -d "$POSTGRES_DB" -c "$1" """;
        var db=await Docker(9,"exec",id,"sh","-c",shell,"psql",sql);
        var nums=db.Output.Split('|');
        if(db.Code!=0 || nums.Length!=3 || !nums.All(x=>int.TryParse(x,out var n)&&n>=0))return default;
        return (int.Parse(nums[0]),int.Parse(nums[1]),int.Parse(nums[2]));
    }
    async Task<(int? Count,string? Group)> Waits(Binding id) {
        // Limit this read to server threads in the two original namespaces. The
        // thread set stays local and is only compared as a digest between samples.
        const string script="""
            for f in /proc/[0-9]*/task/[0-9]*/status; do
                [ -r "$f" ] || continue
                case "$f" in /proc/1/*) first=1;; *) first=0;; esac
                awk -v first="$first" '$1=="Name:" {n=$2} $1=="State:" && $2=="D" && (first || n=="postgres") {print FILENAME}' "$f"
            done
            """;
        async Task<string[]?> Threads(Role role) {
            var response=await Docker(8,"exec",id.Id(role),"sh","-c",script);
            if(response.Code!=0)return null;
            return response.Output.Split('\n',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries)
                .Where(x=>Regex.IsMatch(x,@"\A/proc/[0-9]+/task/[0-9]+/status\z")).Select(x=>role+x).ToArray();
        }
        var sets=await Task.WhenAll(Threads(Role.Database),Threads(Role.Backend));
        var all=sets.SelectMany(x=>x??[]).Distinct().Order(StringComparer.Ordinal).ToArray();
        if(all.Length==0)return (sets.Any(x=>x==null)?null:0,null);
        return (all.Length,Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n',all)))));
    }

    public async Task<Reading> Read() {
        try {
            if(!config.Valid())return new(new(){Probe=Reason.InvalidSettings});
            var (issue,id,rows,listed,exit)=await Inspect();
            if(id==null && listed==null)return new(new(){Probe=issue,ProbeExit=exit});
            var db=rows?[Role.Database];var api=rows?[Role.Backend];var ui=rows?[Role.Frontend];
            var apiPort=api?.Port??listed?.ApiPort;
            var webPort=ui?.Port??listed?.WebPort;
            var http=Task.WhenAll(probe(apiPort,config.ReadyPath),probe(apiPort,config.ApiPath),
                                  probe(webPort,config.WebPath),probe(webPort,config.ApiPath));
            var agents=Task.WhenAll(config.Profiles.Select(Agent));
            // Do not exec inside a container identified only through a fallback listing.
            var sql=db==null?null:Database(db.Id);
            var codes=await http;var health=await agents;var waits=sql==null?default:await sql;
            Reason? scopeIssue=!config.AllowStalledDesktopRecovery?null:listed==null?Reason.SharedOrUnknownEngine:
                config.AllowDedicatedWslReset && listed.Scope.Vm==null?Reason.WslScopeUnknown:null;
            (int? Count,string? Group) kernel=default;
            if(config.AllowStalledDesktopRecovery && id!=null && listed!=null && codes is [-1,-1,200,-1])
                kernel=await Waits(id);
            if((api?.State==State.Running && api.Port==null)||(ui?.State==State.Running && ui.Port==null))issue=Reason.MissingPort;
            else if(config.DatabaseProbe && db?.State==State.Running && waits.Locks==null)issue=Reason.DatabaseProbeFailed;
            return new(new(){
                Database=db?.State??State.Unknown, Backend=api?.State??State.Unknown, Frontend=ui?.State??State.Unknown,
                Probe=issue,ProbeExit=exit,
                ScopeCheck=scopeIssue,KernelWaits=kernel.Count,
                Ready=codes[0],Api=codes[1],Web=codes[2],Proxy=codes[3],
                Agents=health.Length,Online=health.Sum(x=>x.Online),Active=health.Sum(x=>x.Active),Pending=health.Sum(x=>x.Pending),
                Locks=waits.Locks,Wal=waits.Wal,LongQueries=waits.Long
            },id,listed?.Scope,kernel.Group,
              rows!=null && rows.Values.All(c=>c.Started!=null)?rows.Values.Min(c=>c.Started):null);
        } catch{return new(new(){Probe=Reason.InventoryUnavailable});}
    }
    public async Task<int> Execute(Plan plan,Binding bound,Reading? confirmed=null) {
        if(!config.EnableRecovery || !bound.Valid(config))return 125;
        if(plan.Action==ActionKind.StartDesktop && config.AllowDesktopStart && config.Context=="desktop-linux") {
            if(!await LocalContext())return 125;
            if(Process.GetProcessesByName("com.docker.backend").Length!=0 || Process.GetProcessesByName("Docker Desktop").Length!=0)return 127;
            return (await Docker(120,"desktop","start","--timeout","105")).Code;
        }
        var fresh=await Read();
        if(plan.Action==ActionKind.RecoverStalledDesktop) {
            var expectedScope=confirmed?.Scope;
            if(expectedScope==null || plan.Service!=Role.Backend || fresh.Scope!=expectedScope ||
               fresh.WaitGroup!=confirmed!.WaitGroup || fresh.Data.Probe!=confirmed.Data.Probe ||
               Policy.StallCheck(config,bound,fresh)!=Reason.None)return 125;
            if((await host("Idle",null)).Code!=0)return 130;
            if(!await DedicatedEngine(bound))return 128;
            var all=await Docker(10,"ps","-a","--no-trunc","--format",DedicatedInventory.Format);
            var ids=string.Join('\n',bound.Backend,bound.Frontend,bound.Database);
            if(all.Code!=0 || DedicatedInventory.Parse(config,bound.Engine,ids,all.Output)?.Scope!=
                (expectedScope with{Vm=null}))return 128;
            if(config.AllowDedicatedWslReset)return await ResetDesktop(expectedScope.Vm!.Value);
            var rc=(await Docker(160,"desktop","restart","--timeout","140")).Code;
            return rc is 0 or 124 or 129 ? rc : 1;
        }
        if(plan.Service is not Role service || fresh.Stack!=bound)return 125;
        if(plan.Action==ActionKind.Start && confirmed!=null) {
            if(Policy.ResumeCandidate(config,bound,confirmed)!=service || Policy.ResumeCandidate(config,bound,fresh)!=service)
                return 125;
            if((await host("Idle",null)).Code!=0)return 130;
            if(!await DedicatedEngine(bound))return 128;
            var ids=await Docker(10,"ps","-a","--no-trunc","--format","{{.ID}}");
            if(ids.Code!=0 || !Dedicated(ids.Output,bound))return 128;
            return (await Docker(45,"start",bound.Id(service))).Code;
        }
        var expected=Policy.Decide(config,bound,fresh).Plan;
        if(plan.Action==ActionKind.RestartDesktop) {
            if(!config.AllowDedicatedDesktopRestart || config.Context!="desktop-linux" ||
                service==Role.Database || expected!=new Plan(ActionKind.Restart,service))return 125;
            if(!await DedicatedEngine(bound))return 128;
            var all=await Docker(10,"ps","-a","--no-trunc","--format","{{.ID}}");
            if(all.Code!=0 || !Dedicated(all.Output,bound))return 128;
            return (await Docker(160,"desktop","restart","--timeout","140")).Code;
        }
        if(expected!=plan)return 125;
        if(plan.Action==ActionKind.Start)return (await Docker(45,"start",bound.Id(service))).Code;
        if(plan.Action!=ActionKind.Restart || (service==Role.Database && !config.AllowDatabaseRestart))return 125;
        return (await Docker(55,"restart","--timeout","20",bound.Id(service))).Code;
    }
    public static bool Dedicated(string listing,Binding b) {
        var ids=listing.Split('\n',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries);
        return ids.Length==3 && new HashSet<string>(ids).SetEquals([b.Database,b.Backend,b.Frontend]);
    }
}
