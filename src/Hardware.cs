using Microsoft.Win32;
using System.Management;
using System.Runtime.InteropServices;
using System.Text;
using System.Globalization;

namespace Pulse;

internal record Hardware
{
    internal string Cpu="", Gpu="", GpuDetails="", Model="", Board="", Firmware="", Windows="", RamDetails="", Storage="", Power="";
    internal int Cores, Threads, Hz, MaxHz, Width, Height, Battery=-1, Gpus;
    internal bool? Plugged, Saver, GameMode, Recording, Capture, Scheduling;
    internal string? SchemeId;
    internal long Ram, Free, Installed;
    internal List<(int w,int h)> Sizes=[];
    internal List<(string name,long free,long total)> Drives=[];
    internal List<string> Missing=[];
    internal bool Integrated => Gpus==1 && System.Text.RegularExpressions.Regex.IsMatch(Gpu,
        @"\b(Radeon(?:\s*\(TM\))? (?:\d{3}M|Graphics|Vega)|Intel(?:\(R\))? (?:UHD|HD Graphics|Iris))\b",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    [StructLayout(LayoutKind.Sequential)]
    struct Memory { public uint Size,Load; public ulong Total,Available,TotalPage,FreePage,Virtual,FreeVirtual,Extra; }
    [DllImport("kernel32.dll")] static extern bool GlobalMemoryStatusEx(ref Memory data);
    [StructLayout(LayoutKind.Sequential)]
    struct PowerState { public byte AC,Flags,Charge,Save; public uint Seconds,Full; }
    [DllImport("kernel32.dll")] static extern bool GetSystemPowerStatus(out PowerState state);
    [DllImport("powrprof.dll")] static extern uint PowerGetActiveScheme(IntPtr key,out IntPtr guid);
    [DllImport("powrprof.dll")] static extern uint PowerSetActiveScheme(IntPtr key,ref Guid guid);
    internal static string? Scheme() {
        if(PowerGetActiveScheme(IntPtr.Zero,out var ptr)!=0) return null;
        try {return Marshal.PtrToStructure<Guid>(ptr).ToString();} finally {LocalFree(ptr);}
    }
    internal const string Economy="a1841308-3541-4fab-bc81-f71556f20b4a", Balanced="381b4222-f694-41f0-9685-ff5bb260df2e";
    internal static void Switch(string name) {
        if(name is not (Economy or Balanced)) throw new IOException("Неизвестный план питания.");
        if(name==Balanced && (!GetSystemPowerStatus(out var state) || state.AC!=1)) throw new IOException("Питание от сети не подтверждено.");
        var id=Guid.Parse(name);
        if(PowerSetActiveScheme(IntPtr.Zero,ref id)!=0) throw new IOException("План питания недоступен.");
    }
    [DllImport("powrprof.dll")] static extern uint PowerReadFriendlyName(IntPtr key,IntPtr scheme,IntPtr sub,IntPtr setting,byte[] buffer,ref uint size);
    [DllImport("kernel32.dll")] static extern IntPtr LocalFree(IntPtr ptr);

    internal static Hardware Read() {
        var h=new Hardware {Cpu=Games.Cpu(),Threads=Environment.ProcessorCount,Gpu=Games.Gpu()};
        void Try(string area,Action read) {try {read();} catch(Exception) {h.Missing.Add(area);}}
        Try("экран",()=>{
            var sizes=new HashSet<(int w,int h)>();
            (h.Width,h.Height,h.Hz,h.MaxHz)=Games.Display(sizes);
            h.Sizes=sizes.OrderByDescending(x=>x.w).ToList();
        });
        Try("память",()=>{
            var m=new Memory {Size=(uint)Marshal.SizeOf<Memory>()};
            if(GlobalMemoryStatusEx(ref m)){ h.Ram=(long)m.Total;h.Free=(long)m.Available; }
        });
        Try("питание",()=>{
            h.SchemeId=Scheme();
            if(GetSystemPowerStatus(out var state)) {
                if(state.AC<=1) h.Plugged=state.AC==1;
                if(state.Flags!=255 && (state.Flags&128)==0 && state.Charge<=100) h.Battery=state.Charge;
                if(state.Save<=1) h.Saver=state.Save==1;
            }
            if(PowerGetActiveScheme(IntPtr.Zero,out var ptr)!=0) return;
            try {
                byte[] buf=new byte[1024];uint size=(uint)buf.Length;
                if(PowerReadFriendlyName(IntPtr.Zero,ptr,IntPtr.Zero,IntPtr.Zero,buf,ref size)==0)
                    h.Power=Encoding.Unicode.GetString(buf,0,(int)size).TrimEnd('\0');
            } finally {LocalFree(ptr);}
        });
        Try("диски",()=>{
            foreach(var d in DriveInfo.GetDrives()) {
                try {if(d.DriveType==DriveType.Fixed && d.IsReady) h.Drives.Add((d.Name[..2],d.AvailableFreeSpace,d.TotalSize));}
                catch(IOException) { h.Missing.Add(d.Name); }
            }
        });
        static int? Dword(string path,string key) {
            try {return Registry.GetValue(path,key,null) as int?;} catch {return null;}
        }
        static bool? Toggle(int? value)=>value switch {0=>false,1=>true,_=>null};
        const string user=@"HKEY_CURRENT_USER\Software\Microsoft\";
        h.GameMode=Toggle(Dword(user+"GameBar","AutoGameModeEnabled"));
        h.Recording=Toggle(Dword(user+@"Windows\CurrentVersion\GameDVR","HistoricalCaptureEnabled"));
        h.Capture=Toggle(Dword(user+@"Windows\CurrentVersion\GameDVR","AppCaptureEnabled"));
        h.Scheduling=Dword(@"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\GraphicsDrivers","HwSchMode") switch {1=>false,2=>true,_=>null};
        void Query(string area,string table,Action<ManagementBaseObject> receive) {
            Try(area,()=>{
                var options=new System.Management.EnumerationOptions {ReturnImmediately=true,Rewindable=false,Timeout=TimeSpan.FromSeconds(3)};
                using var q=new ManagementObjectSearcher(new ManagementScope(@"root\cimv2"),new ObjectQuery("SELECT "+table),options);
                using var values=q.Get();
                foreach(ManagementObject row in values) using(row) receive(row);
            });
        }
        static string ReadText(ManagementBaseObject row,string k)=>Convert.ToString(row[k],CultureInfo.InvariantCulture)?.Trim()??"";
        static int Number(ManagementBaseObject row,string k)=>int.TryParse(ReadText(row,k),out var n)?n:0;
        Query("процессор","Name,NumberOfCores,NumberOfLogicalProcessors FROM Win32_Processor",row=>{
            h.Cpu=ReadText(row,"Name");h.Cores=Number(row,"NumberOfCores");h.Threads=Number(row,"NumberOfLogicalProcessors");
        });
        Query("модель ПК","Manufacturer,Model FROM Win32_ComputerSystem",row=>h.Model=(ReadText(row,"Manufacturer")+" "+ReadText(row,"Model")).Trim());
        Query("плата","Manufacturer,Product FROM Win32_BaseBoard",row=>h.Board=(ReadText(row,"Manufacturer")+" "+ReadText(row,"Product")).Trim());
        Query("BIOS","SMBIOSBIOSVersion FROM Win32_BIOS",row=>h.Firmware=ReadText(row,"SMBIOSBIOSVersion"));
        Query("ОС","Caption,BuildNumber FROM Win32_OperatingSystem",row=>h.Windows=ReadText(row,"Caption")+"  ·  "+ReadText(row,"BuildNumber"));
        var gpus=new List<(string name,string driver)>();
        Query("видеодрайвер","Name,DriverVersion,ConfigManagerErrorCode FROM Win32_VideoController",row=>{
            string name=ReadText(row,"Name");
            if(name.Length>0 && Number(row,"ConfigManagerErrorCode")==0) gpus.Add((name,ReadText(row,"DriverVersion")));
        });
        h.Gpus=gpus.Count;
        if(gpus.Count>0) {
            h.Gpu=string.Join("  •  ",gpus.Select(x=>x.name));
            h.GpuDetails=string.Join("\n",gpus.Select(x=>$"{x.name}   ·   {x.driver}"));
        }
        var ram=new List<string>();
        Query("модули памяти","Capacity,ConfiguredClockSpeed,SMBIOSMemoryType FROM Win32_PhysicalMemory",row=>{
            if(!long.TryParse(ReadText(row,"Capacity"),out long capacity)) return;
            h.Installed+=capacity;
            string type=Number(row,"SMBIOSMemoryType") switch {24=>"DDR3",26=>"DDR4",30=>"LPDDR4",34=>"DDR5",35=>"LPDDR5",_=>""};
            int speed=Number(row,"ConfiguredClockSpeed");
            ram.Add($"{capacity/1073741824d:0.#} ГБ {type}"+(speed>0?$" · {speed} MT/s":""));
        });
        h.RamDetails=string.Join(" + ",ram);
        var disks=new List<string>();
        Query("накопители","Model,Size FROM Win32_DiskDrive",row=>{
            if(long.TryParse(ReadText(row,"Size"),out var size)) disks.Add($"{ReadText(row,"Model")}   ·   {size/1e9:0} ГБ");
        });
        h.Storage=string.Join("\n",disks);
        return h;
    }
}
