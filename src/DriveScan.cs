using System.Diagnostics;
namespace Pulse;

internal record DriveReport(List<Folder> Rows,long Bytes,long Files,int Skipped);

// The root of a volume is an enumeration boundary only. It never passes Root or Target.
internal sealed partial class Scanner
{
    internal static string Volume(string input)
    {
        string path=Disk.Clean(input);
        if(path.Length==3 && Disk.DirectDrive(path)) {
            var drive=new DriveInfo(path);
            if(drive.IsReady && drive.DriveType==DriveType.Fixed && drive.DriveFormat=="NTFS")
                return drive.RootDirectory.FullName;
        }
        throw new IOException("Выберите доступный локальный диск NTFS.");
    }

    static bool Skippable(Exception e) => e is IOException or UnauthorizedAccessException or
        ArgumentException or System.Security.SecurityException;

    internal static List<string> Volumes()
    {
        var result=new List<string>();
        foreach(var drive in DriveInfo.GetDrives()) {
            try {result.Add(Volume(drive.Name));} catch(Exception e) when(Skippable(e)) { }
        }
        return result;
    }

    internal DriveReport ScanDrive(string name,int days,HashSet<string> exclusions,
        CancellationToken token,IProgress<string>? progress=null)
    {
        var drive=Volume(name);
        return Survey(drive,days,exclusions,token,progress);
    }

    // Only descend into this user's profile. Library containers are split into their children.
    internal DriveReport Survey(string boundary,int days,HashSet<string> exclusions,
        CancellationToken token,IProgress<string>? progress=null)
    {
        boundary=Disk.Clean(boundary);
        Disk.Chain(boundary);
        var rows=new List<Folder>();
        long bytes=0,files=0;
        int skipped=0;
        var timer=Stopwatch.StartNew();
        var containers=new Queue<string>();
        var seen=new HashSet<string>(Disk.CI);
        var profiles=Path.GetDirectoryName(Disk.Home)!;
        bool dataDrive=!Disk.CI.Equals(Path.GetPathRoot(boundary),Path.GetPathRoot(Environment.SystemDirectory));
        containers.Enqueue(boundary);
        if(Disk.Below(Disk.Home,boundary)) containers.Enqueue(Disk.Home);
        void Report(string path) {
            if(timer.ElapsedMilliseconds<150) return;
            timer.Restart();
            progress?.Report($"Папок в списке {rows.Count:N0}   ·   Файлов {files:N0}\n{path}");
        }
        bool Ignored(string path) => exclusions.Any(x=>Disk.Within(path,x));
        void Count(FileInfo file) {
            Disk.Plain(file.Attributes);
            bytes+=file.Length; files++;
        }

        // A partial traversal can contribute to the disk overview, never to quarantine.
        Folder Measure(string path,string reason) {
            long length=0;
            int count=0;
            DateTime last=DateTime.MinValue;
            var dirs=new Stack<DirectoryInfo>();
            dirs.Push(new DirectoryInfo(path));
            while(dirs.TryPop(out var dir)) {
                token.ThrowIfCancellationRequested();
                Report(dir.FullName);
                try {
                    Disk.Chain(dir.FullName);
                    last=Latest(last,dir);
                    foreach(var child in dir.EnumerateFileSystemInfos()) {
                        token.ThrowIfCancellationRequested();
                        try {
                            Disk.Plain(child.Attributes);
                            if(child is DirectoryInfo sub) {
                                Disk.CheckName(sub.Name);
                                if(Ignored(sub.FullName)) {skipped++;continue;}
                                dirs.Push(sub);
                            } else if(child is FileInfo file) {
                                length+=file.Length;count++;
                                last=Latest(last,file);
                            }
                        } catch(Exception e) when(Skippable(e)) {skipped++;}
                    }
                } catch(Exception e) when(Skippable(e)) {skipped++;}
            }
            return new(path,length,count,last,reason,"",days);
        }

        while(containers.TryDequeue(out var container)) {
            token.ThrowIfCancellationRequested();
            if(!seen.Add(container)) continue;
            try {
                Disk.Chain(container);
                if(Ignored(container)) {skipped++;continue;}
                foreach(var entry in new DirectoryInfo(container).EnumerateFileSystemInfos()) {
                    token.ThrowIfCancellationRequested();
                    string path=entry.FullName;
                    Report(path);
                    try {
                        Disk.Plain(entry.Attributes);
                        if(entry is FileInfo file) {Count(file); continue;}
                        if(Disk.Within(path,profiles) && !Disk.Below(path,Disk.Home)) {skipped++;continue;}
                        if(Disk.Within(path,Disk.Data)) {skipped++;continue;}
                        Root(path);
                        if(Ignored(path)) {
                            skipped++;
                            rows.Add(new(path,0,0,DateTime.MinValue,"","",days,true));
                            continue;
                        }
                        if(libraries.Any(lib=>Disk.Within(lib,path)) || (dataDrive && container==boundary)) {
                            containers.Enqueue(path);
                            continue;
                        }
                        Folder row;
                        if(exclusions.Any(x=>Disk.Below(x,path))) {
                            row=Measure(path,"Внутри есть исключённые папки. Их данные пропущены.");
                        } else if(!Writable(container) || container.Length==3) {
                            row=Measure(path,"Только просмотр. Перенос из этой области диска запрещён.");
                        } else {
                            row=Inspect(path,days,token);
                            if(row.Stamp.Length==0) row=Measure(path,row.Reason);
                        }
                        rows.Add(row);
                        bytes+=row.Bytes;files+=row.Files;
                    } catch(Exception e) when(Skippable(e)) {skipped++;}
                }
            } catch(Exception e) when(Skippable(e) && !Disk.CI.Equals(container,boundary)) {skipped++;}
        }
        token.ThrowIfCancellationRequested();
        return new(rows.OrderByDescending(x=>x.Eligible).ThenByDescending(x=>x.Bytes).ThenBy(x=>x.Path).ToList(),
            bytes,files,skipped);
    }
    static DateTime Latest(DateTime last,FileSystemInfo info) {
        if(info.CreationTimeUtc>last) last=info.CreationTimeUtc;
        if(info.LastWriteTimeUtc>last) last=info.LastWriteTimeUtc;
        if(info is FileInfo && info.LastAccessTimeUtc>last) last=info.LastAccessTimeUtc;
        return last;
    }
}
