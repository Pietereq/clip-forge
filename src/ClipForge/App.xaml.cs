using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows;
using ClipForge.Core;

namespace ClipForge;

public partial class App : System.Windows.Application
{
    private Mutex? _singleInstanceMutex;
    private EventWaitHandle? _showSignal;
    private AppBridge? _bridge;
    private GlobalHotkeyManager? _hotkey;
    private MainWindow? _mainWindow;
    private System.Windows.Forms.NotifyIcon? _trayIcon;
    private ToastOverlayWindow? _activeToast;
    private IndicatorOverlayWindow? _indicatorWindow;

    public bool IsExiting { get; private set; }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(int processId);

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        bool launchedMinimized = e.Args.Any(a => string.Equals(a, "--minimized", StringComparison.OrdinalIgnoreCase));

        _singleInstanceMutex = new Mutex(true, AppPaths.InstanceName, out bool isNew);
        _showSignal = new EventWaitHandle(false, EventResetMode.AutoReset, AppPaths.InstanceName + "_Show");
        if (!isNew)
        {
            // Already running, maybe hidden in the tray: ask that copy to show its window
            if (!launchedMinimized)
            {
                AllowSetForegroundWindow(-1);
                _showSignal.Set();
            }
            Shutdown();
            return;
        }

        DispatcherUnhandledException += (_, a) =>
        {
            Log.Error("program", "Nieobsłużony błąd", a.Exception);
            a.Handled = true;
        };
        AppDomain.CurrentDomain.UnhandledException += (_, a) => Log.Error("program", "Program został przerwany błędem", a.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, a) => { Log.Error("program", "Błąd zadania w tle", a.Exception); a.SetObserved(); };
        Log.Info("program", $"Start Clip Forge {UpdateService.CurrentVersion}");

        var cfg = ConfigStore.Load();
        Loc.English = cfg.UiLanguage == "en";

        // Events never wait for the window thread (BeginInvoke): it may itself be waiting for the recorder
        _bridge = new AppBridge
        {
            OnShowNativeToast = (clipId, gameName, thumbPath, title, accentHex) =>
                Dispatcher.BeginInvoke(() => ShowClipToast(clipId, gameName, thumbPath, title, accentHex)),
            OnRecorderStateChanged = st => Dispatcher.BeginInvoke(() => UpdateIndicatorOverlay(st)),
            OnHotkeysChanged = ApplyAllHotkeys,
            OnLanguageChanged = lang => Dispatcher.BeginInvoke(() =>
            {
                Loc.English = lang == "en";
                if (_trayIcon != null) _trayIcon.ContextMenuStrip = BuildTrayMenu();
            })
        };

        _hotkey = new GlobalHotkeyManager();
        ApplyAllHotkeys(cfg.Recorder);
        SetupTrayIcon();
        _mainWindow = new MainWindow(_bridge);
        _bridge.Start();

        var signal = _showSignal;
        new Thread(() =>
        {
            while (true)
            {
                try { signal.WaitOne(); }
                catch (ObjectDisposedException) { return; }
                if (IsExiting) return;
                Dispatcher.BeginInvoke(() => BringMainWindowToFront());
            }
        }) { IsBackground = true, Name = "ShowSignal" }.Start();

        if (!launchedMinimized) _mainWindow.Show();
        else if (cfg.StartMinimizedReplay && !cfg.Recorder.AutoRecordGamesOnly)
        {
            // Started together with Windows: the buffer begins quietly in the background
            Task.Run(async () =>
            {
                await Task.Delay(1800);
                StartReplay();
            });
        }
    }

    protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
    {
        base.OnSessionEnding(e);
        ExitApp(ask: false);
    }

    private void StartReplay()
    {
        try { _bridge?.Recorder.Start("replay", ConfigStore.Load().Recorder); }
        catch (Exception ex)
        {
            Log.Error("nagrywanie", "Bufor Replay nie wystartował", ex);
            Win32Helpers.PlayErrorAlertSound();
            Notify(Loc.T("Bufor Replay nie wystartował", "The Replay buffer did not start"), ex.Message);
        }
    }

    private void Notify(string title, string text) =>
        Dispatcher.BeginInvoke(() => _trayIcon?.ShowBalloonTip(5000, title, string.IsNullOrWhiteSpace(text) ? " " : text, System.Windows.Forms.ToolTipIcon.Warning));

    private void ApplyAllHotkeys(RecorderConfig rec)
    {
        if (_hotkey == null) return;
        var list = new List<(string Spec, Action Handler)>();
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Add(string spec, Action handler)
        {
            if (!string.IsNullOrWhiteSpace(spec) && used.Add(spec)) list.Add((spec, handler));
        }

        int shortSeconds = Math.Clamp(rec.SecondaryBufferSeconds, 10, 7200);
        Add(rec.Hotkey, () => SaveReplay(null));
        Add(rec.SecondaryHotkey, () => SaveReplay(shortSeconds));
        Add(rec.MarkerHotkey, () => { if (_bridge?.Recorder.IsActive == true) _bridge.Recorder.AddMarker(); });
        _hotkey.StartBindings(list);
    }

    private void SaveReplay(int? seconds)
    {
        if (_bridge == null) return;
        if (!_bridge.Recorder.IsReplayActive)
        {
            Win32Helpers.PlayErrorAlertSound();
            Notify(Loc.T("Nie zapisano klipu", "Clip not saved"), Loc.T("Bufor Replay jest wyłączony", "The Replay buffer is off"));
            return;
        }
        string? error = _bridge.SaveReplay(seconds, out _, out _);
        if (error != null) Notify(Loc.T("Nie zapisano klipu", "Clip not saved"), error);
    }

    private void UpdateIndicatorOverlay(object st)
    {
        try
        {
            var cfg = ConfigStore.Load();
            bool enabled = cfg.Recorder.InGameIndicator;
            string json = System.Text.Json.JsonSerializer.Serialize(st);
            using var doc = System.Text.Json.JsonDocument.Parse(json);
            string mode = doc.RootElement.TryGetProperty("mode", out var m) ? m.GetString() ?? "idle" : "idle";
            bool pausedDrm = doc.RootElement.TryGetProperty("paused_drm", out var p) && p.GetBoolean();

            if (!enabled || (mode == "idle" && !pausedDrm))
            {
                _indicatorWindow?.Hide();
                return;
            }
            _indicatorWindow ??= new IndicatorOverlayWindow();
            _indicatorWindow.UpdateState(mode, pausedDrm, enabled);
        }
        catch (Exception ignored) { Log.Ignored(ignored); }
    }

    private System.Windows.Forms.ContextMenuStrip BuildTrayMenu()
    {
        var menu = new System.Windows.Forms.ContextMenuStrip();
        menu.Items.Add(Loc.T("Otwórz Clip Forge", "Open Clip Forge"), null, (_, _) => BringMainWindowToFront());
        menu.Items.Add(Loc.T("Włącz / Zatrzymaj bufor Replay", "Start / Stop Replay buffer"), null, (_, _) => Task.Run(() =>
        {
            if (_bridge == null) return;
            if (_bridge.Recorder.IsReplayActive) _bridge.Recorder.Stop();
            else StartReplay();
        }));
        menu.Items.Add(Loc.T("Zapisz klip z bufora Replay", "Save clip from Replay buffer"), null, (_, _) => Task.Run(() => SaveReplay(null)));
        menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
        menu.Items.Add(Loc.T("Zakończ Clip Forge", "Quit Clip Forge"), null, (_, _) => ExitApp());
        return menu;
    }

    private void SetupTrayIcon()
    {
        _trayIcon = new System.Windows.Forms.NotifyIcon
        {
            Text = "Clip Forge",
            Icon = CreateAppIcon(),
            Visible = true,
            ContextMenuStrip = BuildTrayMenu()
        };
        _trayIcon.DoubleClick += (_, _) => BringMainWindowToFront();
    }

    public void ShowTrayHintOnce()
    {
        if (ConfigStore.Load().TrayHintShown) return;
        ConfigStore.Update(c => c.TrayHintShown = true);
        _trayIcon?.ShowBalloonTip(6000, Loc.T("Clip Forge działa dalej", "Clip Forge is still running"),
            Loc.T("Ikona jest obok zegara. Aby wyłączyć program, kliknij ją prawym przyciskiem i wybierz „Zakończ”.",
                  "Its icon is next to the clock. To quit, right-click it and choose “Quit”."), System.Windows.Forms.ToolTipIcon.Info);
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

            if (!string.IsNullOrEmpty(openClipId)) _mainWindow.OpenClip(openClipId);
        });
    }

    private void ShowClipToast(string clipId, string gameName, string? thumbPath, string title, string accentHex)
    {
        try { _activeToast?.DismissImmediate(); } catch (Exception ignored) { Log.Ignored(ignored); }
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

    public void ExitApp(bool ask = true)
    {
        if (IsExiting) return;
        if (ask && _bridge?.Jobs.HasActive == true)
        {
            var answer = System.Windows.MessageBox.Show(
                Loc.T("Trwa eksport. Zakończyć program i go przerwać?", "An export is running. Quit and cancel it?"),
                "Clip Forge", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No);
            if (answer != MessageBoxResult.Yes) return;
        }
        IsExiting = true;
        _mainWindow?.Hide();
        _activeToast?.DismissImmediate();
        _indicatorWindow?.Close();
        if (_trayIcon != null) { _trayIcon.Visible = false; _trayIcon.Dispose(); _trayIcon = null; }
        _hotkey?.Dispose();
        _bridge?.Dispose();
        _showSignal?.Set(); // lets the waiting thread end
        _singleInstanceMutex?.Dispose();
        Log.Info("program", "Zamknięto");
        Shutdown();
    }

    private static Icon CreateAppIcon()
    {
        try
        {
            using var stream = typeof(App).Assembly.GetManifestResourceStream("ClipForge.ico");
            if (stream != null) return new Icon(stream);
        }
        catch (Exception ignored) { Log.Ignored(ignored); }

        try
        {
            string? exe = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(exe))
            {
                var exIcon = Icon.ExtractAssociatedIcon(exe);
                if (exIcon != null) return exIcon;
            }
        }
        catch (Exception ignored) { Log.Ignored(ignored); }

        return SystemIcons.Application;
    }
}
