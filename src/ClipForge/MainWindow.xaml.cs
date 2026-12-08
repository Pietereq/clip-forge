using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using ClipForge.Core;
using Microsoft.Web.WebView2.Core;

namespace ClipForge;

public partial class MainWindow : Window
{
    private readonly LocalServer _server;
    private bool _isFullscreen;
    private WindowStyle _prevStyle;
    private WindowState _prevState;

    public MainWindow(LocalServer server)
    {
        _server = server;
        InitializeComponent();
        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            Win32Helpers.EnableDarkTitleBar(hwnd);
        };
        Loaded += OnLoaded;
        PreviewKeyDown += OnPreviewKeyDown;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        try
        {
            string userDataDir = Path.Combine(AppPaths.CacheDir, "webview2");
            var env = await CoreWebView2Environment.CreateAsync(null, userDataDir);
            await WebView.EnsureCoreWebView2Async(env);

            WebView.CoreWebView2.Settings.IsStatusBarEnabled = false;
            WebView.CoreWebView2.Settings.AreDefaultContextMenusEnabled = false;
            WebView.CoreWebView2.Settings.IsZoomControlEnabled = false;
            WebView.CoreWebView2.ContainsFullScreenElementChanged += (_, _) =>
            {
                Dispatcher.Invoke(() => SetFullscreen(WebView.CoreWebView2.ContainsFullScreenElement));
            };

            WebView.Source = new Uri(_server.BaseUrl);
        }
        catch (Exception ex)
        {
            System.Windows.MessageBox.Show($"Nie udało się uruchomić WebView2:\n{ex.Message}", "Clip Forge", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void OnPreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.F11)
        {
            SetFullscreen(!_isFullscreen);
            e.Handled = true;
        }
    }

    private void SetFullscreen(bool enable)
    {
        if (enable == _isFullscreen) return;
        _isFullscreen = enable;
        if (enable)
        {
            _prevStyle = WindowStyle;
            _prevState = WindowState;
            WindowStyle = WindowStyle.None;
            WindowState = WindowState.Maximized;
        }
        else
        {
            WindowStyle = _prevStyle;
            WindowState = _prevState;
        }
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        // Keep running in System Tray when Replay Buffer or Recording is active
        if (_server.Recorder.IsReplayActive)
        {
            e.Cancel = true;
            Hide();
            // Suspend WebView2 Chromium renderer while hidden in System Tray to save ~150-250 MB RAM!
            _ = Task.Run(async () =>
            {
                await Task.Delay(1200);
                Dispatcher.Invoke(async () =>
                {
                    try
                    {
                        if (!IsVisible && WebView.CoreWebView2 != null)
                            await WebView.CoreWebView2.TrySuspendAsync();
                    }
                    catch { }
                });
            });
            return;
        }
        base.OnClosing(e);
        ((App)System.Windows.Application.Current).ExitApp();
    }
}
