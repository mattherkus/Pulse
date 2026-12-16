using Microsoft.Win32;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Pulse;

internal enum Source { Dota, DotaFps, Fortnite, Cs, CsFps, GameMode, Recording, Power }
internal record Change(string Key,string Before,string After);
internal record Config(Source Source,string Path,string Digest,Dictionary<string,string> Values,bool Locked=false)
{
    internal string? Get(string name)=>Values.GetValueOrDefault(name);
    internal double? Num(string name)=>double.TryParse(Get(name),NumberStyles.Float,CultureInfo.InvariantCulture,out double n) && double.IsFinite(n)?n:null;
    internal bool On(string name)=>Get(name) is "true" or "True" or "1";
}

internal static class GameSettings
{
    internal static readonly string[] Names=["Dota 2","Fortnite","Counter-Strike 2"];
    internal static int Game(Source s)=>s switch {Source.Dota or Source.DotaFps=>0,Source.Fortnite=>1,Source.Cs or Source.CsFps=>2,_=>-1};
    internal static string Title(Source s)=>Game(s)<0?"Windows":Names[Game(s)];
    internal static readonly Source[] Videos=[Source.Dota,Source.Fortnite,Source.Cs];
    static readonly HashSet<string> VideoKeys=new(("defaultres defaultresheight fullscreen nowindowborder mat_vsync mat_viewportscale r_low_latency "+
        "r_deferred_height_fog cl_globallight_shadow_mode r_ssao r_dota_fxaa dota_portrait_animate dota_ambient_creatures "+
        "r_grass_quality r_depth_of_field r_dota_allow_wind_on_trees r_dota_fsr_upsample shaderquality mat_antialias msaa_samples "+
        "csm_quality videocfg_shadow_quality videocfg_dynamic_shadows videocfg_texture_detail videocfg_particle_detail videocfg_ao_detail "+
        "videocfg_hdr_detail videocfg_fsr_detail r_particle_max_detail_level r_csgo_lowend_objects").Split(' '),Disk.CI);
    static readonly HashSet<string> FortKeys=new(("bMotionBlur bUseNanite bUseVSync bUseDynamicResolution ResolutionSizeX ResolutionSizeY FrameRateLimit "+
        "FullscreenMode bShowFPS LowInputLatencyModeIsEnabled bRayTracing bEnableDLSSFrameGeneration bUseGPUCrashDebugging "+
        "bShowGrass bRecordReplays bRecordCreativeReplays bRecordTeamReplays bShowNetDebugStats bUseRayTracing bEnableRayTracing").Split(' '),Disk.CI);
    static readonly HashSet<string> Scales=new(("sg.ResolutionQuality sg.ViewDistanceQuality sg.AntiAliasingQuality sg.ShadowQuality sg.GlobalIlluminationQuality "+
        "sg.ReflectionQuality sg.PostProcessQuality sg.TextureQuality sg.EffectsQuality sg.FoliageQuality sg.ShadingQuality sg.LandscapeQuality").Split(' '),Disk.CI);
    static readonly Regex Vdf=new("""^\s*"(?<key>[\w.]+)"\s+"(?<value>[^"]+)"\s*$""",RegexOptions.CultureInvariant);
    static readonly Regex Ini=new(@"^\s*(?<key>[\w.]+)\s*=\s*(?<value>[\w.+-]+)\s*$",RegexOptions.CultureInvariant);
    static readonly UTF8Encoding Utf=new(false,true);

    internal static string? Locate(Source source) {
        if(source==Source.Fortnite) return Games.Fort;
        string? install=Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam","SteamPath",null) as string;
        string steam=string.IsNullOrEmpty(install)?Path.GetDirectoryName(Games.Steam)!:install.Replace('/','\\');
        var users=Path.Combine(steam,"userdata");
        if(!Directory.Exists(users)) return null;
        Disk.Chain(users,false);
        string? user=null;
        if(Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam\ActiveProcess","ActiveUser",null) is int id && id!=0)
            user=unchecked((uint)id).ToString(CultureInfo.InvariantCulture);
        else {
            var ids=Directory.EnumerateDirectories(users).Select(Path.GetFileName).Where(s=>uint.TryParse(s,out var n) && n>0).Take(2).ToList();
            if(ids.Count==1) user=ids[0];
        }
        if(user==null) return null;
        string cfg=Path.Combine(users,user,Game(source)==0?"570":"730","local","cfg");
        return Path.Combine(cfg,source switch {
            Source.Dota=>"video.txt", Source.Cs=>"cs2_video.txt",Source.DotaFps=>"machine_convars.vcfg",
            Source.CsFps=>"cs2_machine_convars.vcfg",_=>throw new InvalidOperationException()
        });
    }

    internal static byte[] ReadFile(string path) {
        Disk.Chain(path,false);
        using var input=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
        if(input.Length>4*1024*1024) throw new InvalidDataException("Слишком большой файл настроек.");
        var data=new byte[input.Length];input.ReadExactly(data);return data;
    }

    internal static Config? Read(Source s,Func<Source,string?> locate) {
        string? path=locate(s);
        if(path==null || !File.Exists(path)) return null;
        var data=ReadFile(path);
        Parse(s,data,[],out var fields);
        return new(s,path,Vault.Hash(data),fields,(File.GetAttributes(path)&FileAttributes.ReadOnly)!=0);
    }

    // Only existing, unambiguous scalar settings in recognised sections can change.
    internal static byte[] Parse(Source source,byte[] data,Change[] edits,out Dictionary<string,string> fields) {
        var values=new Dictionary<string,string>(Disk.CI);
        var duplicate=new HashSet<string>(Disk.CI);
        var changes=edits.ToDictionary(x=>x.Key,Disk.CI);
        var text=Utf.GetString(data);
        if(text.Contains('\0')) throw new InvalidDataException("Нужен файл настроек в UTF-8.");
        string section="";
        bool fort=source==Source.Fortnite;
        var result=Regex.Replace(text,@"[^\n\r]+",m=>{
            string line=m.Value;
            string clean=line.TrimStart('\uFEFF').Trim();
            if(fort && clean.StartsWith('[')) {section=clean;return line;}
            var part=(fort?Ini:Vdf).Match(line);
            if(!part.Success) return line;
            string key=part.Groups["key"].Value;
            if(fort) {
                bool allowed=Disk.CI.Equals(section,"[/Script/FortniteGame.FortGameUserSettings]") && FortKeys.Contains(key)
                    || Disk.CI.Equals(section,"[ScalabilityGroups]") && Scales.Contains(key)
                    || Disk.CI.Equals(section,"[D3DRHIPreference]") && (key is "PreferredFeatureLevel" or "PreferredRHI");
                if(!allowed) return line;
            } else if(source is Source.DotaFps or Source.CsFps) {
                if(key is not ("fps_max" or "ui_fps_max" or "fps_max_ui" or "cl_hud_telemetry_frametime_show")) return line;
            } else {
                if(!key.StartsWith("setting.",StringComparison.OrdinalIgnoreCase)) return line;
                key=key[8..];if(!VideoKeys.Contains(key)) return line;
            }
            Group match=part.Groups["value"];
            string old=match.Value;
            if(!values.TryAdd(key,old)) duplicate.Add(key);
            if(!changes.TryGetValue(key,out var change)) return line;
            if(old!=change.Before || !Regex.IsMatch(change.After,@"^(?:[+-]?\d+(\.\d+)?|true|false|es31|sm6|d3d12|d3d11)$",RegexOptions.IgnoreCase))
                throw new IOException("Изменилось значение "+key+". Обновите диагностику.");
            return line[..match.Index]+change.After+line[(match.Index+match.Length)..];
        });
        foreach(var key in duplicate) values.Remove(key);
        if(!changes.Keys.All(values.ContainsKey)) throw new InvalidDataException("Параметр пропущен или встречается дважды.");
        fields=values;
        return Utf.GetBytes(result);
    }
}
