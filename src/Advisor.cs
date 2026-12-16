namespace Pulse;

internal record Advice(Source Source,string Title,string Reason,Change[] Changes,bool Suggested)
{
    internal string Group=>GameSettings.Title(Source);
    internal string Id=>Source+"/"+Title;
    internal string Diff=>string.Join("\n",Changes.Select(c=>c.Key switch {
        "Power"=>"Экономия энергии → Сбалансированный",
        "GameMode"=>"Игровой режим   выкл. → вкл.",
        "Recording"=>"Фоновая запись   вкл. → выкл.",
        _=>$"{c.Key}   {Short(c.Before)} → {Short(c.After)}"
    }));
    static string Short(string value)=>value.EndsWith(".000000")?value[..^7]:value;
}

internal record Diagnosis(Hardware Pc,Dictionary<Source,Config> Files,DateTime When)
{
    internal static Diagnosis Collect() {
        var pc=Hardware.Read();
        var files=new Dictionary<Source,Config>();
        foreach(var s in Enum.GetValues<Source>()) {
            try {
                if(GameSettings.Game(s)<0) continue;
                if(GameSettings.Read(s,GameSettings.Locate) is Config file) files.Add(s,file);
            } catch {pc.Missing.Add(GameSettings.Title(s)+" · "+s);}
        }
        return new(pc,files,DateTime.Now);
    }

    internal string Summary(int game) {
        var video=Files.GetValueOrDefault(GameSettings.Videos[game]);
        var fps=game==1?video?.Num("FrameRateLimit"):Files.GetValueOrDefault(game==0?Source.DotaFps:Source.CsFps)?.Num("fps_max");
        if(video==null && fps==null) return game==1?"INI недоступен":"Нет конфигурации активного профиля Steam";
        var parts=new List<string>();
        string x=game==1?"ResolutionSizeX":"defaultres", y=game==1?"ResolutionSizeY":"defaultresheight";
        if(video?.Num(x)>0 && video.Num(y)>0) parts.Add($"{video.Get(x)}×{video.Get(y)}");
        if(fps!=null) parts.Add(fps==0?"Без лимита":$"{fps:0.#} FPS");
        string vs=game==1?"bUseVSync":"mat_vsync";
        if(video?.Get(vs)!=null) parts.Add("VSync "+(video.On(vs)?"вкл.":"выкл."));
        if(video?.Num("mat_viewportscale") is double scale) parts.Add($"Масштаб {scale*100:0.#}%");
        if(game==1 && video!=null) {
            if(video.On("bUseDynamicResolution")) parts.Add("Динамическое разрешение");
            else if(video.Num("sg.ResolutionQuality") is double q) parts.Add($"3D {q:0.#}%");
            if(video.Get("PreferredFeatureLevel") is string api) parts.Add(api.ToUpperInvariant());
        }
        if(video?.Locked==true) parts.Add("Только чтение");
        return parts.Count==0?"Известные параметры не найдены":string.Join("   ·   ",parts);
    }

    // Goals are preferences for a trial run, never an estimate of actual game FPS.
    internal static int SampleGame(Sample sample)=>Path.GetFileName(sample.App).ToLowerInvariant() switch {
        "dota2.exe" => 0,"cs2.exe" => 2,"fortniteclient-win64-shipping.exe" => 1,_=>-1
    };
    internal List<Advice> Plan(int goal, Sample? sample=null) {
        var plan=new List<Advice>();
        bool fast=goal==1,quiet=goal==2;
        bool mobile=Pc.Plugged==false || Pc.Saver==true;
        bool limited=Pc.Integrated || Pc.Ram is >0 and <(12L<<30) || (Pc.Ram>0 && Pc.Free<Pc.Ram/10);
        int baseTarget=quiet || (mobile && !fast)?60:
            Pc.Hz<30?0:Games.Limits.Where(f=>f<=Math.Min(Pc.Hz,limited && !fast?90:240)).DefaultIfEmpty(0).Max();
        void Add(Source s,string title,string why,bool proposed,params (string key,string value)[] options) {
            if(!Files.TryGetValue(s,out var file)||file.Locked) return;
            var changes=new List<Change>();
            foreach(var (key,value) in options) {
                if(file.Get(key) is not string old || Disk.CI.Equals(old,value)) continue;
                if(double.TryParse(value,System.Globalization.NumberStyles.Float,System.Globalization.CultureInfo.InvariantCulture,out double next)) {
                    if(file.Num(key) is not double previous || previous<0 || previous==next) continue;
                } else if(value=="es31") {
                    if(!Disk.CI.Equals(old,"sm6")) continue;
                } else if(!bool.TryParse(old,out _)) continue;
                changes.Add(new(key,old,value));
            }
            if(changes.Count>0) plan.Add(new(s,title,why,[..changes],proposed));
        }
        if(Pc.GameMode==false && !quiet)
            plan.Add(new(Source.GameMode,"Включить игровой режим","В Windows явно отключён игровой режим. Пульс включит его для текущего пользователя.",[new("GameMode","0","1")],true));
        if(Pc.Recording==true && Pc.Capture!=false)
            plan.Add(new(Source.Recording,"Отключить запись последних моментов","Фоновая запись включена. После отключения нельзя будет сохранить уже прошедший эпизод.",[new("Recording","1","0")],false));
        if(!quiet && Pc.Plugged==true && Pc.SchemeId==Hardware.Economy)
            plan.Add(new(Source.Power,"Вернуть сбалансированное питание","Компьютер подключён к сети, но активен план экономии. Расход энергии может вырасти.",[new("Power",Hardware.Economy,Hardware.Balanced)],true));

        foreach(var source in new[]{Source.DotaFps,Source.CsFps,Source.Fortnite}) {
            if(baseTarget==0 || !Files.TryGetValue(source,out var file)) continue;
            bool measured=sample!=null && sample.Count>=1000 && SampleGame(sample)==GameSettings.Game(source) && sample.Low>=60;
            int target=measured && !quiet && !(mobile&&!fast)
                ?Games.Limits.Where(f=>f<=Math.Min(Pc.Hz,sample!.Low)).DefaultIfEmpty(baseTarget).Max():baseTarget;
            bool fort=source==Source.Fortnite;
            string key=fort?"FrameRateLimit":"fps_max";
            double? current=file.Num(key);
            if(current==null || current<0 || current==target) continue;
            bool raise=current>0 && current<target;
            if(quiet && raise) continue;
            string why=quiet?"Для меньшей нагрузки ограничим частоту кадров.":mobile && !fast?
                "Активна экономия энергии или питание от батареи. Лимит уменьшит нагрузку.":
                $"Экран работает на {Pc.Hz} Гц. "+(limited&&!fast?"Выбран умеренный лимит с учётом графики или доступной памяти. ":"")+
                (raise?"Более высокий потолок может повысить нагрев. Сравните просадки.":"Ограничение может снизить нагрузку, но увеличит интервал кадров.");
            if(measured && !quiet && !(mobile&&!fast))
                why=$"В загруженной записи этой игры 1% low равен {sample!.Low:0.#} FPS. Это пробный лимит в пределах частоты экрана. Повторите замер в той же сцене.";
            Add(source,$"Попробовать лимит {target} FPS",why,quiet || mobile && !fast || fast && raise || current==0 && !fast,(key,target+(fort?".000000":"")));
        }
        if(Files.TryGetValue(Source.DotaFps,out var df) && df.Num("ui_fps_max") is 0 or >60)
            Add(Source.DotaFps,"Ограничить меню до 60 FPS","Снизит нагрузку между матчами. Лимит в самой игре не изменится.",true,("ui_fps_max","60"));
        if(Files.TryGetValue(Source.CsFps,out var cf) && cf.Num("fps_max_ui") is 0 or >60)
            Add(Source.CsFps,"Ограничить меню до 60 FPS","Изменится только лимит для меню.",true,("fps_max_ui","60"));
        string render=limited?"С учётом графики или доступной памяти стоит начать с эффектов. ":"Это вариант для сравнения производительности. ";
        if(Files.GetValueOrDefault(Source.Dota)?.Num("mat_viewportscale") is >0 and <0.75)
            render="Масштаб уже ниже 75%. Оставим его прежним. ";
        Add(Source.Dota,"Упростить туман и фоновые эффекты",render+"Уменьшится детализация окружения.",limited||fast||quiet,
            ("r_deferred_height_fog","false"),("r_depth_of_field","0"),("r_dota_allow_wind_on_trees","false"),("dota_ambient_creatures","false"),("dota_portrait_animate","false"));
        Add(Source.Dota,"Снизить качество теней","Меньше нагрузки на графику за счёт детализации теней.",fast,
            ("cl_globallight_shadow_mode","0"),("r_ssao","false"));
        if(Files.GetValueOrDefault(Source.Cs)?.Num("msaa_samples")>2)
            Add(Source.Cs,"Снизить сглаживание до 2×","Текущее сглаживание выше 2×. Края объектов могут стать менее гладкими. Тени игроков останутся без изменений.",fast||limited,("msaa_samples","2"));
        Add(Source.Fortnite,"Отключить размытие в движении","Повысит чёткость при поворотах камеры.",fast||limited,("bMotionBlur","False"));
        Add(Source.Fortnite,"Снизить тени и эффекты","Уменьшит детализацию. Масштаб 3D и дальность обзора сохранятся.",limited||fast,
            ("sg.ShadowQuality","0"),("sg.EffectsQuality","0"),("sg.PostProcessQuality","0"),("sg.ReflectionQuality","0"),
            ("sg.GlobalIlluminationQuality","0"),("sg.FoliageQuality","0"),("bUseNanite","False"),("bShowGrass","False"),
            ("bRayTracing","False"),("bUseRayTracing","False"),("bEnableRayTracing","False"));
        Add(Source.Fortnite,"Снизить качество текстур","Низкое качество уменьшает требования к памяти. Объекты могут выглядеть менее чётко.",limited&&fast,("sg.TextureQuality","0"));
        Add(Source.Fortnite,"Отключить генерацию кадров","Для сравнения отклика без дополнительных сгенерированных кадров. Показания FPS могут снизиться.",fast,("bEnableDLSSFrameGeneration","False"));
        Add(Source.Fortnite,"Отключить запись повторов","Новые повторы сохраняться не будут. Уже записанные матчи останутся на диске.",false,
            ("bRecordReplays","False"),("bRecordCreativeReplays","False"),("bRecordTeamReplays","False"));
        Add(Source.Fortnite,"Показывать сетевую статистику","Для сравнения потерь пакетов и задержки в матче.",false,("bShowNetDebugStats","True"));
        var fortVideo=Files.GetValueOrDefault(Source.Fortnite);
        if(fortVideo?.Get("PreferredFeatureLevel")?.ToLowerInvariant()=="sm6" && fortVideo.Get("PreferredRHI")?.ToLowerInvariant()!="d3d11")
            Add(Source.Fortnite,"Попробовать режим Performance","Переключит предпочтительный уровень рендеринга. Параметры Epic могут его переопределить. Для сравнения прогрейте 2–3 матча.",false,("PreferredFeatureLevel","es31"));
        if(fortVideo?.Num("FullscreenMode") is 1 or 2)
            Add(Source.Fortnite,"Сравнить полноэкранный режим","Проверьте время кадра при неизменном разрешении. Для возврата используйте копию.",false,("FullscreenMode","0"));
        if(Pc.Gpu.Contains("GeForce",StringComparison.OrdinalIgnoreCase) && Pc.Gpus==1)
            Add(Source.Fortnite,"Снизить задержку ввода","Для GeForce с доступным параметром низкой задержки. Режим Boost не включается.",fast,("LowInputLatencyModeIsEnabled","True"));
        Add(Source.Fortnite,"Показать FPS в игре","Счётчик поможет проверить результат прямо в матче.",false,("bShowFPS","True"));
        foreach(var source in GameSettings.Videos)
            Add(source,"Отключить VSync","Можно сравнить отзывчивость. Возможны разрывы изображения.",false,
                source==Source.Fortnite?("bUseVSync","False"):("mat_vsync","0"));
        return plan;
    }
}
