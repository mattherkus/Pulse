using System.Windows;
namespace Pulse;
public partial class App : Application
{
    Mutex? single;
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        single=new Mutex(true,@"Local\PulseDesk-v1",out var first);
        if (!first) { MessageBox.Show("Пульс уже запущен."); Shutdown(); return; }
        DispatcherUnhandledException+=(_,a)=>{
            MessageBox.Show(a.Exception.Message,"Пульс",MessageBoxButton.OK,MessageBoxImage.Warning);
            a.Handled=true;
        };
        MainWindow=new Shell();
        MainWindow.Show();
    }
}
