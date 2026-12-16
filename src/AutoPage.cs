using System.Windows;
using System.Windows.Controls;

namespace Pulse;

internal sealed partial class Shell
{
    readonly Tuner tuner=new(Path.Combine(Disk.Data,"Backups","Tuning"),GameSettings.Locate);
    internal Diagnosis? diagnosis;
    internal int filter=-2;
    int goal,region;
    bool collecting;
    string problem="";
    LinkTest? latest;
    readonly Dictionary<string,bool> choices=new();
    (int width,int height,int hz,int max)? oldScreen;
    void RestoreScreen() {
        if(oldScreen is not {} previous) return;
        var now=Games.Display();
        if(now.width==previous.width && now.height==previous.height && now.hz==previous.max)
            Games.TestRefresh(now,previous.hz);
        oldScreen=null;
    }
    void TryScreen(Hardware h) {
        if(oldScreen!=null) {RestoreScreen();RefreshDiagnosis();return;}
        var previous=(h.Width,h.Height,h.Hz,h.MaxHz);
        var prompt=new Window{Owner=this,Title="Проверка экрана",Width=470,Height=210,ResizeMode=ResizeMode.NoResize,
            WindowStartupLocation=WindowStartupLocation.CenterOwner,Background=B("#101724")};
        int remaining=15;
        var status=T("Возврат через 15 секунд",14,Dim);
        var timer=new System.Windows.Threading.DispatcherTimer{Interval=TimeSpan.FromSeconds(1)};
        timer.Tick+=(_,_)=>{status.Text=$"Возврат через {--remaining} с";if(remaining<=0) prompt.Close();};
        prompt.Content=Gap(Stack(T($"Оставить {h.MaxHz} Гц до закрытия Пульса?",18,Ink,true,12),status,
            Gap(Row(Gap(Btn("Вернуть",prompt.Close),right:10),Btn("Оставить",()=>prompt.DialogResult=true,true)),top:18)),20,18);
        Games.TestRefresh(previous,h.MaxHz);
        oldScreen=previous;
        bool keep=false;
        try {
            if(Games.Display().hz!=h.MaxHz) throw new IOException("Частота не подтверждена.");
            timer.Start();keep=prompt.ShowDialog()==true;
        } finally {
            timer.Stop();
            if(!keep) RestoreScreen();
            RefreshDiagnosis();
        }
    }

    async void RefreshDiagnosis() {
        if(collecting || busy) return;
        collecting=true;problem="";
        if(page==5 || page==4) Go(page,false);
        try {
            diagnosis=await Task.Run(Diagnosis.Collect).WaitAsync(TimeSpan.FromSeconds(25));
            choices.Clear();
        } catch(Exception ex) {problem="Диагностика не завершена. "+ex.Message;}
        finally {collecting=false;}
        if(!busy && page is 2 or 4 or 5) Guard(()=>Go(page,false));
    }
    void AutoPage() {
        var refresh=Btn(collecting?"Проверяем…":"Обновить",RefreshDiagnosis,false,"\uE72C");
        refresh.IsEnabled=!collecting;
        Add(GridOf("* Auto",Stack(T("Автонастройка",29,Ink,true,3),T(diagnosis==null?"Считываем параметры Windows и игр":$"Проверено в {diagnosis.When:HH:mm:ss}   ·   Изменения только после подтверждения",13,Dim)),refresh),18);
        if(problem!="") Add(Note(problem));
        if(diagnosis is not Diagnosis d) {
            Add(Box(Stack(T("Диагностика компьютера",18,Ink,true,10),T("Проверяем процессор, видеокарты, память, экран, питание и файлы настроек игр.",14,Dim),
                Gap(new ProgressBar{IsIndeterminate=collecting,Height=4,Foreground=B(Mint)},top:18))));
            return;
        }
        var h=d.Pc;
        string screen=h.Width>0?$"{h.Width}×{h.Height}   ·   {h.Hz} Гц":"Экран не определён";
        Add(Box(GridOf("38 * Auto",Icon("\uE770",Mint,24),Gap(Stack(T(h.Gpu!=""?h.Gpu:"Видеокарта не определена",16,Ink,true,4),
            T($"{screen}   ·   ОЗУ {(h.Installed+h.Ram>0?Size(h.Installed>0?h.Installed:h.Ram):"—")}",13,Dim)),right:8),Btn("Все параметры",()=>Go(4))),15,"#172B32",13,"#264740"));
        var goals=Row(Gap(T("Цель",14,Dim,true),right:13));
        string[] labels=["Баланс","Больше FPS","Тише и экономнее"];
        for(int i=0;i<3;i++){int g=i;goals.Children.Add(Choice(labels[i],i==goal,()=>{goal=g;choices.Clear();Go(5,false);}));}
        Add(goals,12);
        var tabs=Row();
        foreach(var (label,id) in new[]{("Все",-2),("Windows",-1),("Dota 2",0),("Fortnite",1),("CS2",2)}) {
            tabs.Children.Add(Choice(label,filter==id,()=>{filter=id;Go(5);}));
        }
        Add(tabs);
        if(filter>=0) Add(T(d.Summary(filter),14,Blue,true),12);
        if(filter==-1 || filter==-2) {
            if(oldScreen!=null || h.Hz>=24 && h.MaxHz>h.Hz && !System.Windows.SystemParameters.IsRemoteSession) {
                var button=Btn(oldScreen!=null?"Вернуть частоту":$"Проверить {h.MaxHz} Гц",()=>TryScreen(h));
                button.IsEnabled=!collecting;
                Add(Box(GridOf("* Auto",Gap(T($"Основной экран · {h.Hz} Гц. Временный режим действует до закрытия Пульса. Без подтверждения вернём прежнюю частоту через 15 секунд.",13,Ink),right:10),button),15));
            }
            if(h.Free>0 && h.Free<h.Ram/10) Add(Note($"На момент проверки доступно {Size(h.Free)} ОЗУ. Закрывать приложения без сохранения работы Пульс не будет."));
            foreach(var disk in h.Drives.Where(x=>x.free<Math.Min(20L<<30,x.total/10)))
                Add(Box(GridOf("* Auto",T($"На диске {disk.name} осталось {Size(disk.free)}. Проверьте доступные папки."),Btn("Анализ",()=>{
                    volume=Scanner.Volume(disk.name+"\\");wholeDrive=true;results=null;report=null;Go(0);Scan();
                })),14));
        }
        var plan=d.Plan(goal,samples[1]??samples[0]).Where(a=>filter==-2 || GameSettings.Game(a.Source)==filter)
            .OrderByDescending(a=>a.Suggested).ToList();
        bool Selected(Advice a)=>choices.GetValueOrDefault(a.Id,a.Suggested);
        var selected=plan.Where(Selected).ToArray();
        if(plan.Count>0) {
            var apply=Btn($"Применить  ·  {selected.Length}",()=>RunSelected(d,selected),true,"\uE73E");
            apply.IsEnabled=selected.Length>0 && !collecting;
            Add(GridOf("* Auto",Stack(T("Рекомендации",19,Ink,true,3),T("Отмечены варианты для выбранной цели",13,Dim)),apply),12);
            foreach(var a in plan) {
                var check=new CheckBox{IsChecked=Selected(a),VerticalAlignment=VerticalAlignment.Center,LayoutTransform=new System.Windows.Media.ScaleTransform(1.25,1.25),ToolTip=a.Title};
                System.Windows.Automation.AutomationProperties.SetName(check,a.Title);
                check.Click+=(_,_)=>{choices[a.Id]=check.IsChecked==true;Go(5,false);};
                var line=GridOf("32 * Auto",check,Gap(T(a.Title,16,Ink,true),right:10),T(a.Group,13,Selected(a)?Mint:Blue,true));
                Add(Box(Stack(line,Gap(T(a.Reason,13,Dim),32,6,0,8),Gap(T(a.Diff,13,Selected(a)?Mint:Blue,true),32)),16,
                    Selected(a)?"#192D35":PanelBg,12,Selected(a)?"#2D514E":Edge),10);
            }
        } else Add(Note("Для выбранной цели изменений не найдено. Уже настроенные, отсутствующие и заблокированные параметры пропускаются."));
        if(filter==1) FortniteTools(d);
        if(filter==-2) {
            Add(T("Сохранённые настройки игр",18,Ink,true),10);
            for(int i=0;i<3;i++) {
                int id=i;
                Add(Box(GridOf("* Auto",Gap(Stack(T(GameSettings.Names[i],15,Ink,true,5),T(d.Summary(i),13,Dim)),right:10),
                    Btn(i==1?"Графика и сеть":"Подробнее",()=>{filter=id;Go(5);})),15),8);
            }
        }
        Add(Note("Пульс читает сохранённые значения. Игра или лаунчер могут переопределить их при запуске. Каждый файл и параметр Windows получает отдельную копию для отката."));
    }
    void RunSelected(Diagnosis d,Advice[] items) {
        if(items.Length==0 || collecting || d!=diagnosis) return;
        var groups=items.GroupBy(x=>x.Source).Select(x=>x.ToArray()).ToArray();
        var summary=string.Join("\n",items.Select(x=>x.Group+"  ·  "+x.Title));
        if(!Ask("Применить выбранные настройки?",summary+"\n\nПульс сохранит копии и проверит запись. Если игра запущена, дождётся её закрытия. Остановка прерывает оставшиеся действия, уже применённые можно откатить в «Копиях».")) return;
        var log=new List<string>();
        _=Work("Применение настроек",(token,p)=>{
            foreach(var group in groups) {
                var item=group[0];
                try {
                    while(Tuner.Running(item.Source)) {
                        p.Report("Ждём закрытия "+item.Group+". Игра не будет закрыта принудительно.");
                        if(token.WaitHandle.WaitOne(1300)) break;
                    }
                    if(token.IsCancellationRequested) {log.Add("Оставшиеся действия отменены.");break;}
                    p.Report(item.Group+"  ·  Сохраняем копию и проверяем файл");
                    tuner.Apply(d,group);
                    log.Add("Готово   ·   "+item.Group+"   ·   "+group.Sum(x=>x.Changes.Length)+" изм.");
                } catch(Exception ex) {log.Add(item.Group+"   ·   "+ex.Message);}
            }
        },()=>{
            RefreshDiagnosis();
            MessageBox.Show(this,string.Join("\n",log)+"\n\nПроверены сохранённые значения. Фактический результат сравните в игре.","Пульс");
        });
    }
    void FortniteTools(Diagnosis d) {
        Add(T("Fortnite   /   Проверка производительности",18,Ink,true),10);
        if(d.Files.TryGetValue(Source.Fortnite,out var file) && !file.Locked) {
            var controls=Stack(T("Сравнение в одной сцене",16,Ink,true,6),
                T("После смены рендеринга дайте игре 2–3 матча для прогрева. Сравните три прохода по 60–90 секунд и 1% low. Пинг оценивайте отдельно.",13,Dim));
            if(file.Num("FrameRateLimit")>0) {
                var choice=new Advice(Source.Fortnite,"Снять лимит FPS для сравнения","", [new("FrameRateLimit",file.Get("FrameRateLimit")!,"0.000000")],false);
                controls.Children.Add(Gap(Btn("Проверить без лимита FPS",()=>RunSelected(d,[choice])),top:12));
            }
            if(file.Num("sg.ResolutionQuality") is double current && current>0 && current<=100 && file.Get("bUseDynamicResolution") is "True" or "False") {
                controls.Children.Add(Gap(T("Фиксированное 3D-разрешение для теста",15,Ink,true),top:15,bottom:6));
                controls.Children.Add(T("Отключит динамическое разрешение. При высокой загрузке GPU сравните 100%, 85% и 75%. Повышение масштаба может заметно снизить FPS.",13,Dim));
                var buttons=Row();
                foreach(int value in new[]{100,85,75}) {
                    var edits=new List<Change>();
                    if(file.On("bUseDynamicResolution")) edits.Add(new("bUseDynamicResolution","True","False"));
                    if(current!=value) edits.Add(new("sg.ResolutionQuality",file.Get("sg.ResolutionQuality")!,value+".000000"));
                    var choice=new Advice(Source.Fortnite,$"Фиксированный масштаб 3D {value}%","",[..edits],false);
                    var button=Btn(value+"%",()=>RunSelected(d,[choice]));
                    button.IsEnabled=edits.Count>0 && !collecting;
                    buttons.Children.Add(Gap(button,right:9));
                }
                controls.Children.Add(Gap(buttons,top:11));
            }
            if(d.Pc.Gpu.Contains("Radeon",StringComparison.OrdinalIgnoreCase))
                controls.Children.Add(Gap(T("Radeon   ·   Anti-Lag и Chill не стоит тестировать вместе. Пульс оставляет настройки драйвера без изменений.",13,Blue),top:12));
            Add(Box(controls,16));
        }
        var endpoint=Btn(LinkTest.Regions[region].name+"   ▾",()=>{});
        var menu=new ContextMenu{MaxHeight=350};
        for(int i=0;i<LinkTest.Regions.Length;i++) {
            int id=i;var item=new MenuItem{Header=LinkTest.Regions[i].name};
            item.Click+=(_,_)=>{region=id;Go(5,false);};menu.Items.Add(item);
        }
        endpoint.Click+=(_,_)=>{menu.PlacementTarget=endpoint;menu.Placement=System.Windows.Controls.Primitives.PlacementMode.Bottom;menu.IsOpen=true;};
        var net=Stack(T("Проверка сети   ·   "+LinkTest.Link().label,16,Ink,true,7),
            T("По кнопке Пульс отправит 50 ICMP-запросов к узлу Epic и столько же к доступному шлюзу. Займёт около минуты. Это не замер в матче.",13,Dim,false,12),
            Row(Gap(endpoint,right:10),Btn("Проверить связь",()=>{
                _=Work("Проверка сети Fortnite",(token,p)=>latest=LinkTest.Run(region,token,p).GetAwaiter().GetResult(),()=>Go(5,false));
            },true),Gap(Btn("Узлы Epic",()=>Open("https://www.epicgames.com/help/c-37371353/a22355516?lang=en-US")),10)));
        if(latest is LinkTest test) {
            net.Children.Add(Gap(T("Шлюз   ·   "+test.Local.Summary,13,Blue),top:14));
            net.Children.Add(Gap(T(test.Region+"   ·   "+test.Remote.Summary,13,Blue),top:6));
            net.Children.Add(Gap(T(test.Conclusion,14,Ink),top:9));
        }
        Add(Box(net,16));
    }
    void HardwarePage(Diagnosis d) {
        var h=d.Pc;
        string Known(bool? val)=>val==true?"Вкл.":val==false?"Выкл.":"Не задано или нет данных";
        var refresh=Btn(collecting?"Проверяем…":"Обновить",RefreshDiagnosis,false,"\uE72C");refresh.IsEnabled=!collecting;
        Add(GridOf("* Auto",T("Компьютер",29,Ink,true),refresh));
        Add(Stats(Stat("Основной экран",h.Width>0?$"{h.Width}×{h.Height}":"—","\uE7F4",Ink),
            Stat("Частота",h.Hz>1?$"{h.Hz} Гц":"—","\uE9D9",Mint),
            Stat("Свободно ОЗУ",h.Ram>0?Size(h.Free):"—","\uE950",Blue)));
        void Section(string title,params (string name,string value)[] data) {
            var panel=Stack(T(title,17,Ink,true,5));
            foreach(var (name,value) in data) panel.Children.Add(Gap(GridOf("205 *",T(name,13,Dim),T(string.IsNullOrWhiteSpace(value)?"Нет данных":value,14,Ink,true)),top:10));
            Add(Box(panel,17));
        }
        Section("Комплектующие",("Компьютер",h.Model),("Процессор",h.Cpu),("Ядра / потоки",$"{(h.Cores>0?h.Cores.ToString():"—")} / {h.Threads}"),
            ("Видео / драйвер",h.GpuDetails!=""?h.GpuDetails:h.Gpu),("Память",h.RamDetails),("Доступно системе",h.Ram>0?Size(h.Ram):""),
            ("Плата",h.Board),("BIOS",h.Firmware),("Накопители",h.Storage),("Разделы",string.Join("\n",h.Drives.Select(x=>$"{x.name}    {Size(x.free)} свободно из {Size(x.total)}"))));
        Section("Система и питание",("Windows",h.Windows),("План питания",h.Power),
            ("Источник",(h.Plugged==true?"От сети":h.Plugged==false?"Батарея":"Нет данных")+(h.Battery>=0?$"  ·  {h.Battery}%":"")),
            ("Энергосбережение",Known(h.Saver)),("Максимум при этом режиме",h.MaxHz>0?h.MaxHz+" Гц":""),
            ("Игровой режим",Known(h.GameMode)),("Фоновая запись",Known(h.Recording)),("Захват игр",Known(h.Capture)),("Параметр HAGS",Known(h.Scheduling)),
            ("Подключение",LinkTest.Link().label));
        if(h.Missing.Count>0) Add(Note("Часть информации недоступна   ·   "+string.Join(", ",h.Missing)));
        Add(Note("Параметры Windows отражают явные значения в профиле или системе. Если значение отсутствует, Пульс не считает функцию выключенной."));
        for(int i=0;i<3;i++) {
            var fields=d.Files.Values.Where(f=>GameSettings.Game(f.Source)==i).SelectMany(f=>f.Values).OrderBy(x=>x.Key).ToArray();
            if(fields.Length>0) Section(GameSettings.Names[i],fields.Select(k=>(k.Key,k.Value)).ToArray());
        }
        Add(Row(Btn("Автонастройка",()=>Go(5),true),Gap(Btn("Автозагрузка",()=>Open("ms-settings:startupapps")),10),Gap(Btn("Графика",()=>Open("ms-settings:display-advancedgraphics")),10)));
        Add(Row(Btn("Частота экрана",()=>Open("ms-settings:display-advanced")),Gap(Btn("Записи",()=>Open("ms-settings:gaming-gamedvr")),10),
            Gap(Btn("Игровой режим",()=>Open("ms-settings:gaming-gamemode")),10),Gap(Btn("Питание",()=>Open("ms-settings:powersleep")),10)));
    }
}
