namespace Watcher;

public sealed partial class LocalDocker {
    static Task<Response> HostCommand(string step,Guid? vm) {
        var shell=Path.Combine(Environment.SystemDirectory,@"WindowsPowerShell\v1.0\powershell.exe");
        var helper=Path.Combine(AppContext.BaseDirectory,"DedicatedHost.ps1");
        var args=new List<string>{"-NoProfile","-NoLogo","-NonInteractive","-ExecutionPolicy","RemoteSigned",
                                  "-File",helper,"-Action",step};
        if(vm!=null)args.AddRange(["-ExpectedVM",vm.Value.ToString("D")]);
        return ProcessRunner.Run(shell,args,step=="Retire"?240:20);
    }

    async Task<bool> DedicatedEngine(Binding bound) {
        if(config.Context!="desktop-linux")return false;
        var endpoint=await Docker(8,"context","inspect",config.Context,"--format","{{.Endpoints.docker.Host}}");
        if(endpoint.Code!=0 || endpoint.Output!="npipe:////./pipe/dockerDesktopLinuxEngine")return false;
        var engine=await Docker(8,"info","--format","{{.OperatingSystem}}|{{.Swarm.LocalNodeState}}|{{.ID}}");
        return engine.Code==0 && engine.Output=="Docker Desktop|inactive|"+bound.Engine;
    }

    async Task<int> ResetDesktop(Guid expected) {
        var live=await host("Check",null);
        if(live.Code!=0 || !Guid.TryParse(live.Output,out var vm) || vm!=expected)return 131;
        // The result of stop can precede the actual exit. The helper independently
        // checks process, service and VM identity before every destructive step.
        var stop=await Docker(75,"desktop","stop","--timeout","55");
        if(stop.Code is not (0 or 1 or 124))return 132;
        bool gone=false;
        for(int i=0;i<13;i++) {
            var retired=await host("Stopped",null);
            if(retired.Code==0){gone=true;break;}
            if(retired.Code!=2)return 132;
            await Task.Delay(TimeSpan.FromSeconds(5));
        }
        if(!gone)return 127;
        if((await host("Retire",expected)).Code!=0)return 132;
        if((await host("Empty",null)).Code!=0 || !await LocalContext())return 132;
        return (await Docker(150,"desktop","start","--timeout","120")).Code==0?0:133;
    }
}
