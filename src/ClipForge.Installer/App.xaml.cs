using System.Windows;

namespace ClipForge.Installer;

public partial class App : System.Windows.Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        string? updateDir = null;
        bool uninstallMode = false;

        for (int i = 0; i < e.Args.Length; i++)
        {
            if (string.Equals(e.Args[i], "--update", StringComparison.OrdinalIgnoreCase) && i + 1 < e.Args.Length)
                updateDir = e.Args[i + 1].Trim().Trim('"').TrimEnd('\\', '/');
            else if (string.Equals(e.Args[i], "--uninstall", StringComparison.OrdinalIgnoreCase))
                uninstallMode = true;
        }

        if (uninstallMode)
        {
            InstallerLogic.RunUninstallInteractive();
            Shutdown();
            return;
        }

        var win = new InstallerWindow(updateDir);
        win.Show();
    }
}
