using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Diagnostics;
using System.Text.Json;
using Microsoft.Win32;
using static System.Windows.HorizontalAlignment;
using Brush = System.Windows.Media.Brush;

namespace Pulse;

internal sealed partial class Shell : Window
{
    const string Ink="#EFF3FB", Dim="#A9B6CB", Mint="#70E6C1", Edge="#2C374B", PanelBg="#182234", Blue="#97BBFF", Gold="#F6C47B", Red="#FFA798";
    static SolidColorBrush B(string color) { var b=(SolidColorBrush)new BrushConverter().ConvertFromString(color)!; b.Freeze(); return b; }
    static TextBlock T(string s,int size=14,string color=Ink,bool bold=false,int bottom=0) => new(){
        Text=s,FontSize=size,Foreground=B(color),FontWeight=bold?FontWeights.SemiBold:FontWeights.Normal,
        TextWrapping=TextWrapping.Wrap,Margin=new(0,0,0,bottom),VerticalAlignment=VerticalAlignment.Center};
    new static TextBlock Icon(string code,string color=Mint,int size=18)
    {
        var t=T(code,size,color); t.FontFamily=new("Segoe MDL2 Assets"); t.TextWrapping=TextWrapping.NoWrap; return t;
    }
    static StackPanel Stack(params UIElement[] elements)
    {
        var stack=new StackPanel();
        foreach(var e in elements) stack.Children.Add(e);
        return stack;
    }
    static StackPanel Row(params UIElement[] elements)
    {
        var row=Stack(elements); row.Orientation=Orientation.Horizontal; row.VerticalAlignment=VerticalAlignment.Center;
        return row;
    }
    static Grid GridOf(string sizes, params UIElement[] elements)
    {
        var g=new Grid();
        foreach(var s in sizes.Split(' ')) g.ColumnDefinitions.Add(new ColumnDefinition{Width=(GridLength)new GridLengthConverter().ConvertFromInvariantString(s)!});
        for(int i=0;i<elements.Length;i++) {Grid.SetColumn(elements[i],i);g.Children.Add(elements[i]);}
        return g;
    }
    static TItem Gap<TItem>(TItem e,int left=0,int top=0,int right=0,int bottom=0) where TItem:FrameworkElement {
        e.Margin=new(left,top,right,bottom);
        return e;
    }
    static Border Box(UIElement content,int pad=20,string bg=PanelBg,int radius=14,string stroke=Edge) =>
        new(){Child=content,Padding=new(pad),Background=B(bg),CornerRadius=new(radius),BorderBrush=B(stroke),BorderThickness=new(1)};
    static Button Btn(string label,Action action,bool main=false,string? glyph=null)
    {
        var c=main?"#0D2824":Ink;
        UIElement content=T(label,14,c,true);
        if(glyph!=null) content=Row(Gap(Icon(glyph,c,16),right:9),content);
        Button b=new(){Content=content,Background=B(main?Mint:"#28364E"),VerticalAlignment=VerticalAlignment.Center};
        b.Click+=(_,_)=>Guard(action);
        return b;
    }
    static void Warn(string message)=>MessageBox.Show(message,"Пульс",MessageBoxButton.OK,MessageBoxImage.Warning);
    static void Guard(Action action) { try { action(); } catch(OperationCanceledException){} catch(Exception ex){Warn(ex.Message);} }
    bool Ask(string title,string body) => MessageBox.Show(this,body,title,MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)==MessageBoxResult.Yes;
    static Button Choice(string label,bool on,Action select)
    {
        var b=Btn(label,select);
        b.Background=B(on?"#21423F":"#202B40");
        b.Content=T(label,14,on?Mint:Dim,true); b.Padding=new(14,7,14,7); b.MinHeight=36;
        return Gap(b,right:6);
    }
    static Border Note(string message,string glyph="\uE946")=>Box(GridOf("32 *",Icon(glyph,Blue),T(message,13,"#BECCE3")),16,"#17263C",11,"#273D5B");
    static void Open(string target)=>Process.Start(new ProcessStartInfo(target){ UseShellExecute=true });
    static string Size(long bytes) {
        double n=bytes; int i=0;
        while(i<4 && n>=1024) {i++; n/=1024;}
        return n.ToString(i==0?"N0":"0.#")+" "+new[]{"Б","КБ","МБ","ГБ","ТБ"}[i];
    }
    static Border Stat(string title,string value,string icon,string color) =>
        Box(GridOf("* Auto",Stack(T(title,13,Dim,false,5),T(value,24,color,true)),Icon(icon,color,24)),17);
    static Grid Stats(UIElement a,UIElement b,UIElement c) => GridOf("* * *",Gap((Border)a,right:7),Gap((Border)b,7,0,7),Gap((Border)c,14));

    readonly Scanner scanner=new();
    readonly Vault vault;
    readonly StackPanel nav=Stack(),body=Stack();
    readonly ScrollViewer scroll;
    readonly Border overlay=new(){Background=B("#DF0D1421"),Visibility=Visibility.Collapsed};
    int page;
    bool busy;
    internal Shell() {
        Title="Пульс   •   Папки и игры";
        FontFamily=new("Segoe UI"); Background=B("#101724"); UseLayoutRounding=true;
        Width=Math.Min(1190,SystemParameters.WorkArea.Width);
        Height=Math.Min(815,SystemParameters.WorkArea.Height);
        MinWidth=Math.Min(1000,Width); MinHeight=Math.Min(635,Height);
        WindowStartupLocation=WindowStartupLocation.CenterScreen;
        vault=new(scanner,Path.Combine(Disk.Data,"Backups"),Games.Fort);
        ReadProfiles();
        try {
            if(File.Exists(ignoreFile)) {
                Disk.Chain(ignoreFile,false);
                ignored=new(JsonSerializer.Deserialize<string[]>(File.ReadAllText(ignoreFile))??[],Disk.CI);
            }
        } catch { Warn("Не удалось прочитать список исключений. Перенос отключён."); exclusionsOk=false; }
        var mark=new System.Windows.Shapes.Path{
            Data=Geometry.Parse("M 1,14 L 7,14 11,4 17,24 21,14 28,14"),Stroke=B("#102D29"),StrokeThickness=3,
            StrokeLineJoin=PenLineJoin.Round,VerticalAlignment=VerticalAlignment.Center,HorizontalAlignment=Center};
        var logo=Box(mark,6,Mint,12,Mint);
        logo.Width=logo.Height=42;
        var side=new DockPanel{Margin=new(15,26,15,20)};
        var top=Gap(Row(logo,Gap(T("Пульс",25,Ink,true),12)),6,0,0,42);
        DockPanel.SetDock(top,Dock.Top); side.Children.Add(top);
        var bottom=Stack(Gap(Row(Icon("\uE72E",Mint,16),Gap(T("Локальный режим",13,Mint,true),8)),6,0,0,8),
            Gap(T("Данные остаются на ПК\nВерсия 1.2",12,Dim),6));
        DockPanel.SetDock(bottom,Dock.Bottom); side.Children.Add(bottom);
        side.Children.Add(nav);
        var rail=Box(side,0,"#141D2D",0,Edge);
        rail.BorderThickness=new(0,0,1,0);
        scroll=new(){Content=body,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled};
        body.Margin=new(30,26,30,30);
        var shell=GridOf("213 *",rail,scroll);
        shell.Background=Background;
        Grid.SetColumnSpan(overlay,2); shell.Children.Add(overlay);
        Content=shell;
        Closing+=(_,e)=>{
            if(busy) {e.Cancel=true; Warn("Дождитесь завершения операции или отмените сканирование.");}
            else if(oldScreen!=null) Guard(RestoreScreen);
        };
        Loaded+=(_,_)=>RefreshDiagnosis();
        Go(5);
    }
    internal void Go(int index,bool reset=true)
    {
        if(busy) return;
        page=index;
        nav.Children.Clear();
        var labels=new[]{"Анализ папок","Копии","Профили игр","Замеры FPS","Компьютер","Автонастройка"};
        var icons=new[]{"\uE8B7","\uE81C","\uE7FC","\uE9D9","\uE770","\uE9D5"};
        foreach(int i in new[]{5,4,2,3,0,1}) {
            if(i is 0 or 5) nav.Children.Add(Gap(T(i==0?"ХРАНИЛИЩЕ":"ПРОИЗВОДИТЕЛЬНОСТЬ",11,"#8496B1",true),12,i==5?0:26,0,10));
            int k=i; bool on=i==page;
            var b=Btn(labels[i],()=>Go(k));
            b.HorizontalContentAlignment=HorizontalAlignment.Left; b.MinHeight=47;
            b.Background=B(on?"#1D3939":"Transparent");
            b.Content=Row(Icon(icons[i],on?Mint:Dim,18),Gap(T(labels[i],15,on?Mint:Dim,true),12));
            nav.Children.Add(Gap(b,bottom:3));
        }
        body.Children.Clear();
        if(reset) scroll.ScrollToTop();
        switch(page) {
            case 0: Folders(); break;
            case 1: Copies(); break;
            case 2: Profiles(); break;
            case 3: Measurements(); break;
            case 4: SystemPage(); break;
            case 5: AutoPage();break;
        }
    }
    void Add(FrameworkElement e,int bottom=16) => body.Children.Add(Gap(e,bottom:bottom));
    void Heading(string title,string sub) => Add(Stack(T(title,30,Ink,true,5),T(sub,14,Dim)),23);
    async Task Work(string label,Action<CancellationToken,IProgress<string>> run,Action success,bool canCancel=true) {
        if(busy) return;
        using var cts=new CancellationTokenSource();
        var detail=T("Подождите…",14,Dim);
        var progress=new Progress<string>(s=>detail.Text=s);
        var panel=Stack(T(label,21,Ink,true,12),detail,Gap(new ProgressBar{IsIndeterminate=true,Height=4,Foreground=B(Mint)},top:22));
        if(canCancel) panel.Children.Add(Gap(Btn("Отменить",()=>{cts.Cancel();detail.Text="Остановка…";}),top:18));
        var modal=Box(panel,28); modal.Width=440; modal.VerticalAlignment=VerticalAlignment.Center;
        overlay.Child=modal; overlay.Visibility=Visibility.Visible; busy=true;
        nav.IsEnabled=scroll.IsEnabled=false;
        try { await Task.Run(()=>run(cts.Token,progress)); }
        catch(OperationCanceledException) { return; }
        catch(Exception ex) {Warn(ex.Message);return;}
        finally {nav.IsEnabled=scroll.IsEnabled=true;busy=false; overlay.Visibility=Visibility.Collapsed;}
        Guard(success);
    }

    string root=Directory.Exists(Disk.Downloads)?Disk.Downloads:"";
    bool wholeDrive;
    string volume=Path.GetPathRoot(Environment.SystemDirectory)!;
    DriveReport? report;
    int days=90;
    List<Folder>? results;
    bool only;
    int start;
    const int PageSize=30;
    readonly string ignoreFile=Path.Combine(Disk.Data,"excluded.json");
    HashSet<string> ignored=new(Disk.CI);
    bool exclusionsOk=true;
    void Choose()
    {
        var pick=new OpenFolderDialog{Title="Выберите папку для анализа",Multiselect=false};
        if(Directory.Exists(root)) pick.InitialDirectory=root;
        if(pick.ShowDialog(this)!=true) return;
        if(pick.FolderName.Length==3) {
            volume=Scanner.Volume(pick.FolderName);wholeDrive=true;
        } else { root=scanner.Root(pick.FolderName);wholeDrive=false; }
        results=null;report=null;Go(0);
    }
    void Scan()
    {
        if(!wholeDrive && root==""){Choose();if(!wholeDrive && root=="")return;}
        List<Folder>? list=null;
        DriveReport? scanned=null;
        _=Work(wholeDrive?"Анализ диска "+volume[..2]:"Ищем признаки активности",(token,p)=>{
            if(wholeDrive) {scanned=scanner.ScanDrive(volume,days,ignored,token,p);list=scanned.Rows;}
            else list=scanner.Scan(root,days,ignored,token,p);
        },()=>{
            report=scanned;results=list; start=0; only=false; Go(0);
        });
    }
    void Folders()
    {
        void SetScope(bool full) {wholeDrive=full;results=null;report=null;Go(0);}
        Add(GridOf("* Auto",T("Анализ папок",29,Ink,true),Row(Choice("Папка",!wholeDrive,()=>SetScope(false)),
            Choice("Весь диск",wholeDrive,()=>SetScope(true)))),20);
        string path=string.IsNullOrEmpty(root)?"Выберите папку":root;
        var pick=GridOf("38 * Auto",Icon("\uE8B7",Gold,23),Gap(T(path,16,Ink,true),right:10),Btn("Выбрать",Choose));
        if(wholeDrive) {
            var drives=Row();
            foreach(var drive in Scanner.Volumes()) {
                drives.Children.Add(Choice(drive[..2],Disk.CI.Equals(volume,drive),()=>{volume=drive;SetScope(true);}));
            }
            if(drives.Children.Count==0) drives.Children.Add(T("Нет доступных дисков NTFS",14,Gold));
            pick=GridOf("38 *",Icon("\uEDA2",Mint,22),new ScrollViewer{Content=drives,HorizontalScrollBarVisibility=ScrollBarVisibility.Auto,VerticalScrollBarVisibility=ScrollBarVisibility.Disabled});
        }
        var filters=Row(Gap(T("Без активности",14,Dim),right:13));
        foreach(int d in new[]{30,60,90,180,365}) filters.Children.Add(Choice(d==365?"Год":d+" дн.",d==days,()=>{
            days=d; start=0;
            results=results?.Select(f=>f with { Days=d }).OrderByDescending(f=>f.Eligible).ThenByDescending(f=>f.Bytes).ToList();
            Go(0,false);
        }));
        Add(Box(Stack(pick,Gap(new Border{Height=1,Background=B(Edge)},0,17,0,17),
            GridOf("* Auto",filters,Btn("Сканировать",Scan,true,"\uE721")))));
        if(results==null) {
            if(wholeDrive) Add(Note("Проверим доступные папки на диске. Системные каталоги, чужие профили, ссылки и исключения пропустим. Просмотр не меняет файлы и может занять несколько минут."));
            string location=wholeDrive?volume:root;
            if(location!="" && Directory.Exists(location)) {
                var disk=new DriveInfo(location[..3]);
                double used=100.0*(disk.TotalSize-disk.AvailableFreeSpace)/disk.TotalSize;
                var meter=GridOf($"{(int)used+1}* {101-(int)used}*",new Border{CornerRadius=new(4),Background=B(Mint)},new Border());
                Add(Box(Stack(GridOf("* Auto",Row(Icon("\uEDA2",Blue,19),Gap(T("Диск "+root[..2],16,Ink,true),10)),
                    T($"{Size(disk.AvailableFreeSpace)} свободно из {Size(disk.TotalSize)}",14,Dim)),
                    Gap(new Border{Child=meter,Background=B("#2C3B54"),Height=7,CornerRadius=new(4)},top:16))));
            }
            Add(Gap(T("Как проходит очистка",19,Ink,true),top:4));
            Border Step(string glyph,string title,string hint,string color) =>
                Box(Stack(Gap(Icon(glyph,color,24),bottom:16),T(title,16,Ink,true,7),T(hint,13,Dim)),17);
            Add(Stats(Step("\uE8B7","01   Анализ","Проверим каждую подпапку и все файлы внутри неё.",Blue),
                Step("\uE72E","02   Защита","Ссылки, программы и системные данные останутся на месте.",Gold),
                Step("\uE81C","03   Копия","Сначала проверим ZIP. Перенос в карантин подтвердите вы.",Mint)));
        } else {
            var old=results.Where(f=>f.Eligible).ToList();
            Add(Stats(Stat("Всего папок",results.Count.ToString(),"\uE8B7",Ink),Stat("На проверку",old.Count.ToString(),"\uE721",Gold),
                Stat("Объём кандидатов",Size(old.Sum(f=>f.Bytes)),"\uEDA2",Mint)));
            if(wholeDrive && report!=null) {
                Add(Note($"Диск {volume[..2]}   •   Учтено {Size(report.Bytes)}   •   Файлов {report.Files:N0}   •   Пропусков {report.Skipped:N0}\nОбзор учитывает только доступные данные. Системные области и пропуски не входят в объём. Строки «Обзор» доступны только для просмотра."));
            } else if(!scanner.Writable(root)) Add(Note("Только просмотр. На системном диске перенос доступен внутри Загрузок, Документов, Рабочего стола, Изображений, Музыки и Видео."));
            Add(GridOf("* Auto",T("Результаты",19,Ink,true),Row(Choice("Все",!only,()=>{only=false;start=0;Go(0,false);}),
                Choice("На проверку",only,()=>{only=true;start=0;Go(0,false);}))),10);
            var view=only?old:results;
            if(view.Count==0) Add(Note(only?"Нет папок, подходящих под выбранный срок.":"В этой папке нет подпапок."));
            foreach(var item in view.Skip(start).Take(PageSize)) {
                var color=item.Eligible?Gold:item.Reason!=""||item.Ignored?Dim:Mint;
                var info=Stack(T(wholeDrive?item.Path:item.Name,15,Ink,true,3),T(item.Last==DateTime.MinValue?"Нет оценки":$"{item.Last.ToLocalTime():dd.MM.yyyy}   ·   {item.Files:N0} файл(ов)",13,Dim));
                var row=Box(GridOf("36 * 101 123 Auto",Icon("\uE8B7",color,20),Gap(info,right:9),T(item.Last==DateTime.MinValue?"—":Size(item.Bytes),14,Ink,true),
                    T(item.Status,13,color,true),Btn("Подробнее",()=>Details(item))),14);
                row.ToolTip=T(item.Reason==""?item.Path:item.Reason);
                Add(row,7);
            }
            if(view.Count>PageSize) {
                var next=Btn("Далее",()=>{start+=PageSize;Go(0);}); next.IsEnabled=start+PageSize<view.Count;
                var prev=Btn("Назад",()=>{start-=PageSize;Go(0);}); prev.IsEnabled=start>0;
                Add(Row(prev,Gap(T($"{start+1}–{Math.Min(start+PageSize,view.Count)} из {view.Count}"),16,0,16),next));
            }
        }
        Add(Note("Дата приблизительная. Учитываем создание и изменение папок и файлов, а также доступ к файлам. Windows может пропускать чтения, а фоновые программы — обновлять даты. Само открытие папки не учитывается."));
    }
}
