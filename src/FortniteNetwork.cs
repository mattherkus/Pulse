using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace Pulse;

internal record PingSeries(int Sent,int Received,double Median,long Max,double Jitter)
{
    internal static PingSeries Analyze(IEnumerable<long?> values) {
        var all=values.ToArray();
        var replies=all.OfType<long>().ToArray();
        var sorted=replies.Order().ToArray();
        int n=replies.Length;
        var changes=all.Zip(all.Skip(1),(a,b)=>a.HasValue && b.HasValue?(double?)Math.Abs(a.Value-b.Value):null).OfType<double>().ToList();
        return new(all.Length,n,n==0?0:(sorted[(n-1)/2]+sorted[n/2])/2d,n==0?0:sorted[^1],
            changes.Count==0?double.NaN:changes.Average());
    }
    internal string Summary=>Sent==0?"Недоступно":Received==0?"Нет ICMP-ответов. Узел может их блокировать.":
        $"Медиана {Median:0.#} мс   ·   пик {Max} мс   ·   без ответа {Sent-Received}/{Sent}"+
        (double.IsNaN(Jitter)?"":$"   ·   разброс соседних ответов {Jitter:0.#} мс");
    internal bool Unstable=>Received>0 && (Max-Median>30 || Received<Sent || Jitter>10);
}

internal record LinkTest(string Region,PingSeries Local,PingSeries Remote)
{
    internal static readonly (string name,string code)[] Regions=[("Германия","de"),("Франция","fr"),("Великобритания","gb"),("Бахрейн","bah"),("Израиль","il"),("Мумбаи","mum"),("Токио","tok"),("Вирджиния","va"),("Техас","tx"),("Орегон","or"),("Сан-Паулу","sao"),("Сидней","syd")];
    internal static (string label,IPAddress? gateway) Link() {
        try {
            var links=NetworkInterface.GetAllNetworkInterfaces()
                .Where(x=>x.OperationalStatus==OperationalStatus.Up && x.NetworkInterfaceType is NetworkInterfaceType.Ethernet or NetworkInterfaceType.Wireless80211)
                .Select(x=>(x.NetworkInterfaceType,ip:x.GetIPProperties().GatewayAddresses.Select(g=>g.Address)
                    .FirstOrDefault(ip=>ip.AddressFamily==AddressFamily.InterNetwork && !IPAddress.IsLoopback(ip) && !ip.Equals(IPAddress.Any))))
                .Where(x=>x.ip!=null).ToArray();
            if(links.Length==1) return (links[0].NetworkInterfaceType==NetworkInterfaceType.Wireless80211?"Wi-Fi":"Ethernet",links[0].ip);
            if(links.Length>1) return ("Несколько подключений",null);
        } catch { }
        return ("Шлюз не определён",null);
    }
    static async Task<long?> Measure(IPAddress? address,CancellationToken cancel) {
        if(address==null) return null;
        try {
            using var ping=new Ping();
            var response=await ping.SendPingAsync(address,TimeSpan.FromMilliseconds(850),cancellationToken:cancel);
            return response.Status==IPStatus.Success?response.RoundtripTime:null;
        } catch(PingException){return null;}
    }
    internal static async Task<LinkTest> Run(int selected,CancellationToken cancel,IProgress<string> progress) {
        var (region,code)=Regions[selected];
        var host="ping-"+code+".ds.on.epicgames.com";
        var remote=(await Dns.GetHostAddressesAsync(host,AddressFamily.InterNetwork,cancel)).FirstOrDefault()
            ?? throw new IOException("Не удалось определить узел Epic.");
        var (_,local)=Link();
        var a=new List<long?>();var b=new List<long?>();
        for(int i=1;i<=50;i++) {
            cancel.ThrowIfCancellationRequested();
            progress.Report($"{region}   ·   {i} из 50");
            var delay=Task.Delay(1000,cancel);
            var pair=await Task.WhenAll(Measure(local,cancel),Measure(remote,cancel));
            if(local!=null) a.Add(pair[0]);
            b.Add(pair[1]);
            if(i<50) await delay;
        }
        return new(region,PingSeries.Analyze(a),PingSeries.Analyze(b));
    }
    internal string Conclusion=>Remote.Received==0?"Маршрут до Epic оценить не удалось. Отсутствие ответов само по себе не доказывает потерю игровых пакетов.":
        Local.Unstable && Remote.Unstable?"Скачки на обоих маршрутах. Сначала стоит сравнить подключение по кабелю и Wi-Fi.":
        Remote.Unstable && Local.Received>0?"Скачки заметны до Epic. Сравните с замером без фоновых загрузок и с другим регионом.":
        Remote.Unstable?"До Epic есть скачки или пропуски. Шлюз не дал достаточно данных для локализации причины.":
        "Сильных скачков до Epic в этой серии не видно. Реальные серверы матча могут отличаться.";
}
