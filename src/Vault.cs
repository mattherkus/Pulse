using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.VisualBasic.FileIO;

namespace Pulse;

internal record Receipt(string Id, string Source, long Size, DateTime Created, string Digest, string Stamp,
    string Kind = "folder", string After = "", int Limit=0,bool Effects=false)
{
    internal string Held => Path.Combine(Path.GetDirectoryName(Source)!,Disk.Holding,Id);
    internal string Label => Kind=="folder" ? Path.GetFileName(Source) : "Fortnite  ·  GameUserSettings.ini";
}

internal sealed class Vault(Scanner scanner, string store, string fort)
{
    internal string Store => store;
    internal string CopyPath(Receipt r) => Path.Combine(store,r.Id+(r.Kind=="folder"?".zip":".ini"));
    string Index(string id) => Path.Combine(store,id+".pulse");
    internal static string Hash(Stream stream) => Convert.ToHexString(SHA256.HashData(stream));
    internal static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
    internal void Save(Receipt r) => Disk.Atomic(Index(r.Id), ProtectedData.Protect(
        JsonSerializer.SerializeToUtf8Bytes(r),null,DataProtectionScope.CurrentUser));
    Receipt Load(string id)
    {
        if (!Guid.TryParseExact(id,"N",out _)) throw new InvalidDataException("Неверный номер копии.");
        Disk.Chain(Index(id),false);
        var r=JsonSerializer.Deserialize<Receipt>(ProtectedData.Unprotect(File.ReadAllBytes(Index(id)),null,DataProtectionScope.CurrentUser));
        if(r==null || r.Id!=id || (r.Kind!="folder" && (r.Kind!="ini" || r.Source!=fort)))
            throw new InvalidDataException("Повреждена запись.");
        return r;
    }
    internal List<Receipt> List(out int broken)
    {
        var all=new List<Receipt>();
        broken=0;
        if(!Directory.Exists(store)) return all;
        Disk.Chain(store,false);
        foreach(var file in Directory.EnumerateFiles(store,"*.pulse")) {
            try { all.Add(Load(Path.GetFileNameWithoutExtension(file))); } catch { broken++; }
        }
        return all.OrderByDescending(x=>x.Created).ToList();
    }
    static void Match(Folder current, string stamp)
    {
        if(current.Reason!="" || string.IsNullOrEmpty(current.Stamp) || current.Stamp!=stamp)
            throw new IOException("Состав папки изменился или доступ ограничен. "+current.Reason);
    }
    static FileStream Open(string path)
    {
        Disk.Chain(path,false);
        return new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
    }
    FileStream Verified(Receipt r)
    {
        if (Load(r.Id)!=r) throw new IOException("Запись изменилась.");
        var file=Open(CopyPath(r));
        try {
            if(Hash(file)!=r.Digest) throw new InvalidDataException("Контрольная сумма SHA-256 не совпадает. Операция отменена.");
            file.Position=0;
            return file;
        } catch { file.Dispose(); throw; }
    }
    internal void Verify(Receipt r) { using var file=Verified(r); }
    internal void Export(Receipt r,string path)
    {
        using var source=Verified(r);
        string dest=Disk.Clean(path);
        if(!Disk.CI.Equals(Path.GetExtension(dest),Path.GetExtension(CopyPath(r))) || Disk.Within(dest,store))
            throw new IOException("Сохраните копию вне хранилища, оставив расширение без изменений.");
        Disk.Chain(Path.GetDirectoryName(dest)!,false);
        using var target=new FileStream(dest,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None);
        source.CopyTo(target);
        target.Flush(true);
        target.Position=0;
        if(Hash(target)!=r.Digest) throw new IOException("Содержимое экспортированной копии не прошло проверку.");
    }

    static string Key(string baseDir,FileSystemInfo e) =>
        Path.GetRelativePath(baseDir,e.FullName).Replace('\\','/') + (e is DirectoryInfo ? "/" : "");

    // Compare every decompressed entry with a fresh read of the source before moving it.
    void Compare(Receipt r,string path,bool held,CancellationToken cancel)
    {
        using var file=Verified(r);
        using var zip=new ZipArchive(file,ZipArchiveMode.Read);
        int n=0;
        var check=scanner.Inspect(path,1,cancel,held,e=>{
            Disk.RequireOrdinaryStreams(e.FullName);
            if(e.FullName==path) return;
            var z=zip.GetEntry(Key(path,e)) ?? throw new InvalidDataException("Изменился список файлов.");
            n++;
            if(e is FileInfo) {
                using var input=Open(e.FullName);
                using var entry=z.Open();
                if(input.Length!=z.Length || Hash(input)!=Hash(entry))
                    throw new InvalidDataException("Содержимое файла изменилось.");
            }
        });
        Match(check,r.Stamp);
        if(n!=zip.Entries.Count) throw new IOException("Разное число объектов.");
    }
    internal Receipt Archive(Folder item,CancellationToken cancel)
    {
        scanner.Target(item.Path);
        var before=scanner.Inspect(item.Path,item.Days,cancel);
        Match(before,item.Stamp);
        if(item.Days<7 || !item.Eligible || !before.Eligible) throw new IOException("Папка активна или исключена.");
        Disk.CreateSafe(store);
        if (new DriveInfo(store[..3]).AvailableFreeSpace < before.Bytes + 128L*1024*1024)
            throw new IOException("Для копии нужно свободное место размером с папку и ещё 128 МБ.");
        string id=Guid.NewGuid().ToString("N");
        var r=new Receipt(id,item.Path,item.Bytes,DateTime.UtcNow,"",item.Stamp);
        string dest=CopyPath(r), part=dest+".part";
        try {
            using(var output=new FileStream(part,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {
                using(var zip=new ZipArchive(output,ZipArchiveMode.Create,true)) {
                    var current=scanner.Inspect(item.Path,1,cancel,false,e=>{
                        Disk.RequireOrdinaryStreams(e.FullName);
                        if(e.FullName==item.Path) return;
                        var z=zip.CreateEntry(Key(item.Path,e),CompressionLevel.Fastest);
                        if(e.LastWriteTime.Year is >=1980 and <=2107) z.LastWriteTime=e.LastWriteTime;
                        if(e is FileInfo) {
                            using var input=Open(e.FullName);
                            using var entry=z.Open();
                            input.CopyToAsync(entry,cancel).GetAwaiter().GetResult();
                        }
                    });
                    Match(current,item.Stamp);
                }
                output.Flush(true);
            }
            File.Move(part,dest);
        } catch {
            try { if(File.Exists(part)) File.Delete(part); } catch { }
            throw;
        }
        using(var file=Open(dest)) r=r with {Digest=Hash(file)};
        Save(r);
        Compare(r,item.Path,false,cancel);
        cancel.ThrowIfCancellationRequested();
        scanner.Target(item.Path);
        Disk.CreateSafe(Path.GetDirectoryName(r.Held)!);
        Disk.Chain(Path.GetDirectoryName(r.Held)!);
        Disk.Chain(item.Path);
        Directory.Move(item.Path,r.Held);
        return r;
    }
    internal void Restore(Receipt r)
    {
        if (r.Kind!="folder" || Load(r.Id)!=r) throw new IOException("Неверный тип копии.");
        scanner.Target(r.Source);
        if (Path.Exists(r.Source)) throw new IOException("Исходный путь занят. Перезапись запрещена.");
        if(Directory.Exists(r.Held)) {
            Disk.Chain(r.Held);
            var held=scanner.Inspect(r.Held,1,default,true);
            if(held.Reason!="") throw new IOException(held.Reason);
            Directory.Move(r.Held,r.Source);
            return;
        }
        using var file=Verified(r);
        using var zip=new ZipArchive(file,ZipArchiveMode.Read);
        var stage=Path.Combine(Path.GetDirectoryName(r.Source)!,".Pulse-Restore-"+Guid.NewGuid().ToString("N"));
        if (Path.Exists(stage)) throw new IOException("Временная папка занята.");
        Disk.CreateSafe(stage);
        foreach(var entry in zip.Entries) {
            var name=entry.FullName.TrimEnd('/').Replace('/','\\');
            var target=Disk.Clean(Path.Combine(stage,name));
            if(!Disk.Below(target,stage) || Path.IsPathRooted(name)) throw new InvalidDataException("Неверный путь в архиве.");
            if(entry.FullName.EndsWith('/')) Disk.CreateSafe(target);
            else {
                Disk.CreateSafe(Path.GetDirectoryName(target)!);
                entry.ExtractToFile(target,false);
                // ZIP cannot preserve NTFS zones. Treat recovered files conservatively.
                File.WriteAllText(target+":Zone.Identifier","[ZoneTransfer]\r\nZoneId=3\r\n");
            }
        }
        Disk.Chain(stage);
        scanner.Target(r.Source);
        Directory.Move(stage,r.Source);
    }
    internal void CheckHeld(Receipt r)
    {
        if(r.Kind!="folder" || Load(r.Id)!=r) throw new IOException("Неверная запись.");
        scanner.Target(r.Source);
        Disk.Chain(r.Held);
        Compare(r,r.Held,true,default);
    }
    internal void Recycle(Receipt r)
    {
        CheckHeld(r);
        Exception? error=null;
        var shell=new Thread(()=>{
            try {
                Disk.Chain(r.Held);
                FileSystem.DeleteDirectory(r.Held,UIOption.AllDialogs,RecycleOption.SendToRecycleBin,UICancelOption.ThrowException);
            } catch(Exception ex) {error=ex;}
        });
        shell.SetApartmentState(ApartmentState.STA);
        shell.Start();
        shell.Join();
        if(error!=null) throw error;
    }

    internal Receipt ApplyIni(byte[] original,byte[] next,int fps,bool effects)
    {
        Games.RequireClosed();
        Disk.Chain(fort,false);
        if(original.SequenceEqual(next)) throw new IOException("Все выбранные параметры уже установлены.");
        if(!Games.Patch(original,fps,effects).bytes.SequenceEqual(next)) throw new IOException("Параметры изменились.");
        var r=new Receipt(Guid.NewGuid().ToString("N"),fort,original.Length,DateTime.UtcNow,Hash(original),"","ini",Hash(next),fps,effects);
        Disk.Atomic(CopyPath(r),original);
        Save(r);
        Verify(r);
        ReplaceIni(r.Digest,next);
        return r;
    }
    void ReplaceIni(string expected,byte[] bytes)
    {
        Games.RequireClosed();
        Disk.Chain(fort,false);
        if(Hash(File.ReadAllBytes(fort))!=expected)
            throw new IOException("Настройки изменились после предпросмотра. Откройте их заново.");
        Disk.Atomic(fort,bytes,true);
    }
    internal void RestoreIni(Receipt r)
    {
        if (r.Kind!="ini") throw new IOException("Неверный тип копии.");
        using var file=Verified(r);
        using var buf=new MemoryStream();
        file.CopyTo(buf);
        var original=buf.ToArray();
        Disk.Chain(fort,false);
        var current=File.ReadAllBytes(fort);
        if(Hash(current)==r.After) {ReplaceIni(r.After,original);return;}
        var applied=Games.Patch(original,r.Limit,r.Effects).bytes;
        if(Hash(applied)!=r.After) throw new InvalidDataException("Параметры копии не совпадают.");
        var merged=Games.Undo(original,applied,current);
        ReplaceIni(Hash(current),merged);
    }
}
