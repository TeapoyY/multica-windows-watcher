using System.Text;
using System.Text.Json;

namespace Watcher;

public sealed class Store {
    public string Root { get; }
    public string Instance { get; }
    public string SettingsPath => Path.Combine(Root,"settings.json");
    public string HistoryPath => Path.Combine(Root,"history.jsonl");
    public string BindingPath => Path.Combine(Root,"binding.json");
    public string LastPath => Path.Combine(Root,"latest.json");
    public string AttemptPath => Path.Combine(Root,"attempt.json");
    public string ScopePath => Path.Combine(Root,"scope.json");
    public string TaskName => "MulticaWindowsWatcher-"+Instance;
    public Store(string instance="default",string? parent=null) {
        if(!Settings.Name(instance))throw new ArgumentException("Invalid instance.");
        Instance=instance;
        Root=Path.Combine(parent??Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "MulticaWindowsWatcher","instances"),instance);
    }
    public FileStream Lock() {
        Directory.CreateDirectory(Root);
        return new FileStream(Path.Combine(Root,"watcher.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
    }
    public static T? Read<T>(string path) {
        if(!File.Exists(path))return default;
        using var fs=File.Open(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
        if(fs.Length>131072)throw new JsonException();
        return JsonSerializer.Deserialize<T>(fs,Codec.Format)??throw new JsonException();
    }
    public static void Write<T>(string path,T value) {
        var temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try {
            using(var fs=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)) {
                JsonSerializer.Serialize(fs,value,new JsonSerializerOptions(Codec.Format){WriteIndented=true});
                fs.Flush(true);
            }
            File.Move(temp,path,true);
        } finally {if(File.Exists(temp))File.Delete(temp);}
    }
    public Settings Load() {
        var cfg=Read<Settings>(SettingsPath);
        if(cfg is null)throw new FileNotFoundException();
        if(!cfg.Valid())throw new JsonException();
        return cfg;
    }
    public void Record(Observation row) {
        Write(LastPath,row);
        if(row.Status==Result.InProgress)return;
        if(File.Exists(HistoryPath) && new FileInfo(HistoryPath).Length>=2*1024*1024)
            File.Move(HistoryPath,HistoryPath+".1",true);
        File.AppendAllText(HistoryPath,Codec.Print(row)+"\n",new UTF8Encoding(false));
    }
    public List<Observation> History(int limit=150) {
        var q=new Queue<Observation>();
        foreach(var path in new[]{HistoryPath+".1",HistoryPath}) {
            if(!File.Exists(path))continue;
            using var fs=File.Open(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
            if(fs.Length>4*1024*1024)continue;
            using var sr=new StreamReader(fs);
            while(sr.ReadLine() is string line) {
                try {
                    if(JsonSerializer.Deserialize<Observation>(line,Codec.Format) is
                        {Before:not null,Current:not null,Plan:not null} entry){
                        q.Enqueue(entry);if(q.Count>limit)q.Dequeue();
                    }
                }catch(JsonException){ }
            }
        }
        return q.Reverse().ToList();
    }
}
