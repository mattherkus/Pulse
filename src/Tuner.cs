using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Win32;

namespace Pulse;

internal record TuningCopy(string Id,DateTime Time,Source Source,string Path,byte[] Before,string After,Change[] Changes,string Title);
internal sealed class Tuner(string store,Func<Source,string?> locate,Func<Source,bool>? running=null)
{
    internal static bool Running(Source s) {
        string? prefix=GameSettings.Game(s) switch {0=>"dota2",1=>"Fortnite",2=>"cs2",_=>null};
        if(prefix==null) return false;
        bool found=false;
        foreach(var p in Process.GetProcesses()) using(p) {
            try {if(p.ProcessName.StartsWith(prefix,StringComparison.OrdinalIgnoreCase)) found=true;}
            catch(InvalidOperationException) {}
        }
        return found;
    }
    void Closed(Source s) {
        if((running??Running)(s)) throw new IOException(GameSettings.Title(s)+" запущена. Изменения не внесены.");
    }
    string PathFor(string id) {
        if(!Guid.TryParseExact(id,"N",out _)) throw new IOException("Недопустимый номер копии.");
        return Path.Combine(store,id+".tune");
    }
    TuningCopy Load(string id) {
        var path=PathFor(id);
        Disk.Chain(path,false);
        var bytes=ProtectedData.Unprotect(File.ReadAllBytes(path),null,DataProtectionScope.CurrentUser);
        var copy=JsonSerializer.Deserialize<TuningCopy>(bytes);
        if(copy==null || copy.Id!=id || !Enum.IsDefined(copy.Source)) throw new InvalidDataException("Копия повреждена.");
        return copy;
    }
    internal List<(string id,DateTime time,string title)> List(out int errors) {
        errors=0;
        var entries=new List<(string id,DateTime time,string title)>();
        if(!Directory.Exists(store)) return entries;
        Disk.Chain(store,false);
        foreach(var file in Directory.EnumerateFiles(store,"*.tune")) {
            try {var c=Load(Path.GetFileNameWithoutExtension(file));entries.Add((c.Id,c.Time,c.Title));}
            catch {errors++;}
        }
        return entries.OrderByDescending(x=>x.time).ToList();
    }
    void Save(TuningCopy copy) {
        var json=JsonSerializer.SerializeToUtf8Bytes(copy);
        var data=ProtectedData.Protect(json,null,DataProtectionScope.CurrentUser);
        Disk.Atomic(PathFor(copy.Id),data);
        if(!json.SequenceEqual(JsonSerializer.SerializeToUtf8Bytes(Load(copy.Id))))
            throw new IOException("Проверка резервной копии не пройдена.");
    }
    static (string path,string key) UserKey(Source s)=>s switch {
        Source.GameMode=>(@"Software\Microsoft\GameBar","AutoGameModeEnabled"),
        Source.Recording=>(@"Software\Microsoft\Windows\CurrentVersion\GameDVR","HistoricalCaptureEnabled"),
        _=>throw new IOException("Неизвестный параметр Windows.")
    };
    static string? ReadWindows(Source source) {
        if(source==Source.Power) return Hardware.Scheme();
        var (path,key)=UserKey(source);
        using var reg=Registry.CurrentUser.OpenSubKey(path);
        return reg?.GetValue(key) is int v && v is 0 or 1 ? v.ToString():null;
    }
    static void SetWindows(Source s,string expected,string next) {
        if(ReadWindows(s)!=expected) throw new IOException("Значение Windows изменилось. Обновите диагностику.");
        if(s==Source.Power) Hardware.Switch(next);
        else {
            var (path,key)=UserKey(s);
            using var reg=Registry.CurrentUser.OpenSubKey(path,true)??throw new IOException("Параметр недоступен.");
            if(next is not ("1" or "0") || reg.GetValueKind(key)!=RegistryValueKind.DWord)
                throw new IOException("Недопустимый формат параметра.");
            reg.SetValue(key,int.Parse(next),RegistryValueKind.DWord);
        }
        if(ReadWindows(s)!=next) throw new IOException("Windows не подтвердила запись. Проверьте копии.");
    }
    void WriteFile(Source s,string path,byte[] before,byte[] next) {
        if(!Disk.CI.Equals(locate(s),path)) throw new IOException("Изменился профиль игры.");
        Disk.Chain(path,false);
        Disk.RequireOrdinaryStreams(path);
        Closed(s);
        if(!GameSettings.ReadFile(path).SequenceEqual(before)) throw new IOException("Обнаружена параллельная запись. Изменения отменены.");
        Disk.Atomic(path,next,true);
        if(!GameSettings.ReadFile(path).SequenceEqual(next)) throw new IOException("Файл перезаписан. Проверьте копии.");
    }
    internal TuningCopy Apply(Diagnosis diagnosis,Advice[] group) {
        Source s=group.First().Source;
        if(!group.All(a=>a.Source==s)) throw new InvalidDataException("Несовместимые настройки.");
        var edits=group.SelectMany(x=>x.Changes).ToArray();
        string title=GameSettings.Title(s)+"  ·  "+string.Join(", ",group.Select(a=>a.Title));
        string id=Guid.NewGuid().ToString("N");
        if(GameSettings.Game(s)<0) {
            var change=edits.Single();
            if(ReadWindows(s)!=change.Before) throw new IOException("Настройки Windows изменились.");
            var regCopy=new TuningCopy(id,DateTime.UtcNow,s,"",[],change.After,edits,title);
            Save(regCopy);SetWindows(s,change.Before,change.After);
            return regCopy;
        }
        Closed(s);
        var file=diagnosis.Files[s];
        if(!Disk.CI.Equals(locate(s),file.Path)) throw new IOException("Активный профиль изменился.");
        var bytes=GameSettings.ReadFile(file.Path);
        // After a game exits it may have saved unrelated settings. Check the actual edited keys again.
        var next=GameSettings.Parse(s,bytes,edits,out _);
        if(bytes.SequenceEqual(next)) throw new IOException("Нет изменений.");
        var copy=new TuningCopy(id,DateTime.UtcNow,s,file.Path,bytes,Vault.Hash(next),edits,title);
        Save(copy);
        WriteFile(s,file.Path,bytes,next);
        return copy;
    }
    internal void Undo(string id) {
        var copy=Load(id);
        var s=copy.Source;
        if(GameSettings.Game(s)<0) {
            var c=copy.Changes.Single();
            SetWindows(s,c.After,c.Before);
        } else {
            Closed(s);
            if(!Disk.CI.Equals(locate(s),copy.Path)) throw new IOException("Нужен исходный профиль игры.");
            var bytes=GameSettings.ReadFile(copy.Path);
            var inverse=copy.Changes.Select(x=>new Change(x.Key,x.After,x.Before)).ToArray();
            var restored=Vault.Hash(bytes)==copy.After?copy.Before:GameSettings.Parse(s,bytes,inverse,out _);
            WriteFile(s,copy.Path,bytes,restored);
        }
        var file=PathFor(id);
        File.Move(file,file+".restored");
    }
}
