using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Pulse;

class Program
{
    static int checks;
    static void Check(bool ok,string name)
    {
        if(!ok) throw new Exception(name);
        Console.WriteLine($"OK {++checks}  {name}");
    }
    static void Block(Action a,string name) {
        try{a();}catch(Exception e) when(e is IOException or InvalidDataException or System.Security.Cryptography.CryptographicException or UnauthorizedAccessException) {Check(true,name);return;}
        throw new Exception("Was allowed: "+name);
    }
    static readonly DateTime past=DateTime.UtcNow.AddDays(-160);
    static void Age(string dir)
    {
        foreach(var file in Directory.EnumerateFiles(dir,"*",SearchOption.AllDirectories)) {
            File.SetCreationTimeUtc(file,past);File.SetLastWriteTimeUtc(file,past);File.SetLastAccessTimeUtc(file,past);
        }
        foreach(var d in Directory.EnumerateDirectories(dir,"*",SearchOption.AllDirectories).Append(dir)){
            Directory.SetCreationTimeUtc(d,past);Directory.SetLastWriteTimeUtc(d,past);
        }
    }
    [STAThread]
    static void Main(string[] args)
    {
        var testRoot=Path.Combine(Directory.GetCurrentDirectory(),"TestRuns",Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(testRoot);
        Console.WriteLine(testRoot);
        if(args.Contains("render")) {Render(testRoot);return;}
        if(args.Contains("drive")) {
            using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(3));
            var report=new Scanner().ScanDrive(Path.GetPathRoot(Environment.SystemDirectory)!,90,new(Disk.CI),timeout.Token);
            Check(report.Files>0 && report.Rows.Count>0 && report.Bytes>0,"read-only system drive overview");
            Check(report.Rows.All(x=>!x.Eligible || Disk.Libraries.Any(l=>Disk.Below(x.Path,l))),"safe volume candidates");
            Console.WriteLine($"Rows {report.Rows.Count}, skipped {report.Skipped}");
            return;
        }
        string root=Path.Combine(testRoot,"Library");
        string ini=Path.Combine(testRoot,"test.ini");
        var scan=new Scanner([root]);
        var vault=new Vault(scan,Path.Combine(testRoot,"Copies"),ini);
        string Fixture(string name) {
            var path=Path.Combine(root,name);
            Directory.CreateDirectory(Path.Combine(path,"пусто"));
            File.WriteAllText(Path.Combine(path,"проверка.txt"),"пример");
            Age(path); return path;
        }
        var a=Fixture("Старое");
        string data=Path.Combine(a,"проверка.txt");
        var f=scan.Inspect(a,90,default);
        Check(f.Eligible && f.Files==1 && f.Bytes==12,"deep inactivity "+f.Reason);
        Check(!scan.Inspect(a,180,default).Eligible,"threshold");
        Check(!new Scanner().Inspect(a,90,default).Eligible,"system volume custom path is scan-only");
        Block(()=>scan.Root(Path.GetPathRoot(root)!),"volume root");
        Block(()=>scan.Root(Environment.SystemDirectory),"system files");
        Block(()=>scan.Root(Disk.Home),"profile");
        Block(()=>scan.Root(root+@"\..\Library"),"traversal");
        Block(()=>scan.Root(@"\\server\share"),"remote path");
        Block(()=>scan.Root(@"C:\PROGRA~1"),"aliases");
        Block(()=>scan.Target(Path.Combine(root,"AppData")),"sensitive paths");
        File.SetLastAccessTimeUtc(data,DateTime.UtcNow);
        Check(!scan.Inspect(a,90,default).Eligible,"recent access");
        Block(()=>vault.Archive(f,default),"activity after preview");
        Age(a);
        File.AppendAllText(data,"!");
        Block(()=>vault.Archive(f,default),"change after preview");
        Check(Directory.Exists(a),"source still present");
        var b=Fixture("application");
        File.WriteAllText(Path.Combine(b,"program.exe"),"test");
        Age(b);
        Check(scan.Inspect(b,90,default).Reason!="","program folder");
        var c=Fixture("secret");
        File.SetAttributes(Path.Combine(c,"пусто"),FileAttributes.Hidden);
        Check(scan.Inspect(c,90,default).Stamp=="","hidden entry");
        var junction=Path.Combine(root,"link");
        var cmd=new System.Diagnostics.ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"cmd.exe")){
            UseShellExecute=false,CreateNoWindow=true,Arguments=$"/d /c mklink /J \"{junction}\" \"{a}\""};
        using(var proc=System.Diagnostics.Process.Start(cmd)!) {proc.WaitForExit();Check(proc.ExitCode==0,"dummy junction created");}
        Check(scan.Inspect(junction,90,default).Stamp=="","junction rejected");
        Block(()=>scan.Root(Path.Combine(junction,"пусто")),"ancestor junction");
        Check(scan.Scan(root,90,new(){a},default).Single(x=>x.Path==a).Ignored,"exclusion");
        Check(scan.Scan(root,90,new(){Path.Combine(a,"пусто")},default).Single(x=>x.Path==a).Stamp=="","nested exclusion");
        var volume=Path.GetPathRoot(root)!;
        Check(Disk.Below(root,volume) && Scanner.Volumes().Contains(volume),"local volume and root boundaries");
        Block(()=>Scanner.Volume(root),"directory rejected as volume");
        Block(()=>scan.Target(Path.Combine(volume,"ordinary")),"never move top-level volume folders");
        var local=Fixture("Фото");
        string container=Path.Combine(testRoot,"Обзор");
        Directory.CreateDirectory(container);
        File.WriteAllText(Path.Combine(container,"picture"),"abcdef");
        Age(container);
        Directory.CreateDirectory(Path.Combine(testRoot,"Windows"));
        File.WriteAllText(Path.Combine(testRoot,"Windows","file"),"test");
        var disk=scan.Survey(testRoot,90,new(Disk.CI){a},default);
        Check(disk.Rows.Single(x=>x.Path==local).Eligible,"eligible library folders found on disk");
        Check(disk.Rows.Single(x=>x.Path==a).Ignored,"disk exclusion");
        Check(!disk.Rows.Any(x=>x.Path==junction || x.Name=="Windows"),"drive survey skips links and protected trees");
        Check(!disk.Rows.Single(x=>x.Path==b).Eligible && disk.Rows.Single(x=>x.Path==b).Bytes>0,"read-only program size");
        Check(disk.Rows.Single(x=>x.Path==container) is {Eligible:false,Bytes:6},"old outside-library folder protected");
        Check(disk.Files==5 && disk.Bytes==46 && disk.Skipped>=4,"no double counting "+disk.Files+" / "+disk.Bytes);
        var nested=scan.Survey(testRoot,90,new(Disk.CI){Path.Combine(local,"пусто")},default);
        Check(!nested.Rows.Single(x=>x.Path==local).Eligible,"nested drive exclusion");
        using(var stop=new CancellationTokenSource()) {
            stop.Cancel();
            try {scan.ScanDrive(volume,90,new(),stop.Token);throw new Exception("drive scan didn't stop");}
            catch(OperationCanceledException) {Check(true,"cancel drive scan");}
        }
        var d=Fixture("Копия");
        Receipt Archive(string path) => vault.Archive(scan.Inspect(path,90,default),default);
        var ads=Fixture("NTFS");
        File.WriteAllText(Path.Combine(ads,"проверка.txt")+":custom","payload");
        Age(ads);
        Block(()=>Archive(ads),"additional data stream refused");
        Check(Directory.Exists(ads),"stream source remains");
        File.WriteAllText(Path.Combine(d,"проверка.txt")+":Zone.Identifier","[ZoneTransfer]\r\nZoneId=3\r\n");
        Age(d);
        var r=Archive(d);
        Check(!Directory.Exists(d)&&Directory.Exists(r.Held)&&File.Exists(vault.CopyPath(r)),"quarantine");
        vault.Verify(r);
        string export=Path.Combine(testRoot,"export.zip");
        vault.Export(r,export);
        Check(Vault.Hash(File.ReadAllBytes(export))==r.Digest,"independent export");
        Block(()=>vault.Export(r,export),"export never overwrites");
        vault.CheckHeld(r);
        Check(vault.List(out int errors).Single()==r && errors==0,"authenticated manifest");
        Directory.CreateDirectory(d);
        Block(()=>vault.Restore(r),"no overwrite");
        Directory.Move(d,d+"-occupied");
        vault.Restore(r);
        Check(Directory.Exists(Path.Combine(d,"пусто"))&&File.ReadAllText(Path.Combine(d,"проверка.txt"))=="пример","original restored");
        var z=Archive(Fixture("ZIP"));
        Directory.Move(z.Held,z.Held+"-detached");
        vault.Restore(z);
        Check(File.ReadAllText(Path.Combine(z.Source,"проверка.txt"))=="пример" && Directory.Exists(Path.Combine(z.Source,"пусто")),"ZIP recovery");
        var t=Archive(Fixture("corrupt"));
        File.AppendAllText(vault.CopyPath(t),"tampered");
        Block(()=>vault.Verify(t),"corrupt archive");
        Block(()=>vault.CheckHeld(t),"block disposal without good archive");
        vault.Restore(t);
        Check(Directory.Exists(t.Source),"rescue original even if zip corrupted");
        var e=Archive(Fixture("edited"));
        File.AppendAllText(Path.Combine(e.Held,"проверка.txt"),"!");
        Block(()=>vault.CheckHeld(e),"edited quarantine");
        Block(()=>vault.Restore(e with {Source=Path.Combine(root,"forged")}),"forged path");
        var manifest=Path.Combine(vault.Store,e.Id+".pulse");
        File.WriteAllText(manifest,"{}");
        vault.List(out errors);
        Check(errors==1,"corrupt manifest isolated");
        string original="\uFEFF[/Script/FortniteGame.FortGameUserSettings]\r\nFrameRateLimit=60.000000\r\nbMotionBlur=True\r\n[ScalabilityGroups]\r\nsg.ShadowQuality=3\r\n[Else]\r\nFrameRateLimit=9\r\n";
        var bytes=Encoding.UTF8.GetBytes(original);
        var patched=Games.Patch(bytes,144,true).bytes;
        Check(Encoding.UTF8.GetString(patched)==original.Replace("60.000000","144.000000").Replace("True","False").Replace("Quality=3","Quality=0"),"INI sections and BOM/CRLF");
        Block(()=>Games.Patch([],120,true),"missing settings");
        Block(()=>Games.Patch([..bytes,..bytes],120,true),"ambiguous settings");
        File.WriteAllBytes(ini,bytes);
        var rec=vault.ApplyIni(bytes,patched,144,true);
        Check(File.ReadAllBytes(ini).SequenceEqual(patched),"INI applied");
        File.WriteAllBytes(ini,Games.Patch(bytes,120,true).bytes);
        Block(()=>vault.RestoreIni(rec),"protect conflicting external changes");
        File.WriteAllBytes(ini,patched);
        File.AppendAllText(ini,"different");
        vault.RestoreIni(rec);
        Check(File.ReadAllBytes(ini).SequenceEqual(Encoding.UTF8.GetBytes(original+"different")),"preserve unrelated changes");
        File.WriteAllBytes(ini,patched);
        vault.RestoreIni(rec);
        Check(File.ReadAllBytes(ini).SequenceEqual(bytes),"INI exact rollback");
        Check(Games.Options(0,120,2,true)=="-vulkan +fps_max 120 +ui_fps_max 60","Dota");
        Check(Games.Options(1,120,0,false)=="-d3d12 -FeatureLevelEs31","Fortnite");
        Check(Games.Options(2,144,0,true)=="+fps_max 144 +cl_hud_telemetry_frametime_show 2","CS2");
        Check(Games.Options(2,144,0,false,(1920,1200))=="-fullscreen -w 1920 -h 1200 +fps_max 144","resolution");
        Console.WriteLine("Display modes "+string.Join(" ",Games.Resolutions()));
        string csv=Path.Combine(testRoot,"frames.csv");
        File.WriteAllLines(csv,new[]{"Application,MsBetweenPresents"}.Concat(Enumerable.Repeat("x,10",99)).Append("x,50"));
        var result=Sample.Parse(csv);
        Check(result.P99==10 && result.Low==20 && result.Slow==1 && Math.Abs(result.Average-1000/10.4)<.001,"frame statistics");
        File.AppendAllText(csv,"y,16");
        Block(()=>Sample.Parse(csv),"mixed applications");
        Console.WriteLine("Passed "+checks);
    }
    static void Render(string path)
    {
        var app=new App();app.InitializeComponent();
        using(var icon=new BinaryWriter(File.Create(Path.Combine(path,"Pulse.ico")))) {
            icon.Write(new byte[]{0,0,1,0,1,0,0,0,0,0,1,0,32,0});
            var vector=new DrawingVisual();
            using(var g=vector.RenderOpen()){
                g.DrawRoundedRectangle(new SolidColorBrush(Color.FromRgb(112,230,193)),null,new Rect(4,4,248,248),58,58);
                var pen=new Pen(new SolidColorBrush(Color.FromRgb(16,45,41)),19){LineJoin=PenLineJoin.Round};
                g.DrawGeometry(null,pen,Geometry.Parse("M 32,133 L 75,133 104,62 150,196 176,133 224,133"));
            }
            var image=new RenderTargetBitmap(256,256,96,96,PixelFormats.Pbgra32);
            image.Render(vector);
            var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(image));
            using var png=new MemoryStream();encoder.Save(png);
            icon.Write((int)png.Length);icon.Write(22);icon.Write(png.ToArray());
        }
        var shell=new Shell();
        var content=(FrameworkElement)shell.Content;
        foreach(int i in new[]{0,1,2,3,4,5,6}) {
            if(i>=5)shell.game=i-4;
            shell.Go(i>=5?2:i);
            var size=new Size(1000,720);
            content.Measure(size);content.Arrange(new Rect(size));content.UpdateLayout();
            var img=new RenderTargetBitmap((int)size.Width,(int)size.Height,96,96,PixelFormats.Pbgra32);
            img.Render(content);
            var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(img));
            using var output=File.Create(Path.Combine(path,i+".png"));png.Save(output);
        }
    }
}
