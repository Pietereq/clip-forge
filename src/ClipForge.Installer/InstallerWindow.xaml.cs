using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Microsoft.Win32;

namespace ClipForge.Installer;

public partial class InstallerWindow : Window
{
    private readonly bool _isUpdate;
    private bool _installing;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int val, int sz);

    public InstallerWindow(string? updateDir = null)
    {
        InitializeComponent();
        SourceInitialized += (_, _) =>
        {
            try
            {
                int dark = 1;
                DwmSetWindowAttribute(new WindowInteropHelper(this).Handle, 20, ref dark, sizeof(int));
            }
            catch { }
        };

        VersionText.Text = "v" + InstallerLogic.Version;
        string defaultDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ClipForge");
        string cleanUpdate = (updateDir ?? "").Trim().Trim('"').TrimEnd('\\', '/');
        PathBox.Text = string.IsNullOrWhiteSpace(cleanUpdate) ? defaultDir : cleanUpdate;

        if (!string.IsNullOrWhiteSpace(cleanUpdate))
        {
            _isUpdate = true;
            SubtitleText.Text = $"Aktualizacja istniejącej instalacji Clip Forge do wersji v{InstallerLogic.Version}";
            InstallBtn.Content = "Zaktualizuj teraz";
            Loaded += (_, _) => StartInstall();
        }
    }

    private void BrowseBtn_Click(object sender, RoutedEventArgs e)
    {
        using var dlg = new System.Windows.Forms.FolderBrowserDialog
        {
            Description = "Wybierz folder instalacji Clip Forge",
            UseDescriptionForTitle = true,
            SelectedPath = PathBox.Text
        };
        if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK)
            PathBox.Text = dlg.SelectedPath;
    }

    private void CancelBtn_Click(object sender, RoutedEventArgs e) => Close();

    private void InstallBtn_Click(object sender, RoutedEventArgs e) => StartInstall();

    private async void StartInstall()
    {
        if (_installing) return;
        _installing = true;
        InstallBtn.IsEnabled = false;
        BrowseBtn.IsEnabled = false;
        PathBox.IsEnabled = false;
        ProgressPanel.Visibility = Visibility.Visible;

        string targetDir = PathBox.Text.Trim().Trim('"').TrimEnd('\\', '/');
        bool desktop = ChkDesktop.IsChecked == true;
        bool startMenu = ChkStartMenu.IsChecked == true;
        bool autostart = ChkAutostart.IsChecked == true;
        bool launch = ChkLaunch.IsChecked == true;

        try
        {
            await Task.Run(() => InstallerLogic.Install(
                targetDir, desktop, startMenu, autostart,
                (pct, msg) => Dispatcher.Invoke(() =>
                {
                    InstallProgress.Value = pct;
                    PctText.Text = $"{(int)pct}%";
                    StatusText.Text = msg;
                })
            ));

            StatusText.Text = _isUpdate ? "Aktualizacja zakończona!" : "Instalacja zakończona pomyślnie!";
            InstallProgress.Value = 100;
            PctText.Text = "100%";

            if (launch)
            {
                string exe = Path.Combine(targetDir, "ClipForge.exe");
                if (File.Exists(exe))
                    Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true, WorkingDirectory = targetDir });
            }

            await Task.Delay(500);
            Close();
        }
        catch (Exception ex)
        {
            System.Windows.MessageBox.Show($"Błąd podczas instalacji:\n{ex.Message}", "Clip Forge Setup", MessageBoxButton.OK, MessageBoxImage.Error);
            _installing = false;
            InstallBtn.IsEnabled = true;
            BrowseBtn.IsEnabled = true;
            PathBox.IsEnabled = true;
        }
    }
}

public static class InstallerLogic
{
    private const string UninstallRegPath = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\ClipForge";
    /// <summary>Taken from the project file, so the number is kept in one place.</summary>
    public static string Version => typeof(InstallerLogic).Assembly.GetName().Version?.ToString(3) ?? "";

    private const string RunRegPath = @"Software\Microsoft\Windows\CurrentVersion\Run";

    public static void Install(string targetDir, bool createDesktop, bool createStartMenu, bool autostart, Action<double, string> onProgress)
    {
        targetDir = targetDir.Trim().Trim('"').TrimEnd('\\', '/');
        string fullTarget = Path.GetFullPath(targetDir);

        onProgress(5, "Zamykanie aktywnych procesów Clip Forge i FFmpeg...");
        StopProcessesInDir(fullTarget);
        Thread.Sleep(400);

        Directory.CreateDirectory(fullTarget);
        onProgress(15, "Wypakowywanie ClipForge.exe, UI i FFmpeg...");

        using var payloadStream = typeof(InstallerLogic).Assembly.GetManifestResourceStream("ClipForge.payload.zip")
            ?? throw new InvalidOperationException("Brak wbudowanego pakietu payload.zip w instalatorze");

        using var archive = new ZipArchive(payloadStream, ZipArchiveMode.Read);
        int total = Math.Max(archive.Entries.Count, 1);
        int done = 0;

        foreach (var entry in archive.Entries)
        {
            string dest = Path.GetFullPath(Path.Combine(fullTarget, entry.FullName));
            if (!dest.StartsWith(fullTarget, StringComparison.OrdinalIgnoreCase)) continue;

            if (string.IsNullOrEmpty(entry.Name))
            {
                Directory.CreateDirectory(dest);
            }
            else
            {
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);

                // Skip rewriting identical ffmpeg.exe during updates
                if (entry.Name.Equals("ffmpeg.exe", StringComparison.OrdinalIgnoreCase) &&
                    File.Exists(dest) && new FileInfo(dest).Length == entry.Length)
                {
                    done++;
                    continue;
                }

                ExtractWithRetry(entry, dest, fullTarget);
            }
            done++;
            double pct = 15.0 + (done * 70.0 / total);
            onProgress(pct, $"Kopiowanie: {entry.Name}");
        }

        // Up to 2.5.1 the whole interface was in this file
        try { File.Delete(Path.Combine(fullTarget, "web", "app.js")); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }

        // Copy installer itself as Uninstaller helper
        string uninstaller = Path.Combine(targetDir, "Uninstall-ClipForge.exe");
        string? selfExe = Environment.ProcessPath;
        if (!string.IsNullOrEmpty(selfExe) && File.Exists(selfExe) && !string.Equals(Path.GetFullPath(selfExe), Path.GetFullPath(uninstaller), StringComparison.OrdinalIgnoreCase))
        {
            try { File.Copy(selfExe, uninstaller, overwrite: true); } catch { }
        }

        string appExe = Path.Combine(targetDir, "ClipForge.exe");
        onProgress(90, "Tworzenie skrótów z ikoną Clip Forge...");

        if (createDesktop)
        {
            string desk = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            CreateShortcut(Path.Combine(desk, "Clip Forge.lnk"), appExe, targetDir);
        }

        if (createStartMenu)
        {
            string sm = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "Clip Forge");
            Directory.CreateDirectory(sm);
            CreateShortcut(Path.Combine(sm, "Clip Forge.lnk"), appExe, targetDir);
        }

        if (autostart)
        {
            using var rk = Registry.CurrentUser.OpenSubKey(RunRegPath, writable: true);
            rk?.SetValue("ClipForge", $"\"{appExe}\" --minimized", RegistryValueKind.String);
        }

        onProgress(96, "Rejestracja w systemie Windows...");
        RegisterUninstall(targetDir, appExe, uninstaller);
        onProgress(100, "Gotowe!");
    }

    private static void StopProcessesInDir(string fullTargetDir)
    {
        foreach (var p in Process.GetProcessesByName("ClipForge"))
        {
            try { p.Kill(true); p.WaitForExit(3000); } catch { }
        }
        foreach (var p in Process.GetProcessesByName("ffmpeg"))
        {
            try
            {
                string? exePath = p.MainModule?.FileName;
                if (!string.IsNullOrEmpty(exePath) &&
                    Path.GetFullPath(exePath).StartsWith(fullTargetDir, StringComparison.OrdinalIgnoreCase))
                {
                    p.Kill(true);
                    p.WaitForExit(3000);
                }
            }
            catch { }
        }
    }

    private static void ExtractWithRetry(ZipArchiveEntry entry, string dest, string fullTargetDir)
    {
        for (int attempt = 1; attempt <= 10; attempt++)
        {
            try
            {
                entry.ExtractToFile(dest, overwrite: true);
                return;
            }
            catch (IOException) when (attempt < 10)
            {
                StopProcessesInDir(fullTargetDir);
                Thread.Sleep(250);
            }
        }
        entry.ExtractToFile(dest, overwrite: true);
    }

    private static void CreateShortcut(string lnkPath, string targetExe, string workDir)
    {
        try
        {
            Type? shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType == null) return;
            dynamic shell = Activator.CreateInstance(shellType)!;
            dynamic shortcut = shell.CreateShortcut(lnkPath);
            shortcut.TargetPath = targetExe;
            shortcut.WorkingDirectory = workDir;
            shortcut.IconLocation = $"{targetExe},0";
            shortcut.Description = "Clip Forge — Menedżer klipów z gier i kompresor Discord 10 MB";
            shortcut.Save();
        }
        catch { }
    }

    private static void RegisterUninstall(string installDir, string appExe, string uninstallerExe)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(UninstallRegPath);
            key.SetValue("DisplayName", "Clip Forge");
            key.SetValue("DisplayVersion", Version);
            key.SetValue("Publisher", "Pietereq");
            key.SetValue("InstallLocation", installDir);
            key.SetValue("DisplayIcon", $"{appExe},0");
            key.SetValue("UninstallString", $"\"{uninstallerExe}\" --uninstall");
            key.SetValue("URLInfoAbout", "https://github.com/Pietereq/clip-forge");
            key.SetValue("NoModify", 1, RegistryValueKind.DWord);
            key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
        }
        catch { }
    }

    public static void RunUninstallInteractive()
    {
        var res = System.Windows.MessageBox.Show(
            "Czy na pewno chcesz odinstalować aplikację Clip Forge?\n(Twoje nagrania wideo pozostaną nietknięte.)",
            "Odinstaluj Clip Forge",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);
        if (res != MessageBoxResult.Yes) return;

        foreach (var p in Process.GetProcessesByName("ClipForge"))
        {
            try { p.Kill(true); p.WaitForExit(3000); } catch { }
        }

        string? installDir = null;
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(UninstallRegPath);
            installDir = k?.GetValue("InstallLocation") as string;
        }
        catch { }

        try { Registry.CurrentUser.DeleteSubKeyTree(UninstallRegPath, throwOnMissingSubKey: false); } catch { }
        try
        {
            using var rk = Registry.CurrentUser.OpenSubKey(RunRegPath, writable: true);
            rk?.DeleteValue("ClipForge", throwOnMissingValue: false);
        }
        catch { }

        try { File.Delete(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "Clip Forge.lnk")); } catch { }
        try
        {
            string sm = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "Clip Forge");
            if (Directory.Exists(sm)) Directory.Delete(sm, true);
        }
        catch { }

        if (!string.IsNullOrEmpty(installDir) && Directory.Exists(installDir))
        {
            try { File.Delete(Path.Combine(installDir, "ClipForge.exe")); } catch { }
            try { if (Directory.Exists(Path.Combine(installDir, "web"))) Directory.Delete(Path.Combine(installDir, "web"), true); } catch { }
            try { if (Directory.Exists(Path.Combine(installDir, "bin"))) Directory.Delete(Path.Combine(installDir, "bin"), true); } catch { }
        }

        System.Windows.MessageBox.Show("Clip Forge został odinstalowany.", "Clip Forge", MessageBoxButton.OK, MessageBoxImage.Information);
    }
}
