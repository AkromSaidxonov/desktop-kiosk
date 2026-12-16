using System.Windows;

namespace Kiosk.Shell;

public partial class App : Application
{
    private Mutex? _single;

    protected override void OnStartup(StartupEventArgs e)
    {
        // Sessiyada bitta nusxa: Windows (Winlogon Shell) va agent bir vaqtda ishga tushirishi mumkin.
        _single = new Mutex(initiallyOwned: true, @"Local\TimKioskShell", out var createdNew);
        if (!createdNew)
        {
            Shutdown();
            return;
        }
        base.OnStartup(e);
        Theme.Apply();
        MainWindow = new MainWindow();
        MainWindow.Show();
    }
}
