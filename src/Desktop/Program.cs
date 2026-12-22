using System.Globalization;
using System.Windows;
using System.Windows.Markup;

namespace Watcher.Desktop;

internal static class Program {
    [STAThread]
    public static int Main(string[] args) {
        if(args is ["--make-icon"]){UI.CreateIcon();return 0;}
        bool scheduled=args is ["--scheduled",_];
        try {
            var windowArgs=args.Where(a=>a!="--demo" && a!="--en" && a!="--zh").ToArray();
            if(windowArgs.Length>0 && windowArgs is not ["--instance",_] && !scheduled)return 3;
            var store=new Store(windowArgs.Length>0?windowArgs[1]:"default");
            if(scheduled)return Task.Run(()=>Runner.Start(store,true)).GetAwaiter().GetResult().ExitCode;
            bool demo=args.Contains("--demo");
            bool chinese=args.Contains("--zh")||(!args.Contains("--en")&&CultureInfo.CurrentUICulture.TwoLetterISOLanguageName=="zh");
            var app=new Application{Resources=(ResourceDictionary)XamlReader.Parse(UI.Templates)};
            return app.Run(new Dashboard(store,demo,chinese));
        }catch {
            if(!scheduled)MessageBox.Show("Unable to open Watcher. Verify the instance name and application files.","Multica Windows Watcher");
            return 3;
        }
    }
}

internal static class Demo {
    public static List<Observation> Data() {
        var end=new DateTimeOffset(2025,4,8,14,35,0,TimeSpan.Zero);
        Sample Healthy(int index)=>new(){At=end.AddMinutes(-10*index),Database=State.Running,Backend=State.Running,Frontend=State.Running,
            Ready=200,Api=200,Web=200,Proxy=200,Agents=2,Online=2,Active=index==0?1:0,Locks=0,Wal=0,LongQueries=0};
        return Enumerable.Range(0,12).Select(n=>{
            var sample=Healthy(n);
            var failure=sample with {Backend=State.Exited,Api=0,Ready=0,Proxy=502};
            return n switch {
                2=>new Observation(sample.At,Result.Recovered,Reason.None,failure,sample,new(ActionKind.Start,Role.Backend),0),
                3=>new Observation(sample.At,Result.Alert,Reason.NotRunning,failure,failure,new()),
                _=>new Observation(sample.At,Result.Healthy,Reason.None,sample,sample,new())
            };
        }).ToList();
    }
}
