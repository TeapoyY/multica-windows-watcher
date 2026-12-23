using System.Text;

namespace Watcher;

// Pure projection of typed, finite states. No settings, paths, identifiers or command output.
public static class Reports {
    public static string Http(int? x)=>x switch {null=>"unknown",-1=>"timeout",0=>"unreachable",_=>x.ToString()!};
    public static string Describe(Plan plan)=>plan.Service==null?plan.Action.ToString():$"{plan.Action} {plan.Service}";
    public static string Draft(Observation e) {
        var text=new StringBuilder("### Multica on Windows / Docker Desktop\n\n");
        text.AppendLine($"UTC observation: {e.At.UtcDateTime:yyyy-MM-dd HH:mm:ss}");
        text.AppendLine($"Watcher result: {e.Status} ({e.Reason})");
        void SampleText(Sample s) {
            text.AppendLine($"- Containers: database {s.Database}, backend {s.Backend}, frontend {s.Frontend}");
            text.AppendLine($"- HTTP: readiness {Http(s.Ready)}, API {Http(s.Api)}, web {Http(s.Web)}, proxy {Http(s.Proxy)}");
            if(s.Agents>0)text.AppendLine($"- Local daemons: {s.Online}/{s.Agents} reachable, {s.Active} active, {s.Pending} reports pending or failed");
            if(s.Locks!=null)text.AppendLine($"- Database: locks {s.Locks}, WAL waits {s.Wal}, long queries {s.LongQueries}");
            if(s.Probe!=Reason.None)text.AppendLine($"- Probe: {s.Probe}"+(s.ProbeExit is int rc?$" (exit {rc})":""));
            if(s.KernelWaits is int waits)text.AppendLine($"- Threads in uninterruptible sleep: {waits}");
            if(s.ScopeCheck is Reason reason)text.AppendLine($"- Dedicated host check: {reason}");
        }
        text.AppendLine("\n### Observations\n");
        SampleText(e.Before);
        if(e.StartedOriginals>0)text.AppendLine($"- Original containers started during recovery: {e.StartedOriginals}");
        if(e.Plan.Action!=ActionKind.None)text.AppendLine($"\nRecovery request: {Describe(e.Plan)}. Exit code: {e.Exit?.ToString()??"not confirmed"}.");
        if(e.Before!=e.Current) {
            text.AppendLine("\n### Last observed sample\n");
            SampleText(e.Current);
        }
        text.AppendLine("\n### Expected behavior\n\nThe configured services should respond to local health checks.");
        text.AppendLine("\n### Additional context to supply before filing\n\n- Windows, Docker Desktop and Multica versions\n- Reproduction steps and observed impact\n- Relevant redacted diagnostics");
        return text.ToString();
    }
}
