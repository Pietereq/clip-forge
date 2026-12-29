using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using ClipForge.Core;
using Microsoft.Web.WebView2.Core;

namespace ClipForge;

public partial class MainWindow : Window
{
    // A name reserved by the internet standards: it can never belong to a real site, and requests to it never leave this window
    private const string PageOrigin = "https://clipforge.example";

    private readonly AppBridge _bridge;
    private CoreWebView2Environment? _env;
    private bool _pageReady;
    private bool _suspended;
    private string? _openClipWhenReady;
    private bool _isFullscreen;
    private WindowStyle _prevStyle;
    private WindowState _prevState;

    public MainWindow(AppBridge bridge)
    {
        _bridge = bridge;
        InitializeComponent();
        SourceInitialized += (_, _) => Win32Helpers.EnableDarkTitleBar(new WindowInteropHelper(this).Handle);
        Loaded += OnLoaded;
        IsVisibleChanged += (_, _) => { if (IsVisible) ResumePage(); };
        PreviewKeyDown += OnPreviewKeyDown;
        _bridge.PostToPage = json => Dispatcher.BeginInvoke(() => Post(json));
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        Loaded -= OnLoaded;
        try
        {
            _env = await CoreWebView2Environment.CreateAsync(null, Path.Combine(AppPaths.CacheDir, "webview2"));
            await WebView.EnsureCoreWebView2Async(_env);
            var core = WebView.CoreWebView2;

            core.Settings.IsStatusBarEnabled = false;
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.IsZoomControlEnabled = false;
            core.Settings.AreBrowserAcceleratorKeysEnabled = false;
            core.Settings.AreDevToolsEnabled = AppPaths.IsCustomDataDir;
            core.Settings.IsPasswordAutosaveEnabled = false;
            core.Settings.IsGeneralAutofillEnabled = false;

            core.AddWebResourceRequestedFilter(PageOrigin + "/*", CoreWebView2WebResourceContext.All);
            core.WebResourceRequested += OnPageRequest;
            core.WebMessageReceived += OnPageMessage;
            core.NavigationStarting += (_, a) => KeepInside(a.Uri, () => a.Cancel = true);
            core.FrameNavigationStarting += (_, a) => a.Cancel = true;
            core.NewWindowRequested += (_, a) => { a.Handled = true; OpenInBrowser(a.Uri); };
            core.PermissionRequested += (_, a) => a.State = CoreWebView2PermissionState.Deny;
            core.ProcessFailed += (_, a) =>
            {
                Log.Error("okno", $"Proces okna przestał działać ({a.ProcessFailedKind})");
                _pageReady = false;
                if (a.ProcessFailedKind == CoreWebView2ProcessFailedKind.RenderProcessExited) core.Reload();
            };
            core.ContainsFullScreenElementChanged += (_, _) => SetFullscreen(core.ContainsFullScreenElement);

            core.Navigate(PageOrigin + "/");
        }
        catch (Exception ex)
        {
            Log.Error("okno", "Nie udało się uruchomić WebView2", ex);
            System.Windows.MessageBox.Show(Loc.T("Nie udało się uruchomić WebView2:", "WebView2 could not be started:") + "\n" + ex.Message, "Clip Forge", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    /// <summary>The page's requests end here. The work runs in the background, the answer returns on the window's thread.</summary>
    private async void OnPageRequest(object? sender, CoreWebView2WebResourceRequestedEventArgs e)
    {
        var deferral = e.GetDeferral();
        try
        {
            string? range = e.Request.Headers.Contains("Range") ? e.Request.Headers.GetHeader("Range") : null;
            byte[]? body = null;
            if (e.Request.Content is { } content)
            {
                using var ms = new MemoryStream();
                content.CopyTo(ms);
                body = ms.ToArray();
            }
            var req = new BridgeRequest(e.Request.Method, new Uri(e.Request.Uri), range, body);
            var res = await Task.Run(() => _bridge.HandleAsync(req));
            e.Response = _env!.CreateWebResourceResponse(new MemoryStream(res.Body), res.StatusCode, res.ReasonPhrase, res.HeaderText());
        }
        catch (Exception ex)
        {
            Log.Error("okno", "Nie udało się odpowiedzieć oknu", ex);
        }
        finally
        {
            try { deferral.Complete(); }
            catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException) { /* the window closed in the meantime */ }
        }
    }

    private void OnPageMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (!e.Source.StartsWith(PageOrigin + "/", StringComparison.Ordinal) || !e.WebMessageAsJson.Contains("\"ready\"", StringComparison.Ordinal)) return;
        _pageReady = true;
        if (_openClipWhenReady is not { } id) return;
        _openClipWhenReady = null;
        OpenClip(id);
    }

    private void Post(string json)
    {
        // While suspended nothing is delivered; the page reloads its data when the window comes back
        if (!_pageReady || _suspended) return;
        try { WebView.CoreWebView2?.PostWebMessageAsJson(json); }
        catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException or System.Runtime.InteropServices.COMException) { Log.WarnThrottled("okno", "Wiadomość nie dotarła do okna", ex); }
    }

    public void OpenClip(string clipId)
    {
        if (!_pageReady) { _openClipWhenReady = clipId; return; }
        Post(System.Text.Json.JsonSerializer.Serialize(new { type = "open_clip", clip_id = clipId }));
    }

    private static void KeepInside(string uri, Action cancel)
    {
        if (uri.StartsWith(PageOrigin + "/", StringComparison.Ordinal)) return;
        cancel();
        OpenInBrowser(uri);
    }

    private static void OpenInBrowser(string uri)
    {
        if (!Uri.TryCreate(uri, UriKind.Absolute, out var u) || u.Scheme is not ("https" or "http")) return;
        try { Process.Start(new ProcessStartInfo(u.AbsoluteUri) { UseShellExecute = true })?.Dispose(); }
        catch (Win32Exception ex) { Log.Warn("okno", "Nie udało się otworzyć przeglądarki", ex); }
    }

    private void OnPreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key != Key.F11) return;
        SetFullscreen(!_isFullscreen);
        e.Handled = true;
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
        base.OnClosing(e);
        var app = (App)System.Windows.Application.Current;
        if (app.IsExiting) return;

        e.Cancel = true;
        // Closing must never cut a recording, the Replay buffer or an export short
        if (ConfigStore.Load().CloseToTray || _bridge.Recorder.IsActive || _bridge.Jobs.HasActive)
        {
            Hide();
            app.ShowTrayHintOnce();
            _ = SuspendPageLater();
            return;
        }
        app.ExitApp();
    }

    /// <summary>A hidden page can sleep, which frees about 150-250 MB of memory.</summary>
    private async Task SuspendPageLater()
    {
        await Task.Delay(1200);
        if (IsVisible || _suspended || WebView.CoreWebView2 == null) return;
        try
        {
            _suspended = true;
            bool ok = await WebView.CoreWebView2.TrySuspendAsync();
            if (!ok || IsVisible) ResumePage();
        }
        catch (Exception ex)
        {
            _suspended = false;
            Log.Warn("okno", "Nie udało się uśpić okna", ex);
        }
    }

    private void ResumePage()
    {
        if (!_suspended) return;
        _suspended = false;
        try { WebView.CoreWebView2?.Resume(); }
        catch (Exception ex) { Log.Warn("okno", "Nie udało się wybudzić okna", ex); }
        Post("{\"type\":\"resync\"}");
    }
}
