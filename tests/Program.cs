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
        if(args.Contains("tuning")) {Tuning(testRoot);return;}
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
        Tuning(testRoot);
        Console.WriteLine("Passed "+checks);
    }
    static void Tuning(string testRoot) {
        string folder=Path.Combine(testRoot,"settings");Directory.CreateDirectory(folder);
        string Locate(Source s)=>Path.Combine(folder,s+".txt");
        void Write(Source s,string data)=>File.WriteAllBytes(Locate(s),Encoding.UTF8.GetBytes(data));
        const string fort="\uFEFF[/Script/FortniteGame.FortGameUserSettings]\r\nbMotionBlur=True\r\nFrameRateLimit=60.000000\r\nbUseDynamicResolution=True\r\nbShowFPS=False\r\nbUseVSync=False\r\nbUseNanite=True\r\n[D3DRHIPreference]\r\nPreferredFeatureLevel=sm6\r\n[ScalabilityGroups]\r\nsg.ShadowQuality=3\r\nsg.ResolutionQuality=85.000000\r\n[Else]\r\nbMotionBlur=True\r\n";
        const string dota="\"video.cfg\"\n{\n\t\"setting.r_depth_of_field\"  \"1\"\n\t\"setting.mat_viewportscale\" \"0.444444\"\n\t\"setting.defaultres\" \"2880\"\n\t\"setting.defaultresheight\" \"1800\"\n}\n";
        Write(Source.Dota,dota);Write(Source.Fortnite,fort);
        Write(Source.Cs,"\"setting.msaa_samples\" \"8\"\n\"setting.mat_vsync\" \"0\"");
        Write(Source.DotaFps,"\"fps_max\" \"120\"\n\"ui_fps_max\" \"240\"");
        Write(Source.CsFps,"\"fps_max\" \"0\"");
        var pc=new Hardware{Gpu="AMD Radeon 780M Graphics",Gpus=1,Hz=120,Width=2880,Height=1800,Plugged=true,Ram=24L<<30,Free=10L<<30};
        Diagnosis Data()=>new(pc,GameSettings.Videos.Concat([Source.CsFps,Source.DotaFps]).ToDictionary(s=>s,s=>GameSettings.Read(s,Locate)!),DateTime.Now);
        var diag=Data();var fast=diag.Plan(1);var balanced=diag.Plan(0);
        Check(pc.Integrated && diag.Summary(0).Contains("2880×1800"),"hardware and source video settings");
        Check(diag.Summary(1).Contains("60 FPS") && diag.Summary(1).Contains("Динамическое"),"Fortnite profile read");
        Check(!fast.Any(a=>a.Source==Source.DotaFps && a.Changes.Any(x=>x.Key=="fps_max")),"matching cap skipped");
        Check(!fast.Any(a=>a.Changes.Any(c=>c.Key.Contains("viewportscale")||c.Key.Contains("ResolutionQuality"))),"resolution preserved");
        Check(fast.Any(a=>a.Changes.Any(x=>x.After=="es31")),"performance option");
        Check(fast.Any(a=>a.Source==Source.Cs && a.Changes.Any(x=>x.After=="2")),"CS2 AA");
        Check(balanced.Any(a=>a.Source==Source.Fortnite && a.Changes.Any(x=>x.After=="90.000000")),"integrated budget");
        var sample=new Sample("test","FortniteClient-Win64-Shipping.exe",8000,101,82,12,1);
        Check(diag.Plan(0,sample).Any(a=>a.Source==Source.Fortnite && a.Changes.Any(x=>x.After=="75.000000")),"measured frame budget");
        Check(!diag.Plan(0,sample).Any(a=>a.Source==Source.DotaFps && a.Changes.Any(x=>x.After=="75")),"independent game results");
        Block(()=>Games.TestRefresh(default,0),"invalid refresh rate blocked before display change");
        pc.Plugged=false;
        Check(!Data().Plan(0).Any(a=>a.Source==Source.Fortnite && a.Changes.Any(x=>x.Key=="FrameRateLimit")),"battery preserves 60");
        pc.Plugged=true;pc.GameMode=false;pc.Recording=true;pc.SchemeId=Hardware.Economy;
        Check(Data().Plan(1).Count(a=>GameSettings.Game(a.Source)<0)==3,"explicit Windows state");
        pc.GameMode=null;pc.Recording=null;pc.SchemeId=null;
        Check(Data().Plan(1).All(a=>GameSettings.Game(a.Source)>=0),"unknown state never assumed");
        var tuner=new Tuner(Path.Combine(folder,"backups"),Locate,_=>false);
        var changes=fast.Where(a=>a.Source==Source.Fortnite).ToArray();
        Block(()=>new Tuner(folder,Locate,_=>true).Apply(diag,changes),"running game blocked");
        var copy=tuner.Apply(diag,changes);
        Check(File.ReadAllText(Locate(Source.Fortnite)).EndsWith("[Else]\r\nbMotionBlur=True\r\n"),"INI section safety");
        Check(Data().Files[Source.Fortnite].Num("FrameRateLimit")==120 && Data().Files[Source.Fortnite].Get("PreferredFeatureLevel")=="es31","applied FPS and performance");
        Check(tuner.List(out int broken).Count==1 && broken==0,"protected tuning backup");
        tuner.Undo(copy.Id);
        Check(File.ReadAllBytes(Locate(Source.Fortnite)).SequenceEqual(Encoding.UTF8.GetBytes(fort)),"exact auto rollback");
        var dc=tuner.Apply(diag,fast.Where(a=>a.Source==Source.Dota).ToArray());
        File.AppendAllText(Locate(Source.Dota),"\n// changed");
        tuner.Undo(dc.Id);
        Check(File.ReadAllText(Locate(Source.Dota))==dota+"\n// changed","Dota preserves unrelated changes");
        var cs=tuner.Apply(diag,fast.Where(a=>a.Source==Source.Cs).ToArray());
        Write(Source.Cs,"\"setting.msaa_samples\" \"4\"");
        Block(()=>tuner.Undo(cs.Id),"changed value rollback conflict");
        Block(()=>tuner.Apply(diag,fast.Where(a=>a.Source==Source.Cs).ToArray()),"stale proposal conflict");
        Write(Source.Fortnite,fort+fort);
        Block(()=>tuner.Apply(diag,changes),"duplicate setting protected");
        File.WriteAllBytes(Path.Combine(folder,"backups",cs.Id+".tune"),[0,1,2]);
        tuner.List(out broken);Check(broken==1,"corrupt tuning archive ignored");
        var net=PingSeries.Analyze([12,10,null,13,120]);
        Check(net is {Sent:5,Received:4,Median:12.5,Max:120,Unstable:true},"loss and spike statistics");
        Check(PingSeries.Analyze([null,null]).Summary.Contains("ICMP"),"absent ICMP is not diagnosed as packet loss");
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
        var diagnosis=Diagnosis.Collect();
        Console.WriteLine($"RAM {diagnosis.Pc.Installed>>30} GB, integrated={diagnosis.Pc.Integrated}, cores={diagnosis.Pc.Cores}, drivers={diagnosis.Pc.Gpus}, unavailable={string.Join(",",diagnosis.Pc.Missing)}");
        foreach(var i in new[]{0,1,2}) Console.WriteLine(GameSettings.Names[i]+" "+diagnosis.Summary(i));
        foreach(var s in diagnosis.Files.Values) {
            var edits=diagnosis.Plan(1).Where(x=>x.Source==s.Source).SelectMany(x=>x.Changes).ToArray();
            if(edits.Length==0) continue;
            var data=GameSettings.ReadFile(s.Path);
            var patched=GameSettings.Parse(s.Source,data,edits,out _);
            var reverted=GameSettings.Parse(s.Source,patched,edits.Select(x=>new Change(x.Key,x.After,x.Before)).ToArray(),out _);
            Check(data.SequenceEqual(reverted),"in-memory preview and rollback "+s.Source);
        }
        var shell=new Shell{diagnosis=diagnosis};
        var content=(FrameworkElement)shell.Content;
        foreach(int i in new[]{0,1,2,3,4,5,6,7,8}) {
            if(i is 5 or 6)shell.game=i-4;
            if(i==8) shell.filter=1;
            shell.Go(i>=7?5:i>=5?2:i);
            var size=new Size(1000,720);
            content.Measure(size);content.Arrange(new Rect(size));content.UpdateLayout();
            var img=new RenderTargetBitmap((int)size.Width,(int)size.Height,96,96,PixelFormats.Pbgra32);
            img.Render(content);
            var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(img));
            using var output=File.Create(Path.Combine(path,i+".png"));png.Save(output);
        }
    }
}
