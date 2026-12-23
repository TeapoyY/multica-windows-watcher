using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using static Watcher.Desktop.UI;
using static Watcher.Desktop.Tone;

namespace Watcher.Desktop;

internal sealed class Dashboard:Window {
    private readonly Store store;
    private readonly bool demo,zh;
    private readonly StackPanel nav=Row();
    private readonly ContentControl main=new(){HorizontalContentAlignment=HorizontalAlignment.Stretch,VerticalContentAlignment=VerticalAlignment.Stretch};
    private readonly TextBlock foot=Txt("",12,Hint);
    private readonly TextBlock message=Txt("",12,Accent,true);
    private readonly DispatcherTimer timer=new(){Interval=TimeSpan.FromSeconds(15)};
    private readonly List<Observation> history=[];
    private Settings? cfg;
    private Observation? current,selected;
    private int tab;
    private bool alertsOnly,busy,badData;
    private string L(string en,string cn)=>zh?cn:en;
    private string Time(DateTimeOffset time)=> (demo?time:time.ToLocalTime()).ToString("MM/dd  HH:mm:ss");
    private static Tone ToneOf(Result status)=>status switch { Result.Healthy=>Normal,Result.Recovered=>Blue,
        Result.InProgress=>Blue,Result.Alert=>Warn,Result.Blocked=>Bad,_=>Muted };
    private string TitleOf(Result state)=>state switch {
        Result.Healthy=>L("All services healthy","服务运行正常"),Result.Recovered=>L("Service recovered","服务已恢复"),
        Result.Blocked=>L("Recovery blocked","恢复受阻"),Result.InProgress=>L("Recovery in progress","正在恢复"),
        Result.Alert=>L("Needs attention","需要检查"),_=>L("No data yet","还没有记录")};
    private string Sub(Observation o)=>(o.Reason==Reason.None?o.Current.ScopeCheck:o.Reason) switch {
        Reason.ListFailed=>L("Docker list failed","容器列表查询失败"),
        Reason.InspectFailed=>L("Docker inspect failed","容器详情查询失败"),
        Reason.InspectTimeout=>L("Docker inspect timed out","容器详情查询超时"),
        Reason.ScopeChanged or Reason.BindingChanged=>L("Deployment changed","部署身份或挂载已变化"),
        Reason.NoRecentScope=>L("No recent verified inventory","缺少近期健康记录"),
        Reason.WaitingForRepeat=>L("Awaiting a repeat after cooldown","等待冷却后再次确认"),
        Reason.SharedOrUnknownEngine=>L("Dedicated engine unverified","无法确认 Docker 独占"),
        Reason.HostBusy=>L("Another client is active","其他客户端仍在操作"),
        Reason.WslScopeUnknown=>L("Dedicated WSL unverified","无法确认 WSL 独占或权限"),
        Reason.UnconfirmedCommand=>L("Previous action unconfirmed","上次操作尚未确认结束"),
        Reason.WslResetFailed=>L("WSL reset unconfirmed","WSL 恢复未确认"),
        Reason.AgentBusy=>L("Waiting for local daemons","等待本机执行端空闲"),
        Reason.Cooldown=>L("Recovery cooldown","恢复冷却中"),
        Reason.TimedOut=>L("Recovery command timed out","恢复命令超时"),
        Reason.VerificationFailed=>L("Verification failed","复验未通过"),
        Reason.RestartNotVerified=>L("New runtime unverified","无法确认新运行环境"),
        _ when o.Plan.Action==ActionKind.RecoverStalledDesktop && o.Reason==Reason.None=>L("Desktop recovery verified","Docker 恢复已验证"),
        _ when o.Reason!=Reason.None=>o.Reason.ToString(),
        _=>o.Plan.Action!=ActionKind.None?Reports.Describe(o.Plan):L("Health check passed","巡检通过")
    };

    internal Dashboard(Store store,bool demo,bool zh){
        this.store=store; this.demo=demo;this.zh=zh;
        Title="Multica Windows Watcher"+(demo?"  ·  Demo":"");
        Icon=LogoImage();WindowStartupLocation=WindowStartupLocation.CenterScreen;
        Width=1150;Height=815;MinWidth=1000;MinHeight=700;
        Background=B(Pale);FontFamily=new FontFamily(zh?"Microsoft YaHei UI, Segoe UI":"Segoe UI, Microsoft YaHei UI");
        FontSize=14;UseLayoutRounding=true;SnapsToDevicePixels=true;
        TextOptions.SetTextFormattingMode(this,TextFormattingMode.Display);
        var frame=GridOf("69 * 38","*");frame.MaxWidth=1460;
        var header=GridOf("*","a * a");
        header.Put(Row(Logo(36),Txt("Multica",22,Ink,true,M(11)),Txt("Watcher",17,Hint,false,M(7,3))));
        nav.Margin=M(32);header.Put(nav,0,1);Nav();
        var tools=Row();
        if(demo)tools.Children.Add(UI.Tag(L("Demo data","演示数据"),Warn));
        else {
            tools.Children.Add(Cmd("folder",L("Local files","本地文件"),OpenFolder));
            tools.Children.Add(Cmd("pulse",L("Check now","立即检查"),async()=>await Probe(),true,L("Read only; no service changes","只读检查，不做恢复")));
            ((Button)tools.Children[1]).Margin=M(10);
        }
        header.Put(tools,0,2);
        var band=Box(header,White,0,M(28,0,28,0));band.BorderBrush=B(LineColor);band.BorderThickness=M(0,0,0,1);frame.Put(band);
        main.Margin=M(28,0,28);frame.Put(main,1);
        var bottom=GridOf("*","* a");bottom.Margin=M(30,0,30);bottom.Put(foot);bottom.Put(message,0,1);frame.Put(bottom,2);
        Content=frame;
        Loaded+=async(_,_)=>{Load(true);if(!demo&&cfg!=null&&current==null)await Probe();if(!demo)timer.Start();};
        timer.Tick+=(_,_)=>Load(false);
        Closed+=(_,_)=>timer.Stop();
    }
    void OpenFolder(){
        try {Directory.CreateDirectory(store.Root);Process.Start(new ProcessStartInfo(store.Root){UseShellExecute=true});}
        catch {message.Text=L("Folder unavailable","目录不可用");}
    }
    void Open(int page){tab=page;Nav();Render();}
    void Nav(){
        nav.Children.Clear();int n=0;
        foreach(var text in new[]{L("Overview","运行概览"),L("History","事件日志"),L("Issue draft","问题草稿")}){
            int id=n++;bool on=tab==id;
            nav.Children.Add(Btn(Txt(text,14,on?Accent:Slate,on),()=>Open(id),text,on?Soft:"Transparent",padding:M(14,9,14,9)));
        }
    }
    void Load(bool first){
        if(busy)return;
        try {
            badData=false;
            if(demo){
                cfg=new Settings{EnableRecovery=true,DatabaseProbe=true,IntervalMinutes=10};
                history.AddRange(Demo.Data());current=history[0];
            } else {
                cfg=store.Load();
                var saved=Store.Read<Observation>(store.LastPath);
                if(saved is {Current:not null,Before:not null,Plan:not null} && (current==null||saved.At>=current.At))current=saved;
                if(first || saved?.At!=history.FirstOrDefault()?.At) {
                    history.Clear();history.AddRange(store.History());
                }
            }
            if(first||tab==0||tab==1&&selected==null)Render();
            foot.Text=demo?L("Synthetic data    ·    UTC    ·    No probes or changes","模拟数据    ·    UTC    ·    不执行任何检测或修改"):
                L("Local only    ·    Saved status refreshes every 15 s    ·    Local time","本机模式    ·    每 15 秒读取状态文件    ·    本地时间");
        } catch {
            badData=true; cfg=null;current=null;history.Clear();selected=null;
            main.Content=Empty();foot.Text=L("Check local settings and file access.","请检查配置和文件访问权限。");
        }
    }
    async Task Probe(){
        if(busy||demo)return;
        busy=true;message.Text=L("Checking…","检查中…");
        try {
            var row=await Task.Run(()=>Runner.Start(store,false));
            if(row.Reason is Reason.MissingSettings or Reason.InvalidSettings){main.Content=Empty();return;}
            cfg=store.Load();badData=false;current=row;selected=null;Open(0);
        } catch{main.Content=Empty();}
        finally{busy=false;message.Text=L("Read-only sample · not saved","只读结果，未写入历史");}
    }
    FrameworkElement Empty(){
        var card=Col(Logo(50),Txt(L("Connect a local installation","连接本地部署"),24,Ink,true,M(0,20,0,8)),
            Txt(L("Run Install.ps1 from the release folder, or initialize an instance with the CLI.","运行安装包里的 Install.ps1，或用命令行初始化实例。"),15,Slate),
            Txt("watcher init    →    watcher check    →    watcher run",16,Accent,true,M(0,20,0,12)),
            Txt(L("If already configured, verify settings.json and the local state files.","若已配置，请检查 settings.json 和本地状态文件。"),13,Hint));
        foreach(FrameworkElement e in card.Children)e.HorizontalAlignment=HorizontalAlignment.Center;
        return Box(card,White,15,new Thickness(25),LineColor,M(0,25,0,0));
    }
    void Render() {
        if(badData||cfg==null){main.Content=Empty();return;}
        main.Content=tab switch {1=>HistoryPage(),2=>Draft(),_=>Overview()};
    }
    Border Metric(string icon,string label,string number,string units,string note,Tone tone){
        var g=GridOf("a * a","* a");
        g.Put(Txt(label,14,Slate,true));
        var badge=Box(UI.Icon(icon,20,ColorOf(tone)),Tint(tone),10,new Thickness(8));
        badge.VerticalAlignment=VerticalAlignment.Top;g.Put(badge,0,1);Grid.SetRowSpan(badge,2);
        g.Put(Row(Txt(number,31,Ink,true),Txt(units,15,Hint,false,M(7,11))),1);
        g.Put(Txt(note,12,Hint),2,0,2);
        return Box(g,White,13,M(19,17,19,16),LineColor);
    }
    FrameworkElement Overview(){
        if(current is not { } row)return Empty();
        var s=row.Current;var config=cfg!;
        var age=DateTimeOffset.UtcNow-row.At;
        bool stale=!demo&&(age.TotalMinutes>config.IntervalMinutes*1.5+2||age.TotalMinutes< -1);
        var level=stale?Warn:ToneOf(row.Status);
        var pane=GridOf("99 133 17 *","*");
        var status=GridOf("*","a * a");
        var symbol=Box(UI.Icon(level==Normal?"check":level==Blue?"pulse":"alert",25,White,2.75),ColorOf(level),40,new Thickness(7));
        var halo=Box(symbol,Tint(level),40,new Thickness(6));halo.VerticalAlignment=VerticalAlignment.Center;status.Put(halo);
        var heading=stale?L("Last sample is stale","上次检测已过期"):TitleOf(row.Status);
        var subtitle=L("Last sample   ","最近检测   ")+Time(row.At)+"     ·     "+Sub(row);
        var h=Col(Txt(heading,25,Ink,true),Txt(subtitle,13,Slate,false,M(0,5)));
        h.Margin=M(15,0,12);status.Put(h,0,1);
        var tag=UI.Tag(config.EnableRecovery?L("Recovery enabled","已开启恢复"):L("Monitor only","仅监控"),config.EnableRecovery?Normal:Blue);
        tag.Margin=M(15);
        status.Put(Row(UI.Icon("clock",17),Txt($"{config.IntervalMinutes} "+L("min interval","分钟间隔"),13,Slate,false,M(7)),tag),0,2);
        pane.Put(status);
        var cards=GridOf("*","* 16 * 16 * 16 *");
        int hits=new[]{s.Ready,s.Web,s.Api,s.Proxy}.Count(v=>v==200);
        bool known=s.Database!=State.Unknown; bool agents=config.Profiles.Length>0||s.Agents>0;
        cards.Put(Metric("docker",L("Containers","Docker 容器"),known?s.Running.ToString():"—","/ 3",L("Compose services","Compose 服务"),Blue));
        bool probed=new[]{s.Ready,s.Web,s.Api,s.Proxy}.Any(x=>x!=null);
        cards.Put(Metric("pulse",L("HTTP probes","HTTP 检查"),probed?hits.ToString():"—","/ 4",L("Successful responses","成功响应"),Normal),0,2);
        cards.Put(Metric("db",L("Database waits","数据库等待"),s.Locks==null?"—":$"{s.Locks+s.Wal}","",
            config.DatabaseProbe?L("Locks and WAL sync","锁与 WAL 同步等待"):L("Optional probe off","未启用可选检查"),Purple),0,4);
        cards.Put(Metric("monitor",L("Local daemons","本机执行端"),s.Agents>0?s.Online.ToString():"—",s.Agents>0?"/ "+s.Agents:"",
            agents&&s.Agents>0?$"{s.Active} "+L(s.Active==1?"active task":"active tasks","项任务执行中"):agents?L("Unknown","未知"):L("No profiles selected","未配置执行端"),Blue),0,6);
        pane.Put(cards,1);
        var panels=GridOf("*","55* 17 45*");pane.Put(panels,3);
        var left=GridOf("56 1 *","*");
        left.Put(Txt(L("Service checks","服务检查"),17,Ink,true));left.Put(Box(null,LineColor,0),1);
        var rows=new UniformGrid{Columns=1,Rows=6};
        void Line(string icon,string name,string note,bool? ok){
            var line=GridOf("*","30 * 116 a");
            var glyph=UI.Icon(icon,18);glyph.HorizontalAlignment=HorizontalAlignment.Left;line.Put(glyph);
            line.Put(Txt(name,14,Ink,true),0,1);line.Put(Txt(note,13,Slate),0,2);
            line.Put(UI.Tag(ok==null?L("Unknown","未知"):ok==true?L("Pass","正常"):L("Check","检查"),ok==null?Muted:ok==true?Normal:Warn),0,3);
            rows.Children.Add(new Border{Child=line,BorderBrush=B("#ECF0F5"),BorderThickness=M(0,0,0,rows.Children.Count<5?1:0)});
        }
        void Http(string icon,string name,int? code)=>Line(icon,name,code>0?"HTTP "+code:code==0?L("No reply","无响应"):
            code==-1?L("Timeout","超时"):"—",code==null?null:code==200);
        Http("pulse",L("Backend readiness","后端就绪"),s.Ready);
        Http("terminal",L("Backend API","后端 API"),s.Api);
        Http("globe",L("Frontend","前端服务"),s.Web);
        Http("network",L("API via frontend","前端代理"),s.Proxy);
        Line("db","PostgreSQL",s.Database.ToString(),known?s.Database==State.Running:null);
        Line("queue",L("Reports pending","待上报结果"),s.Agents==0?"—":s.Pending.ToString(),s.Agents==0?null:s.Pending==0);
        left.Put(rows,2);
        panels.Put(Box(left,White,14,M(21,0,21,5),LineColor));
        var right=GridOf("56 1 *","*");
        var top=GridOf("*","* a");top.Put(Txt(L("Recent checks","最近巡检"),17,Ink,true));
        top.Put(Btn(Row(Txt(L("View history","全部记录"),13,Accent,true),UI.Icon("next",15,Accent)),()=>Open(1),L("View history","全部记录")),0,1);
        right.Put(top);right.Put(Box(null,LineColor,0),1);
        var list=new UniformGrid{Columns=1,Rows=5,Margin=M(0,6,0,7)};
        foreach(var e in history.Take(5))list.Children.Add(EventButton(e,false));
        right.Put(history.Count==0?Txt(L("No scheduled checks yet.","暂无定时记录。"),14,Hint):list,2);
        panels.Put(Box(right,White,14,M(18,0,18,5),LineColor),0,2);
        return pane;
    }
    private Button EventButton(Observation row,bool detail) {
        bool on=detail&&selected==row;
        var r=GridOf("*","21 * a");
        var dot=Dot(ToneOf(row.Status),8);dot.HorizontalAlignment=HorizontalAlignment.Left;r.Put(dot);
        r.Put(Col(Txt(TitleOf(row.Status),14,Ink,true),Txt(Sub(row),12,Hint,false,M(0,4))),0,1);
        var at=Txt(Time(row.At),12,Hint);at.FontFamily=new FontFamily("Consolas");r.Put(at,0,2);
        var b=Btn(r,()=>{selected=row;Open(1);},TitleOf(row.Status)+" "+Time(row.At),on?Soft:White,on?"#ADDAD2":White,M(8,6,8,6));
        b.HorizontalContentAlignment=HorizontalAlignment.Stretch;b.VerticalAlignment=VerticalAlignment.Stretch;
        if(detail)b.Margin=M(0,1,6,1);
        if(on)b.Loaded+=(_,_)=>b.BringIntoView();
        return b;
    }
    private TextBox ReadText(string text) {
        var box=new TextBox{Text=text,IsReadOnly=true,TextWrapping=TextWrapping.Wrap,BorderThickness=new(0),
            VerticalScrollBarVisibility=ScrollBarVisibility.Auto,Background=B(Pale),Padding=new(14),Foreground=B(Ink),
            FontFamily=new FontFamily("Consolas, Microsoft YaHei UI"),FontSize=14,IsUndoEnabled=false};
        TextBlock.SetLineHeight(box,22);return box;
    }
    private FrameworkElement HistoryPage() {
        var pane=GridOf("80 *","42* 16 58*");
        var header=GridOf("*","* a");
        header.Put(Txt(L("Recorded checks","巡检记录"),22,Ink,true));
        header.Put(Cmd("events",alertsOnly?L("Show all","显示全部"):L("Only alerts","仅异常"),
            ()=>{alertsOnly=!alertsOnly;selected=null;Render();}),0,1);
        pane.Put(header,0,0,3);
        var list=new StackPanel();
        var entries=history.Where(e=>!alertsOnly||e.Status!=Result.Healthy).ToList();
        if(selected==null||!entries.Contains(selected))selected=entries.FirstOrDefault();
        foreach(var item in entries)list.Children.Add(EventButton(item,true));
        if(entries.Count==0)list.Children.Add(Txt(L("No matching records.","没有符合条件的记录。"),14,Hint));
        pane.Put(Box(new ScrollViewer{VerticalScrollBarVisibility=ScrollBarVisibility.Auto,Content=list},White,14,new Thickness(13),LineColor),1);
        var detail=GridOf("a * a","*");
        if(selected!=null){
            detail.Put(Txt(TitleOf(selected.Status)+"   ·   "+Time(selected.At),17,Ink,true,M(0,0,0,13)));
            detail.Put(ReadText(Codec.Print(selected,true)),1);
            var open=Cmd("report",L("Prepare issue draft","生成问题草稿"),()=>Open(2),true);
            open.Margin=M(0,15);open.HorizontalAlignment=HorizontalAlignment.Right;detail.Put(open,2);
        }
        pane.Put(Box(detail,White,14,new Thickness(20),LineColor),1,2);return pane;
    }
    private FrameworkElement Draft() {
        var pane=GridOf("82 *","*");
        var data=selected??current;
        pane.Put(Txt(L("Issue draft","问题草稿"),23,Ink,true));
        if(data==null)return pane;
        var text=Reports.Draft(data);
        var g=GridOf("a * a","*");
        var tip=Txt(L("Local preview. Review the evidence and add reproduction steps before sharing. Nothing is uploaded.",
            "本机预览。分享前请核对证据并补充复现过程。程序不会上传内容。"),14,Slate,false,M(0,0,0,18));
        tip.TextWrapping=TextWrapping.Wrap;g.Put(tip);
        g.Put(ReadText(text),1);
        var actions=GridOf("*","* a a");actions.Margin=M(0,18);
        var choose=Cmd("events",L("Choose another check","选择其他巡检记录"),()=>Open(1));
        choose.HorizontalAlignment=HorizontalAlignment.Left;actions.Put(choose);
        var copy=Cmd("copy",L("Copy","复制"),()=>{
            try{Clipboard.SetText(text);message.Text=L("Copied","已复制");}catch{message.Text=L("Clipboard unavailable","剪贴板不可用");}
        },true);
        copy.Margin=M(10);
        actions.Put(Cmd("save",L("Save Markdown","保存草稿"),()=>{
            var file=new Microsoft.Win32.SaveFileDialog{FileName="watcher-"+data.At.UtcDateTime.ToString("yyyyMMdd-HHmmss")+".md",Filter="Markdown|*.md"};
            if(file.ShowDialog(this)==true)try{File.WriteAllText(file.FileName,text);message.Text=L("Saved","已保存");}catch{message.Text=L("Could not save","保存失败");}
        }),0,1);actions.Put(copy,0,2);g.Put(actions,2);
        pane.Put(Box(g,White,14,new Thickness(22),LineColor),1);return pane;
    }
}
