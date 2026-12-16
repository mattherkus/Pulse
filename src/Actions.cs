using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace Pulse;

internal sealed partial class Shell
{
    void Details(Folder f)
    {
        var dialog=new Window {Owner=this,Title="Проверка папки",Width=570,SizeToContent=SizeToContent.Height,MaxHeight=690,
            Background=B("#101724"),WindowStartupLocation=WindowStartupLocation.CenterOwner,ResizeMode=ResizeMode.NoResize};
        var info=Gap(Stack(T(f.Name,22,Ink,true,6),T(f.Path,14,Dim,false,18)),24,22,24,24);
        if(f.Last!=DateTime.MinValue) info.Children.Add(Gap(T($"{Size(f.Bytes)}    ·    {f.Files:N0} файл(ов)    ·    {f.Last.ToLocalTime():dd.MM.yyyy HH:mm}",15,Mint,true),bottom:16));
        string why=f.Ignored?"Папка в списке исключений.":f.Reason!=""?f.Reason:!f.Old?"Есть недавняя активность. Перенос заблокирован.":
            "В течение выбранного срока нет признаков активности. Проверьте содержимое вручную.";
        info.Children.Add(Note(why));
        var exclude=Btn(f.Ignored?"Убрать исключение":"Исключить из анализа",()=>{
            var set=new HashSet<string>(ignored,Disk.CI);
            if(!set.Add(f.Path)) set.Remove(f.Path);
            Disk.Atomic(ignoreFile,JsonSerializer.SerializeToUtf8Bytes(set),true);
            ignored=set; dialog.Close();results=null;Go(0);Scan();
        });
        exclude.IsEnabled=exclusionsOk;
        var open=Btn("Открыть папку",()=>{scanner.Root(f.Path);Open(f.Path);});
        open.IsEnabled=f.Last!=DateTime.MinValue;
        info.Children.Add(Gap(Row(Gap(open,right:8),exclude),top:15));
        if(wholeDrive && f.Last!=DateTime.MinValue) info.Children.Add(Gap(Btn("Проанализировать подпапки",()=>{
            root=scanner.Root(f.Path);wholeDrive=false;results=null;report=null;dialog.Close();Go(0);Scan();
        }),top:10));
        if(f.Eligible && exclusionsOk) {
            info.Children.Add(Gap(T("Пульс сохранит ZIP в локальном хранилище и переместит оригинал в .Pulse-Quarantine рядом с исходной папкой. До удаления оригинала копия займёт дополнительное место.",14,Dim),top:20));
            info.Children.Add(Gap(T("Для подтверждения введите точное имя папки",14,Ink,true),top:16,bottom:9));
            var confirm=new TextBox{FontSize=16,Padding=new(9),Background=B(PanelBg),Foreground=B(Ink),CaretBrush=B(Mint),BorderBrush=B(Edge)};
            info.Children.Add(confirm);
            var move=Btn("Создать копию и перенести в карантин",()=>{
                if(confirm.Text!=f.Name || ignored.Any(p=>Disk.Within(p,f.Path)||Disk.Within(f.Path,p))) return;
                dialog.Close();
                results=null; Go(0);
                _=Work("Архивация и проверка SHA-256",(token,p)=>{p.Report(f.Name);vault.Archive(f,token);},()=>Go(1));
            },true);
            move.IsEnabled=false;
            confirm.TextChanged+=(_,_)=>move.IsEnabled=confirm.Text==f.Name;
            info.Children.Add(Gap(move,top:15));
        }
        info.Children.Add(Gap(Btn("Закрыть",dialog.Close),top:10));
        dialog.Content=new ScrollViewer{Content=info,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
        dialog.ShowDialog();
    }
    void Copies()
    {
        Heading("Резервные копии","Настройки и папки сохраняются локально. Автоматического удаления нет.");
        var history=tuner.List(out int damaged);
        if(damaged>0) Add(T($"Недоступные копии автонастройки — {damaged}",14,Gold));
        foreach(var entry in history) {
            Add(Box(GridOf("* Auto",Gap(Stack(T(entry.title,15,Ink,true,5),T($"{entry.time.ToLocalTime():dd.MM.yyyy HH:mm}    ·    Автонастройка",13,Dim)),right:12),
                Btn("Откатить",()=>{
                    if(!Ask("Откатить изменения?",entry.title+"\n\nВернуть предыдущие значения? При конфликте Пульс остановит откат."))return;
                    _=Work("Откат настроек",(_,_)=>tuner.Undo(entry.id),()=>{Go(1);RefreshDiagnosis();},false);
                },true))));
        }
        Add(Box(GridOf("* Auto",Gap(Stack(T("Локальное хранилище",16,Ink,true,5),T(vault.Store,13,Dim)),right:14),
            Btn("Открыть",()=>{Disk.CreateSafe(vault.Store);Open(vault.Store);},false,"\uE8B7"))));
        Add(Note("Карантин и ZIP занимают место. Чтобы освободить диск, отправьте оригинал из карантина в корзину и проверьте её в Windows. ZIP останется. Для защиты от поломки диска скопируйте архив на другой носитель."));
        var list=vault.List(out int broken);
        if(broken>0) Add(T($"Не удалось прочитать записей — {broken}. Проверьте файлы в хранилище.",14,Red));
        if(list.Count==0 && history.Count==0) Add(Box(Stack(T("Здесь пока нет копий",18,Ink,true,7),T("После переноса папки или настройки игры здесь появятся действия для проверки и отката.",14,Dim))));
        foreach(var r in list) {
            bool folder=r.Kind=="folder";
            bool held=folder && Directory.Exists(r.Held);
            bool exists=Path.Exists(r.Source);
            string status=folder?held?"В карантине":exists?"Путь занят":"Только ZIP":"Настройки";
            var restore=Btn("Восстановить",()=>{
                if(!Ask("Восстановить копию?",r.Source+"\n\n"+(folder?held?"Папка вернётся из карантина.":"Папка будет распакована из ZIP. Права и служебные потоки NTFS не сохраняются.":"Пульс вернёт только изменённые им параметры. При конфликте откат будет заблокирован."))) return;
                _=Work("Восстановление",(_,_)=>{if(folder) vault.Restore(r);else vault.RestoreIni(r);},()=>{
                    results=null;Go(1);MessageBox.Show(this,"Восстановление завершено.","Пульс");
                },false);
            },true);
            restore.IsEnabled=!folder || !exists;
            var actions=Row(Gap(restore,right:9),Btn("Проверить SHA-256",()=>{
                _=Work("Проверка копии",(_,_)=>vault.Verify(r),()=>MessageBox.Show(this,"Контрольная сумма совпадает.","Пульс"),false);
            }));
            if(folder) {
                actions.Children.Add(Gap(Btn("Экспорт ZIP",()=>{
                    var save=new SaveFileDialog{Title="Сохраните ZIP под новым именем",FileName=r.Label+"-"+r.Created.ToString("yyyyMMdd-HHmmss")+".zip",
                        Filter="Архив ZIP (*.zip)|*.zip",OverwritePrompt=false};
                    if(save.ShowDialog(this)!=true)return;
                    string path=save.FileName;
                    _=Work("Копирование ZIP",(_,_)=>vault.Export(r,path),()=>MessageBox.Show(this,"Архив скопирован и проверен.","Пульс"),false);
                }),9));
            }
            if(held) {
                var del=Btn("В корзину",()=>{
                    if(!Ask("Отправить оригинал в корзину?",r.Source+"\n\nПульс ещё раз сверит содержимое карантина с ZIP. Если Windows предложит безвозвратное удаление, отмените его. Копия останется в хранилище."))return;
                    _=Work("Проверка и отправка в корзину",(_,_)=>vault.Recycle(r),()=>Go(1),false);
                });
                del.Content=T("В корзину",14,Red,true);
                actions.Children.Add(Gap(del,9));
            }
            Add(Box(Stack(GridOf("* Auto",T(r.Label,17,Ink,true),T(status,13,held?Gold:Mint,true)),
                Gap(T(r.Source,13,Dim),top:5,bottom:10),T($"{r.Created.ToLocalTime():dd.MM.yyyy HH:mm}    ·    {Size(r.Size)}    ·    {Path.GetFileName(vault.CopyPath(r))}",13,Dim),
                Gap(actions,top:16))));
        }
    }

    internal int game;
    readonly int[] fps=[120,120,120];
    int mode;
    readonly bool[] extra=[true,true,true];
    readonly (int w,int h)[] resolutions=new (int,int)[3];
    readonly string gpu=Games.Gpu();
    readonly string profileFile=Path.Combine(Disk.Data,"profiles.json");
    record Preset(int Fps,int Mode,bool Extra,int Width,int Height);
    void ReadProfiles()
    {
        int hz=Games.Display().hz;
        if(Games.Limits.Contains(hz)) Array.Fill(fps,hz);
        if(!File.Exists(profileFile)) return;
        try {
            Disk.Chain(profileFile,false);
            var stored=JsonSerializer.Deserialize<Preset[]>(File.ReadAllText(profileFile));
            if(stored is not {Length:3}) return;
            var sizes=Games.Resolutions();
            for(int i=0;i<3;i++) {
                var s=stored[i];
                if(s==null || !Games.Limits.Contains(s.Fps) || s.Mode is <0 or >2) continue;
                fps[i]=s.Fps;extra[i]=s.Extra;
                if(i==0) mode=s.Mode;
                if(i!=1 && sizes.Contains((s.Width,s.Height))) resolutions[i]=(s.Width,s.Height);
            }
        } catch { Warn("Не удалось прочитать профили. Выбраны стандартные параметры."); }
    }
    void SaveProfiles()
    {
        var settings=Enumerable.Range(0,3).Select(i=>new Preset(fps[i],mode,extra[i],resolutions[i].w,resolutions[i].h)).ToArray();
        Disk.Atomic(profileFile,JsonSerializer.SerializeToUtf8Bytes(settings),true);
        MessageBox.Show(this,"Все три профиля сохранены в Пульсе. Настройки игр не изменены.","Пульс");
    }
    void Profiles()
    {
        Heading("Профили игр","Выберите настройки, затем проверьте результат в одинаковой игровой сцене.");
        string[] names=["Dota 2","Fortnite","Counter-Strike 2"];
        var tabs=Row();
        for(int i=0;i<3;i++) {
            int idx=i;tabs.Children.Add(Choice(names[i],game==i,()=>{game=idx;Go(2);}));
        }
        Add(GridOf("* Auto",tabs,Btn("Сохранить профили",SaveProfiles,false,"\uE74E")));
        if(diagnosis!=null) Add(Box(GridOf("* Auto",Gap(Stack(T("Текущие настройки",13,Dim,false,4),T(diagnosis.Summary(game),14,Mint,true)),right:10),
            Btn("Автонастройка",()=>{filter=game;Go(5);})),15));
        bool fort=game==1;
        string[] desc=["Сравните DirectX 11 и Vulkan. В первом матче после смены API возможны подёргивания из-за подготовки шейдеров. Прогрейте один и тот же повтор перед замером.",
            "Для слабой видеокарты попробуйте режим «Производительность» в настройках видео и перезапустите игру. В параметрах установки Epic можно убрать текстуры высокого разрешения.",
            "На совместимой GeForce включите NVIDIA Reflex в расширенных настройках видео. Режим Boost может увеличить энергопотребление и немного снизить FPS."];
        string[] urls=["https://github.com/ValveSoftware/Dota-2-Vulkan","https://www.epicgames.com/help/c-45487929/c-35761596/a20197720?lang=en-US","https://www.nvidia.com/en-us/geforce/news/counter-strike-2-released-featuring-nvidia-reflex/"];
        var limit=Btn($"{fps[game]} FPS   ▾",()=>{});
        var menu=new ContextMenu{MaxHeight=370};
        foreach(int n in Games.Limits) {
            var item=new MenuItem{Header=n+" FPS",IsCheckable=true,IsChecked=n==fps[game]};
            item.Click+=(_,_)=>{fps[game]=n;Go(2,false);}; menu.Items.Add(item);
        }
        limit.Click+=(_,_)=>{menu.PlacementTarget=limit;menu.Placement=System.Windows.Controls.Primitives.PlacementMode.Bottom;menu.IsOpen=true;};
        var settings=Stack(GridOf("* Auto",T("Ограничение частоты кадров",16,Ink,true),limit));
        if(!fort) {
            var sizes=Games.Resolutions();
            if(!sizes.Contains(resolutions[game])) resolutions[game]=default;
            string Label((int w,int h) s)=>s==default?"Как в игре":$"{s.w} × {s.h}";
            var selected=resolutions[game];
            var select=Btn(Label(selected)+"   ▾",()=>{});
            var choices=new ContextMenu{MaxHeight=370};
            foreach(var s in sizes) {
                var item=new MenuItem{Header=Label(s),IsCheckable=true,IsChecked=s==selected};
                item.Click+=(_,_)=>{resolutions[game]=s;Go(2,false);};choices.Items.Add(item);
            }
            select.Click+=(_,_)=>{choices.PlacementTarget=select;choices.Placement=System.Windows.Controls.Primitives.PlacementMode.Bottom;choices.IsOpen=true;};
            settings.Children.Add(Gap(GridOf("* Auto",T("Разрешение в полном экране"),select),top:12));
            var display=Games.Display();
            if(selected!=default && selected.w<display.width)
                settings.Children.Add(Gap(T($"На {1-Math.Pow((double)selected.w/display.width,2):P0} меньше пикселей относительно рабочего стола. Картинка может стать менее чёткой.",13,Dim),top:7));
        }
        if(game==0) {
            var modes=Row();
            string[] render=["Как в игре","DirectX 11","Vulkan"];
            for(int i=0;i<3;i++) {int id=i;modes.Children.Add(Choice(render[i],mode==i,()=>{mode=id;Go(2,false);}));}
            settings.Children.Add(Gap(GridOf("* Auto",T("Графический API"),modes),top:12));
        }
        string[] toggles=["Ограничить FPS в меню до 60","Убрать размытие, снизить тени, эффекты и постобработку","Показывать время кадра и FPS"];
        settings.Children.Add(Gap(GridOf("* Auto",Gap(T(toggles[game]),right:10),Choice(extra[game]?"Включено":"Выключено",extra[game],()=>{extra[game]=!extra[game];Go(2,false);})),top:12));
        settings.Children.Add(Gap(new Border{Height=1,Background=B(Edge)},0,18,0,15));
        var args=Games.Options(game,fps[game],mode,extra[game],resolutions[game]);
        var copy=Btn("Копировать",()=>{Clipboard.SetText(args);MessageBox.Show(this,"Параметры запуска скопированы.","Пульс");},false,"\uE8C8");
        if(fort) {
            var patch=Btn("Предпросмотр INI",Preview,true);
            patch.IsEnabled=File.Exists(Games.Fort);
            settings.Children.Add(GridOf("* Auto",Gap(T(patch.IsEnabled?"Файл найден. При применении будет создана резервная копия.":"INI не найден. Запустите Fortnite хотя бы один раз.",13,Dim),right:10),patch));
            settings.Children.Add(Gap(T("Для Epic Games, если режим производительности не сохраняется",13,Dim),top:16,bottom:6));
            settings.Children.Add(GridOf("* Auto",T(args,15,Mint,true),copy));
        } else {
            settings.Children.Add(Gap(T(args,16,Mint,true),bottom:15));
            settings.Children.Add(Row(Gap(Btn("Запустить через Steam",()=>Games.Launch(game,fps[game],mode,extra[game],resolutions[game]),true,"\uE768"),right:8),copy));
            settings.Children.Add(Gap(T("Параметры передаются при запуске. Пульс не редактирует файлы Steam. Игра может запомнить отдельные значения. Для сброса измените их в игре.",13,Dim),top:13));
        }
        Add(Box(settings));
        if(!fort && gpu.Contains("Radeon",StringComparison.OrdinalIgnoreCase)) {
            string hint="На совместимой Radeon проверьте AMD Anti-Lag 2 в меню игры. Сравните отзывчивость при высокой нагрузке на видеокарту. Эта настройка нацелена на задержку ввода.";
            const string amd="https://www.amd.com/en/products/software/adrenalin/radeon-software-anti-lag.html";
            if(game==2 && !gpu.Contains("NVIDIA",StringComparison.OrdinalIgnoreCase)) {desc[2]=hint;urls[2]=amd;}
            else Add(Box(GridOf("* Auto",Gap(T(hint),right:15),Btn("AMD",()=>Open(amd),false,"\uE8A7")),17));
        }
        Add(Box(GridOf("* Auto",Gap(T(desc[game],14,Ink),right:15),Btn("Источник",()=>Open(urls[game]),false,"\uE8A7")),17,"#17263C",12,"#273D5B"));
        Add(T("Универсального лимита нет. Выберите значение, которое ПК стабильно держит в тяжёлой сцене. Лимит может снизить нагрузку, но сам по себе не увеличит FPS.",13,Dim));
    }
    void Preview()
    {
        Disk.Chain(Games.Fort,false);
        var original=File.ReadAllBytes(Games.Fort);
        var (next,diff)=Games.Patch(original,fps[1],extra[1]);
        if(original.SequenceEqual(next)){MessageBox.Show(this,"Выбранные параметры уже установлены.\n"+diff,"Пульс");return;}
        if(!Ask("Применить изменения Fortnite?",Games.Fort+"\n\n"+diff+"\n\nЗакройте игру. Пульс сохранит копию всего INI, включая личные настройки, на этом ПК. Аргументы Epic применяются отдельно вручную.")) return;
        vault.ApplyIni(original,next,fps[1],extra[1]);
        RefreshDiagnosis();
        Go(1);
    }
    readonly Sample?[] samples=new Sample?[2];
    void Measurements()
    {
        Heading("Замеры FPS","Сравните две записи PresentMon до и после изменения настроек.");
        Add(Box(GridOf("* Auto",Gap(T("Запишите по 60 секунд одной и той же сцены после прогрева. Сохраните два CSV для одного процесса и одной цепочки вывода. Меняйте один параметр за раз.",14,Ink),right:15),
            Btn("PresentMon",()=>Open("https://github.com/GameTechDev/PresentMon/releases"),false,"\uE8A7"))));
        Border Capture(int index) {
            var sample=samples[index];
            var content=Stack(GridOf("* Auto",T(index==0?"До":"После",20,index==0?Blue:Mint,true),Btn("Выбрать CSV",()=>{
                var file=new OpenFileDialog{Filter="PresentMon (*.csv)|*.csv"};
                if(file.ShowDialog(this)!=true)return;
                string path=file.FileName;
                Sample? result=null;
                _=Work("Анализ кадров",(_,_)=>result=Sample.Parse(path),()=>{samples[index]=result;choices.Clear();Go(3);},false);
            })));
            if(sample==null) content.Children.Add(Gap(T("Нет записи",14,Dim),top:18));
            else {
                content.Children.Add(Gap(T($"{sample.FileName}   ·   {sample.App}   ·   {sample.Count:N0} кадров",13,Dim),top:14,bottom:8));
                void Metric(string title,string val)=>content.Children.Add(Gap(GridOf("* Auto",T(title,14,Dim),T(val,18,Ink,true)),top:10));
                Metric("Средний FPS",$"{sample.Average:F1}");
                Metric("1% low",$"{sample.Low:F1}");
                Metric("P99 времени кадра",$"{sample.P99:F2} мс");
                Metric("Дольше 33,3 мс",$"{sample.Slow:F2}%");
            }
            return Box(content);
        }
        Add(GridOf("* *",Gap(Capture(0),right:7),Gap(Capture(1),7)));
        if((samples[1]??samples[0]) is Sample last) {
            var clear=Btn("Очистить замеры",()=>{Array.Clear(samples);choices.Clear();Go(3);});
            int id=Diagnosis.SampleGame(last);
            if(id>=0 && last.Count>=1000 && last.Low>=60)
                Add(Row(Gap(Btn("Подобрать лимит по 1% low",()=>{filter=id;goal=0;Go(5);},true),right:10),clear));
            else Add(clear);
        }
        if(samples[0] is Sample a && samples[1] is Sample b)
            Add(!Disk.CI.Equals(a.App,b.App)?Note("Выбраны разные приложения. Сравнение недоступно."):
                Box(T($"Средний FPS    {b.Average/a.Average-1:+0.0%;-0.0%;0%}           1% low    {b.Low/a.Low-1:+0.0%;-0.0%;0%}           P99    {b.P99-a.P99:+0.00;-0.00;0} мс",17,Mint,true)));
        Add(Note("1% low — 1000, делённое на среднее время самого медленного 1% кадров в мс. Чем выше, тем лучше. P99 — время, за которое укладывается 99% кадров. Здесь меньше значит лучше."));
    }
    void SystemPage()
    {
        if(diagnosis!=null) {HardwarePage(diagnosis);return;}
        Heading("Компьютер","Проверяем оборудование и игровые настройки…");
        if(problem!="") Add(Note(problem));
        if(!collecting) Add(Btn("Повторить диагностику",RefreshDiagnosis));
    }
}
