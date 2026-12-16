global using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace Pulse;

internal record Folder(string Path, long Bytes, int Files, DateTime Last, string Reason,
                       string Stamp, int Days, bool Ignored = false)
{
    internal string Name => System.IO.Path.GetFileName(Path);
    internal bool Old => Last <= DateTime.UtcNow.AddDays(-Days);
    internal bool Eligible => !Ignored && Reason == "" && Stamp.Length!=0 && Old;
    internal string Status => Ignored ? "Исключена" : Reason != "" ? (Last==DateTime.MinValue?"Защищена":"Обзор") : Old ? "На проверку" : "Активна";
}

internal static class Disk
{
    internal static readonly string Home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    internal static readonly string Local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    internal static readonly string Data = Path.Combine(Local,"PulseDesk");
    internal static readonly StringComparer CI = StringComparer.OrdinalIgnoreCase;
    internal const string Holding = ".Pulse-Quarantine";
    internal static readonly string Downloads = DownloadsPath();
    internal static string DownloadsPath()
    {
        try {
            var path = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Explorer\User Shell Folders",
                "{374DE290-123F-4565-9164-39C4925E467B}", null) as string;
            if (path != null && Directory.Exists(path)) return path;
        } catch { }
        return Path.Combine(Home,"Downloads");
    }
    internal static readonly string[] Libraries = [Downloads, .. new[]{
        Environment.SpecialFolder.DesktopDirectory, Environment.SpecialFolder.MyDocuments,
        Environment.SpecialFolder.MyMusic, Environment.SpecialFolder.MyPictures, Environment.SpecialFolder.MyVideos
    }.Select(Environment.GetFolderPath).Where(Directory.Exists)];
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode)]
    static extern uint QueryDosDevice(string device,StringBuilder target,int length);
    internal static bool DirectDrive(string path)
    {
        var buffer=new StringBuilder(2048);
        return QueryDosDevice(path[..2],buffer,buffer.Capacity)!=0 &&
            buffer.ToString().StartsWith(@"\Device\HarddiskVolume",StringComparison.OrdinalIgnoreCase);
    }
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
    struct StreamData {
        internal long Length;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=296)] internal string Name;
    }
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern IntPtr FindFirstStreamW(string file,int level,out StreamData data,int flags);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern bool FindNextStreamW(IntPtr handle,out StreamData data);
    [DllImport("kernel32.dll")]
    static extern bool FindClose(IntPtr handle);
    internal static void RequireOrdinaryStreams(string path)
    {
        var handle=FindFirstStreamW(path,0,out var info,0);
        if(handle==new IntPtr(-1)) {
            if(Marshal.GetLastWin32Error()==38) return; // ERROR_HANDLE_EOF on directories
            throw new IOException("Не удалось проверить потоки данных NTFS.");
        }
        try {
            do {
                if(!CI.Equals(info.Name,"::$DATA") && !CI.Equals(info.Name,":Zone.Identifier:$DATA"))
                    throw new IOException("Обнаружен дополнительный поток данных NTFS. Перенос заблокирован.");
            } while(FindNextStreamW(handle,out info));
            if(Marshal.GetLastWin32Error()!=38) throw new IOException("Неполная проверка потоков NTFS.");
        } finally { FindClose(handle); }
    }
    static readonly HashSet<string> Reserved = new(
        ("Windows|Windows.old|WinNT|Program Files|Program Files (x86)|ProgramData|PerfLogs|System Volume Information|"+
        "Recovery|Boot|EFI|MSOCache|Config.Msi|Documents and Settings|System32|SysWOW64|WinSxS|AppData|All Users|Default User|"+
        "OneDrive|Dropbox|Google Drive|iCloudDrive|Яндекс.Диск|YandexDisk|WindowsApps|WpSystem|XboxGames|WUDownloadCache|"+
        "Steam|SteamLibrary|steamapps|Epic Games|Epic Games Launcher|Fortnite|Riot Games|Windows Kits|Microsoft|Drivers|"+
        "Saved Games|My Games|Packages|node_modules|venv|PulseDesk|Program Files (Arm)|WindowsImageBackup|OneDriveTemp").Split('|'),CI);
    static readonly HashSet<string> Binary = new(
        ".sys|.dll|.exe|.msi|.ocx|.drv|.efi|.vhd|.vhdx|.bat|.cmd|.ps1|.com|.scr|.lnk|.url|.vbs|.hta|.reg|.sln|.slnx|.csproj|.vcxproj|.git".Split('|'), CI);
    internal static bool Below(string path,string parent) =>
        path.StartsWith(parent.TrimEnd('\\') + "\\",StringComparison.OrdinalIgnoreCase);
    internal static bool Within(string path,string parent) => CI.Equals(path,parent) || Below(path,parent);
    internal static string Clean(string path)
    {
        if (path.Length < 3 || !char.IsAsciiLetter(path[0]) || path[1..3] != ":\\" || path[2..].Contains(':')
            || path.Contains('/') || path.Contains('~') || path.Any(c => c is >= '\u202A' and <= '\u202E' or >= '\u2066' and <= '\u2069'))
            throw new IOException("Нужен обычный путь локального диска без псевдонимов.");
        string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if (!CI.Equals(full,Path.TrimEndingDirectorySeparator(path)) || full.Split('\\').Any(s=>s.EndsWith(' ') || s.EndsWith('.')))
            throw new IOException("Неоднозначный путь.");
        return full;
    }
    internal static void Plain(FileAttributes attr,bool strict = true)
    {
        var mask = FileAttributes.ReparsePoint | FileAttributes.Offline | FileAttributes.Device;
        if(strict) mask |= FileAttributes.System | FileAttributes.Hidden | FileAttributes.Encrypted;
        if ((attr & mask) != 0) throw new IOException("Ссылка, скрытый, системный, облачный или зашифрованный объект.");
    }
    internal static void Chain(string path,bool strict = true)
    {
        var current = Clean(path);
        while (current.Length > 3) {
            Plain(File.GetAttributes(current),strict);
            current = Path.GetDirectoryName(current)!;
        }
    }
    internal static void CheckName(string name)
    {
        if (name.StartsWith('.') || name.StartsWith('$') || name.StartsWith("OneDrive",StringComparison.OrdinalIgnoreCase)
            || Reserved.Contains(name) || Binary.Contains(Path.GetExtension(name)))
            throw new IOException("Служебное имя, проект или программный файл.");
    }
    internal static void CreateSafe(string path)
    {
        var full=Clean(path);
        if (!Directory.Exists(full)) {
            if (full.Length <= 3) throw new IOException("Диск недоступен.");
            CreateSafe(Path.GetDirectoryName(full)!);
            Directory.CreateDirectory(full);
        }
        Chain(full,false);
    }
    internal static void Atomic(string dest,byte[] bytes,bool replace=false)
    {
        CreateSafe(Path.GetDirectoryName(dest)!);
        string tmp=dest+"."+Guid.NewGuid().ToString("N")+".tmp";
        using(var stream=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None)) {
            stream.Write(bytes); stream.Flush(true);
        }
        File.Move(tmp,dest,replace);
    }
}

internal sealed partial class Scanner(string[]? allowed = null)
{
    readonly string[] libraries=allowed ?? Disk.Libraries;
    internal string Root(string path)
    {
        string p=Disk.Clean(path);
        var drive=new DriveInfo(p[..3]);
        if(p.Length<=3 || drive.DriveType!=DriveType.Fixed || drive.DriveFormat!="NTFS" || !Disk.DirectDrive(p))
            throw new IOException("Выберите отдельную папку на локальном диске NTFS.");
        Disk.Chain(p);
        foreach(var name in p[3..].Split('\\')) Disk.CheckName(name);
        string windows=Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        string users=Path.GetDirectoryName(Disk.Home)!;
        if (Disk.Within(p,windows) || (Disk.Within(p,users) && !Disk.Below(p,Disk.Home)) ||
            Disk.Within(p,Disk.Data))
            throw new IOException("Это защищённая область. Выберите папку с личными данными.");
        return p;
    }
    internal bool Writable(string root) => libraries.Any(p=>p.Length>3 && Disk.Within(root,p))
        || (!Disk.CI.Equals(Path.GetPathRoot(root),Path.GetPathRoot(Environment.SystemDirectory))
            && !Disk.Within(root,Path.GetDirectoryName(Disk.Home)!));
    internal void Target(string path)
    {
        var root=Root(Path.GetDirectoryName(Disk.Clean(path))!);
        Disk.CheckName(Path.GetFileName(path));
        if (!Writable(root) || Disk.Libraries.Any(p=>Disk.Within(p,path)) ||
            Disk.Within(AppContext.BaseDirectory.TrimEnd('\\'),path) || Disk.Within(Disk.Data,path))
            throw new IOException("Только просмотр. Перенос разрешён внутри личных библиотек или папок на другом диске данных.");
    }
    internal List<Folder> Scan(string root,int days,HashSet<string> ignored,CancellationToken cancel,IProgress<string>? progress=null)
    {
        root=Root(root);
        var result=new List<Folder>();
        foreach(string path in Directory.EnumerateDirectories(root)) {
            cancel.ThrowIfCancellationRequested();
            if(Disk.CI.Equals(Path.GetFileName(path),Disk.Holding)) continue;
            progress?.Report(Path.GetFileName(path));
            if (ignored.Contains(path)) result.Add(new(path,0,0,DateTime.MinValue,"","",days,true));
            else if(ignored.Any(x=>Disk.Below(path,x)||Disk.Below(x,path)))
                result.Add(new(path,0,0,DateTime.MinValue,"Пересечение с исключённой папкой.","",days));
            else result.Add(Inspect(path,days,cancel));
        }
        return result.OrderByDescending(f=>f.Eligible).ThenByDescending(f=>f.Bytes).ThenBy(f=>f.Name).ToList();
    }
    internal Folder Inspect(string path,int days,CancellationToken cancel, bool held=false, Action<FileSystemInfo>? visit=null)
    {
        long size=0;
        int files=0, count=0;
        DateTime last=DateTime.MinValue;
        string why="";
        using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        try {
            if(!held) {
                Root(path);
                try { Target(path); } catch(IOException ex) { why=ex.Message; }
            }
            Disk.Chain(path);
            var queue=new Stack<FileSystemInfo>();
            queue.Push(new DirectoryInfo(path));
            while(queue.TryPop(out var entry)) {
                cancel.ThrowIfCancellationRequested();
                if(++count>200000) throw new IOException("Более 200 000 объектов. Выберите папку глубже.");
                Disk.Plain(entry.Attributes);
                Disk.Clean(entry.FullName);
                if (count!=1) Disk.CheckName(entry.Name);
                var time=entry.LastWriteTimeUtc;
                if(entry.CreationTimeUtc>time) time=entry.CreationTimeUtc;
                long length=0;
                if (entry is FileInfo file) {
                    if(file.LastAccessTimeUtc>time) time=file.LastAccessTimeUtc;
                    size=checked(size+(length=file.Length)); files++;
                }
                if(time>last) last=time;
                var relative=Path.GetRelativePath(path,entry.FullName);
                hash.AppendData(Encoding.UTF8.GetBytes($"{relative}\0{length}|{entry.CreationTimeUtc.Ticks}|{entry.LastWriteTimeUtc.Ticks}|{(int)entry.Attributes}\n"));
                visit?.Invoke(entry);
                if (entry is DirectoryInfo dir)
                    foreach(var child in dir.EnumerateFileSystemInfos().OrderBy(x=>x.Name,StringComparer.Ordinal))
                        queue.Push(child);
            }
            return new(path,size,files,last,why,Convert.ToHexString(hash.GetHashAndReset()),days);
        } catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or ArgumentException or System.Security.SecurityException) {
            return new(path,0,0,DateTime.MinValue,"Неполный обход. "+ex.Message,"",days);
        }
    }
}
