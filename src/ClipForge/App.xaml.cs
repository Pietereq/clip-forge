using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows;
using ClipForge.Core;

namespace ClipForge;

public partial class App : System.Windows.Application
{
    private Mutex? _singleInstanceMutex;
    private LocalServer? _server;
    private GlobalHotkeyManager? _hotkey;
    private MainWindow? _mainWindow;
    private System.Windows.Forms.NotifyIcon? _trayIcon;
    private ToastOverlayWindow? _activeToast;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _singleInstanceMutex = new Mutex(true, "ClipForge_SingleInstance_Mutex_v2", out bool isNew);
        if (!isNew)
        {
            Shutdown();
            return;
        }

        bool launchedMinimized = e.Args.Any(a => string.Equals(a, "--minimized", StringComparison.OrdinalIgnoreCase));

        _server = new LocalServer();
        _server.OnShowNativeToast = (clipId, gameName, thumbPath, title, accentHex) =>
        {
            Dispatcher.Invoke(() => ShowClipToast(clipId, gameName, thumbPath, title, accentHex));
        };

        _hotkey = new GlobalHotkeyManager(() =>
        {
            if (_server != null && _server.Recorder.IsReplayActive)
            {
                try { _server.Recorder.SaveReplayClip(); } catch { }
            }
        });
        _server.OnHotkeyChanged = hk => _hotkey.Start(hk);

        var cfg = ConfigStore.Load();
        _hotkey.Start(cfg.Recorder.Hotkey);
        _server.Start();

        SetupTrayIcon();

        _mainWindow = new MainWindow(_server);
        if (!launchedMinimized)
        {
            _mainWindow.Show();
        }
        else if (cfg.StartMinimizedReplay)
        {
            // Silently start Instant Replay buffer in background when launched at Windows startup
            Task.Run(async () =>
            {
                await Task.Delay(1800);
                try { _server.Recorder.Start("replay", cfg.Recorder); } catch { }
            });
        }
    }

    private void SetupTrayIcon()
    {
        var menu = new System.Windows.Forms.ContextMenuStrip();
        menu.Items.Add("Otwórz Clip Forge", null, (_, _) => BringMainWindowToFront());
        menu.Items.Add("Włącz / Zatrzymaj bufor Replay", null, (_, _) =>
        {
            if (_server == null) return;
            Task.Run(() =>
            {
                try
                {
                    if (_server.Recorder.IsReplayActive) _server.Recorder.Stop();
                    else _server.Recorder.Start("replay", ConfigStore.Load().Recorder);
                }
                catch { }
            });
        });
        menu.Items.Add("Zapisz klip z bufora Replay", null, (_, _) =>
        {
            if (_server != null && _server.Recorder.IsReplayActive)
            {
                try { _server.Recorder.SaveReplayClip(); } catch { }
            }
        });
        menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
        menu.Items.Add("Zakończ Clip Forge", null, (_, _) => ExitApp());

        _trayIcon = new System.Windows.Forms.NotifyIcon
        {
            Text = "Clip Forge",
            Icon = CreateAppIcon(),
            Visible = true,
            ContextMenuStrip = menu
        };
        _trayIcon.DoubleClick += (_, _) => BringMainWindowToFront();
    }

    public void BringMainWindowToFront(string? openClipId = null)
    {
        Dispatcher.Invoke(() =>
        {
            if (_mainWindow == null) return;
            if (!_mainWindow.IsVisible) _mainWindow.Show();
            if (_mainWindow.WindowState == WindowState.Minimized)
                _mainWindow.WindowState = WindowState.Normal;
            _mainWindow.Activate();
            _mainWindow.Topmost = true;
            _mainWindow.Topmost = false;
            _mainWindow.Focus();

            if (!string.IsNullOrEmpty(openClipId))
                _server?.Broadcast(new { type = "open_clip", clip_id = openClipId });
        });
    }

    private void ShowClipToast(string clipId, string gameName, string? thumbPath, string title, string accentHex)
    {
        try { _activeToast?.DismissImmediate(); } catch { }
        _activeToast = new ToastOverlayWindow(
            clipId: clipId,
            gameName: gameName,
            clipTitle: title,
            thumbPath: thumbPath,
            accentHex: accentHex,
            onClicked: cid => BringMainWindowToFront(cid)
        );
        _activeToast.ShowAnimated();
    }

    public void ExitApp()
    {
        try { _activeToast?.DismissImmediate(); } catch { }
        if (_trayIcon != null) { _trayIcon.Visible = false; _trayIcon.Dispose(); _trayIcon = null; }
        _hotkey?.Dispose();
        _server?.Dispose();
        _singleInstanceMutex?.Dispose();
        Shutdown();
    }

    private static Icon CreateAppIcon()
    {
        try
        {
            using var stream = typeof(App).Assembly.GetManifestResourceStream("ClipForge.ico");
            if (stream != null) return new Icon(stream);
        }
        catch { }

        try
        {
            string? exe = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(exe))
            {
                var exIcon = Icon.ExtractAssociatedIcon(exe);
                if (exIcon != null) return exIcon;
            }
        }
        catch { }

        return SystemIcons.Application;
    }
}
