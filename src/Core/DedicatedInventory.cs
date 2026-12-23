using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Watcher;

// This independent query remains available on some engines when container inspect hangs.
// All containers, including stopped or one-off workloads, must be accounted for.
public sealed record DedicatedInventory(DedicatedScope Scope,int ApiPort,int WebPort) {
    public const string Format = """{{.ID}}|{{.Label "com.docker.compose.project"}}|{{.Label "com.docker.compose.service"}}|{{.Label "com.docker.compose.oneoff"}}|{{.State}}|{{.Label "com.docker.compose.project.config_files"}}|{{.Mounts}}|{{.Ports}}""";

    static int? Port(string raw,int target) {
        int? found=null;
        foreach(string token in raw.Split(',',StringSplitOptions.TrimEntries)) {
            if(!token.EndsWith("->"+target+"/tcp",StringComparison.Ordinal))continue;
            var match=Regex.Match(token,@"\A(?:127\.0\.0\.1|0\.0\.0\.0):([0-9]{1,5})->[0-9]+/tcp\z");
            if(!match.Success) {
                if(token.StartsWith("[::]:",StringComparison.Ordinal))continue;
                return null;
            }
            if(!int.TryParse(match.Groups[1].Value,out int port) || port is <1 or >65535 ||
               (found!=null && found!=port))return null;
            found=port;
        }
        return found;
    }

    public static DedicatedInventory? Parse(Settings settings,string engine,string filtered,string listing) {
        var lines=listing.Split('\n',StringSplitOptions.TrimEntries);
        if(lines.Length!=3)return null;
        var ids=new Dictionary<string,string>(StringComparer.Ordinal);
        int? api=null,web=null;
        foreach(var line in lines) {
            string[] v=line.Split('|');
            if(v.Length!=8 || v[1]!=settings.Project || !v[3].Equals("false",StringComparison.OrdinalIgnoreCase) ||
               v[4]!="running" || string.IsNullOrWhiteSpace(v[5]) || !ids.TryAdd(v[2],v[0]))return null;
            if(v[2]==settings.BackendService)api=Port(v[7],settings.BackendContainerPort);
            else if(v[2]==settings.FrontendService)web=Port(v[7],settings.FrontendContainerPort);
            else if(v[2]!=settings.DatabaseService)return null;
        }
        if(api==null || web==null || api==web)return null;
        var bound=new Binding(settings.Context,engine,settings.Project,ids[settings.DatabaseService],
                              ids[settings.BackendService],ids[settings.FrontendService]);
        if(!bound.Valid(settings) || !LocalDocker.Dedicated(filtered,bound))return null;
        // Include route choices and service mapping. No raw mounts, ports or paths are persisted.
        string canonical=Codec.Print(new {Rows=lines.Order(StringComparer.Ordinal),Api=api,Web=web,
            settings.ApiPath,settings.WebPath,settings.ReadyPath,settings.Profiles,settings.DatabaseProbe});
        string digest=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)));
        return new(new(bound,digest),api.Value,web.Value);
    }
}
