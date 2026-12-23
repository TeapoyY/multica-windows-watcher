using Watcher;
using System.Text.Json;

internal static class Program {
    static void Usage() => Console.WriteLine("""
        Multica Windows Watcher
          watcher init [--project NAME] [--context NAME] [--enable-recovery] [--interval MINUTES]
          watcher check          Probe once without changes or saved history
          watcher bind           Pin the three existing Compose containers on this local engine
          watcher run            Record a check, following the saved opt-in recovery policy
          watcher status         Print the last saved observation
          watcher report         Format the latest observation as an offline Markdown draft
          watcher acknowledge    Release a timeout latch after manually checking the prior command
        All commands accept --instance NAME (default: default).
        """);

    static async Task<int> Main(string[] args) {
        if(args.Length==0 || args[0] is "help" or "--help"){Usage();return 0;}
        try {
            var options=new Dictionary<string,string>();
            for(int i=1;i<args.Length;i++) {
                var key=args[i];
                if(key=="--enable-recovery" && args[0]=="init"){options.Add(key,"true");continue;}
                if(key!="--instance" && (args[0]!="init" || key is not ("--project" or "--context" or "--interval")))
                    throw new ArgumentException();
                if(++i>=args.Length)throw new ArgumentException();
                options.Add(key,args[i]);
            }
            var store=new Store(options.GetValueOrDefault("--instance","default"));
            switch(args[0]) {
                case "init": {
                    using var lease=store.Lock();
                    if(File.Exists(store.SettingsPath)) {Console.Error.WriteLine("Existing settings unchanged.");return 3;}
                    var cfg=new Settings {
                        Project=options.GetValueOrDefault("--project","multica"),
                        Context=options.GetValueOrDefault("--context","desktop-linux"),
                        IntervalMinutes=int.Parse(options.GetValueOrDefault("--interval","60")),
                        EnableRecovery=options.ContainsKey("--enable-recovery")
                    };
                    if(!cfg.Valid())throw new ArgumentException();
                    Store.Write(store.SettingsPath,cfg);
                    Console.WriteLine("Created local settings in %LOCALAPPDATA%\\MulticaWindowsWatcher\\instances\\<instance>.");
                    return 0;
                }
                case "bind": {
                    using var lease=store.Lock();
                    var cfg=store.Load();
                    var reading=await new LocalDocker(cfg).Read();
                    if(reading.Stack==null || !reading.Stack.Valid(cfg) || reading.Data.Probe!=Reason.None){
                        Console.Error.WriteLine($"Binding declined: {reading.Data.Problem}");return 3;
                    }
                    Store.Write(store.BindingPath,reading.Stack);
                    File.Delete(store.ScopePath);
                    if(reading.Data.Problem==Reason.None && reading.Scope!=null)
                        Store.Write(store.ScopePath,new Witness(DateTimeOffset.UtcNow,reading.Scope));
                    if(Store.Read<Attempt>(store.AttemptPath) is { FailedRestart:not null } attemptAtBind)
                        Store.Write(store.AttemptPath,attemptAtBind with{FailedRestart=null,RestartTarget=null});
                    Console.WriteLine("Bound all three service identities. No services changed.");
                    return 0;
                }
                case "check": case "run": {
                    var row=await Runner.Start(store,args[0]=="run");
                    Console.WriteLine(Codec.Print(row,true));return row.ExitCode;
                }
                case "status": case "report": {
                    var e=Store.Read<Observation>(store.LastPath);
                    if(e==null){Console.Error.WriteLine("No recorded run.");return 3;}
                    Console.WriteLine(args[0]=="report"?Reports.Draft(e):Codec.Print(e,true));
                    return 0;
                }
                case "acknowledge": {
                    using var lease=store.Lock();
                    var attempt=Store.Read<Attempt>(store.AttemptPath);
                    if(attempt?.Uncertain==true)Store.Write(store.AttemptPath,attempt with{Uncertain=false});
                    Console.WriteLine("No unacknowledged timeout. Cooldown preserved.");
                    return 0;
                }
                default:Usage();return 1;
            }
        }catch(Exception ex){
            Console.Error.WriteLine(ex switch {
                JsonException=>"Invalid settings or local state. Check the documented schema.",
                FileNotFoundException=>"Settings missing. Run watcher init.",
                IOException or UnauthorizedAccessException=>"Watcher busy or local file inaccessible.",
                _=>"Invalid arguments or unexpected failure. See watcher help."
            });return 3;
        }
    }
}
