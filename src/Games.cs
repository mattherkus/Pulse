using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.VisualBasic.FileIO;
using Microsoft.Win32;

namespace Pulse;

internal static class Games
{
    internal static readonly string Fort=Path.Combine(Disk.Local,@"FortniteGame\Saved\Config\WindowsClient\GameUserSettings.ini");
    internal static readonly string Steam=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),"Steam","steam.exe");
    internal static readonly int[] Limits=[60,75,90,100,120,138,141,144,160,162,165,180,200,237,240,300,360,400,480,500];
    internal static void RequireClosed()
    {
        if (Process.GetProcesses().Any(p=>{using(p) {try {return p.ProcessName.StartsWith("Fortnite",StringComparison.OrdinalIgnoreCase);}catch{return false;}}}))
            throw new IOException("Сначала закройте Fortnite.");
    }
    internal static string Options(int game,int fps,int mode,bool extra,(int w,int h) size=default)
    {
        if(!Limits.Contains(fps)) throw new ArgumentOutOfRangeException(nameof(fps));
        string prefix=game!=1 && size!=default ? $"-fullscreen -w {size.w} -h {size.h} ":"";
        return prefix+(game switch {
            0 => (mode switch {1=>"-dx11 ",2=>"-vulkan ",_=>""})+$"+fps_max {fps}"+(extra?" +ui_fps_max 60":""),
            1 => "-d3d12 -FeatureLevelEs31",
            2 => $"+fps_max {fps}"+(extra?" +cl_hud_telemetry_frametime_show 2":""),
            _ => throw new ArgumentOutOfRangeException(nameof(game))
        });
    }
    internal static void Launch(int game,int fps,int mode,bool extra,(int w,int h) size)
    {
        if(game is not (0 or 2) || !File.Exists(Steam)) throw new IOException("Steam не найден в стандартной папке. Скопируйте параметры в свойства игры.");
        Disk.Chain(Steam,false);
        string name=game==0?"dota2":"cs2";
        if(Process.GetProcessesByName(name).Length>0) throw new IOException("Сначала закройте игру.");
        var start=new ProcessStartInfo(Steam){UseShellExecute=false,WorkingDirectory=Path.GetDirectoryName(Steam)!};
        start.ArgumentList.Add("-applaunch");
        start.ArgumentList.Add(game==0?"570":"730");
        if(size!=default && !Resolutions().Contains(size)) throw new IOException("Режим экрана больше недоступен.");
        foreach(var arg in Options(game,fps,mode,extra,size).Split(' ')) start.ArgumentList.Add(arg);
        Process.Start(start);
    }
    internal static (byte[] bytes,string diff) Patch(byte[] bytes,int fps,bool effects)
    {
        if(!Limits.Contains(fps)) throw new ArgumentOutOfRangeException(nameof(fps));
        const string video="[/Script/FortniteGame.FortGameUserSettings]";
        var values=new Dictionary<string,string>(Disk.CI) { [video+"FrameRateLimit"]=fps+".000000" };
        if(effects) {
            values[video+"bMotionBlur"]="False";
            foreach(var k in new[]{"Shadow","PostProcess","Effects"})
                values["[ScalabilityGroups]sg."+k+"Quality"]="0";
        }
        var utf=new UTF8Encoding(false,true);
        string section="";
        var diff=new List<string>();
        var seen=new HashSet<string>(Disk.CI);
        string text=utf.GetString(bytes);
        if(text.Contains('\0')) throw new InvalidDataException("Ожидается INI в UTF-8.");
        string result=Regex.Replace(text,@"[^\r\n]+",m=>{
            string line=m.Value;
            string trimmed=line.TrimStart('\uFEFF').Trim();
            if(trimmed.StartsWith('[')) section=trimmed;
            int split=line.IndexOf('=');
            if(split<1) return line;
            string key=line[..split].Trim(), name=section+key;
            if(!values.TryGetValue(name,out var val)) return line;
            if(!seen.Add(name)) throw new InvalidDataException("Повтор параметра "+key);
            string old=line[(split+1)..].Trim();
            if(old==val) return line;
            if(!Regex.IsMatch(old,@"^(?:[0-9]+(?:\.[0-9]+)?|True|False)$",RegexOptions.IgnoreCase))
                throw new InvalidDataException("Неизвестный формат "+key);
            diff.Add($"{key}    {old}  →  {val}");
            return line[..(split+1)]+val;
        });
        if(!seen.Contains(video+"FrameRateLimit")) throw new InvalidDataException("Строка FrameRateLimit не найдена. Изменения отменены.");
        foreach(var key in values.Keys.Except(seen,Disk.CI)) diff.Add("Пропущено  ·  "+key.Split(']')[1]);
        return (utf.GetBytes(result),string.Join("\n",diff));
    }

    internal static byte[] Undo(byte[] original,byte[] applied,byte[] current)
    {
        var utf=new UTF8Encoding(false,true);
        string[] Split(byte[] data)=>Regex.Split(utf.GetString(data),@"(\r\n|\n|\r)");
        string? Identify(string line,ref string section) {
            string clean=line.TrimStart('\uFEFF').Trim();
            if(clean.StartsWith('[')) section=clean;
            int i=line.IndexOf('=');
            return i<1 ? null : section+line[..i].Trim();
        }
        var before=Split(original);
        var after=Split(applied);
        var now=Split(current);
        if(before.Length!=after.Length) throw new InvalidDataException("Формат копии изменился.");
        var edits=new Dictionary<string,(string old,string applied)>(Disk.CI);
        string section="";
        for(int i=0;i<before.Length;i+=2) {
            var key=Identify(before[i],ref section);
            if(key!=null && before[i]!=after[i]) edits.Add(key,(before[i],after[i]));
        }
        var seen=new HashSet<string>(Disk.CI);
        section="";
        for(int i=0;i<now.Length;i+=2) {
            var key=Identify(now[i],ref section);
            if(key==null || !edits.TryGetValue(key,out var edit)) continue;
            if(!seen.Add(key) || now[i]!=edit.applied)
                throw new IOException("Игра изменила один из параметров. Автоматический откат заблокирован.");
            now[i]=edit.old;
        }
        if(seen.Count!=edits.Count) throw new IOException("Не найдены параметры для отката.");
        return utf.GetBytes(string.Concat(now));
    }
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]
    static extern bool EnumDisplaySettings(string? device,int mode,[In,Out] byte[] dm);
    [DllImport("user32.dll",EntryPoint="ChangeDisplaySettingsW")]
    static extern int ChangeDisplaySettings(byte[] dm,uint flags);
    internal static void TestRefresh((int width,int height,int hz,int max) expected,int newHz) {
        var current=Display();
        if(current.width!=expected.width || current.height!=expected.height || current.hz!=expected.hz ||
           newHz<24 || newHz>current.max) throw new IOException("Режим экрана изменился. Обновите диагностику.");
        var dm=new byte[220];dm[68]=220;
        if(!EnumDisplaySettings(null,-1,dm)) throw new IOException("Экран недоступен.");
        BitConverter.GetBytes(0x00400000).CopyTo(dm,72); // DM_DISPLAYFREQUENCY
        BitConverter.GetBytes(newHz).CopyTo(dm,184);
        if(ChangeDisplaySettings(dm,2)!=0 || ChangeDisplaySettings(dm,0)!=0)
            throw new IOException("Драйвер отклонил временную смену частоты.");
    }
    internal static (int width,int height,int hz,int max) Display(HashSet<(int w,int h)>? sizes=null)
    {
        var dm=new byte[220];
        dm[68]=220;
        if(!EnumDisplaySettings(null,-1,dm)) return default;
        int Read(int offset)=>BitConverter.ToInt32(dm,offset);
        int width=Read(172),height=Read(176),hz=Read(184),max=hz;
        for(int i=0;i<10000 && EnumDisplaySettings(null,i,dm);i++) {
            int w=Read(172),h=Read(176);
            if(Read(168)!=32) continue;
            if(w==width && h==height) max=Math.Max(max,Read(184));
            if(w>=1024 && h>=720 && w<=width && w*height==h*width && Read(184)>=hz-1)
                sizes?.Add((w,h));
        }
        return (width,height,hz,max);
    }
    internal static List<(int w,int h)> Resolutions()
    {
        var sizes=new HashSet<(int w,int h)>();
        Display(sizes);
        return [default,..sizes.OrderByDescending(s=>s.w)];
    }
    internal static string Gpu()
    {
        try {
            using var key=Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}");
            if(key!=null) {
                var cards=new HashSet<string>();
                foreach(string id in key.GetSubKeyNames().Where(s=>s.Length==4 && s.All(char.IsDigit))) {
                    using var card=key.OpenSubKey(id);
                    if(card?.GetValue("DriverDesc") is string text) cards.Add(text);
                }
                return string.Join("  •  ",cards);
            }
        } catch { }
        return "";
    }
    internal static string Cpu()
    {
        try {return (Registry.GetValue(@"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\CentralProcessor\0","ProcessorNameString",null) as string)?.Trim() ?? $"{Environment.ProcessorCount} логич. процессоров";}
        catch {return $"{Environment.ProcessorCount} логич. процессоров";}
    }
}

internal record Sample(string FileName,string App,int Count,double Average,double Low,double P99,double Slow)
{
    internal static Sample Parse(string path)
    {
        using var csv=new TextFieldParser(path);
        csv.SetDelimiters(",");
        var header=csv.ReadFields() ?? throw new InvalidDataException("Пустой CSV.");
        int Col(string name) => Array.FindIndex(header,c=>Disk.CI.Equals(c,name));
        int frame=Col("MsBetweenPresents");
        if(frame<0) frame=Col("FrameTime");
        if(frame<0) throw new InvalidDataException("Нужен CSV PresentMon с MsBetweenPresents или FrameTime в мс.");
        int app=Col("Application"),pid=Col("ProcessID"),swap=Col("SwapChainAddress");
        var samples=new List<double>();
        string? identity=null;
        string application="";
        while(!csv.EndOfData) {
            var row=csv.ReadFields();
            if(row==null || row.Length!=header.Length) throw new InvalidDataException("Неполная строка CSV.");
            if(!double.TryParse(row[frame],NumberStyles.Float,CultureInfo.InvariantCulture,out double t) || !double.IsFinite(t) || t<=0) continue;
            application=app>=0?row[app]:"";
            var key=application+"|"+(pid>=0?row[pid]:"")+"|"+(swap>=0?row[swap]:"");
            identity??=key;
            if(identity!=key) throw new InvalidDataException("Для сравнения нужен захват одного процесса с одной цепочкой вывода.");
            samples.Add(t);
            if(samples.Count>2000000) throw new InvalidDataException("Слишком длинная запись.");
        }
        int n=samples.Count;
        if(n<100) throw new InvalidDataException("Нужно хотя бы 100 кадров.");
        samples.Sort();
        return new(Path.GetFileName(path),application,n,1000/samples.Average(),1000/samples.TakeLast((n+99)/100).Average(),
            samples[(int)Math.Ceiling(n*.99)-1],samples.Count(x=>x>33.3333)*100.0/n);
    }
}
