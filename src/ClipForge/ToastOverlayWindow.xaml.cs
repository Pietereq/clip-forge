using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace ClipForge;

public partial class ToastOverlayWindow : Window
{
    private readonly string _clipId;
    private readonly Action<string> _onClicked;
    private readonly DispatcherTimer _dismissTimer;
    private bool _closing;

    public ToastOverlayWindow(string clipId, string gameName, string clipTitle, string? thumbPath, string accentHex, Action<string> onClicked)
    {
        _clipId = clipId;
        _onClicked = onClicked;
        InitializeComponent();

        EyebrowText.Text = Core.Loc.T("ZAPISANO KLIP", "CLIP SAVED");
        HintLabel.Text = Core.Loc.T("Kliknij, aby otworzyć w edytorze", "Click to open in the editor");
        GameNameText.Text = string.IsNullOrWhiteSpace(gameName) ? "" : $"  •  {gameName}";
        ClipTitleText.Text = clipTitle;

        // Apply live accent color cleanly
        try
        {
            var color = (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(accentHex);
            var brush = new SolidColorBrush(color);
            var borderBrush = new SolidColorBrush(System.Windows.Media.Color.FromArgb(110, color.R, color.G, color.B));
            var badgeBg = new SolidColorBrush(System.Windows.Media.Color.FromArgb(38, color.R, color.G, color.B));

            CardBorder.BorderBrush = borderBrush;
            IconBadge.Background = badgeBg;
            IconBadge.BorderBrush = borderBrush;
            BoltPath.Fill = brush;
            EyebrowText.Foreground = brush;
            ProgressFill.Background = brush;
        }
        catch (Exception ignored) { Core.Log.Ignored(ignored); }

        if (!string.IsNullOrEmpty(thumbPath) && File.Exists(thumbPath))
        {
            try
            {
                var bi = new BitmapImage();
                bi.BeginInit();
                bi.CacheOption = BitmapCacheOption.OnLoad;
                bi.UriSource = new Uri(thumbPath);
                bi.EndInit();
                ThumbImage.Source = bi;
                ThumbWrap.Visibility = Visibility.Visible;
            }
            catch (Exception ignored) { Core.Log.Ignored(ignored); }
        }

        // Position top-right of primary work area
        var wa = SystemParameters.WorkArea;
        Left = wa.Right - Width - 14;
        Top = wa.Top + 14;

        _dismissTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4.8) };
        _dismissTimer.Tick += (_, _) => DismissAnimated();
    }

    public void ShowAnimated()
    {
        Opacity = 0;
        Show();

        var easeOut = new CubicEase { EasingMode = EasingMode.EaseOut };
        var backEase = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.22 };

        BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(260)) { EasingFunction = easeOut });
        CardTranslate.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(42, 0, TimeSpan.FromMilliseconds(340)) { EasingFunction = backEase });
        CardScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.92, 1.0, TimeSpan.FromMilliseconds(320)) { EasingFunction = easeOut });
        CardScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.92, 1.0, TimeSpan.FromMilliseconds(320)) { EasingFunction = easeOut });

        ProgressFill.BeginAnimation(WidthProperty, new DoubleAnimation(370, 0, TimeSpan.FromSeconds(4.8)));
        _dismissTimer.Start();
    }

    private void DismissAnimated()
    {
        if (_closing) return;
        _closing = true;
        _dismissTimer.Stop();

        var easeIn = new CubicEase { EasingMode = EasingMode.EaseIn };
        var fade = new DoubleAnimation(Opacity, 0, TimeSpan.FromMilliseconds(220)) { EasingFunction = easeIn };
        fade.Completed += (_, _) => { try { Close(); } catch (Exception ignored) { Core.Log.Ignored(ignored); } };
        BeginAnimation(OpacityProperty, fade);
        CardTranslate.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(0, 32, TimeSpan.FromMilliseconds(220)) { EasingFunction = easeIn });
    }

    public void DismissImmediate()
    {
        _closing = true;
        _dismissTimer.Stop();
        try { Close(); } catch (Exception ignored) { Core.Log.Ignored(ignored); }
    }

    private void Card_MouseEnter(object sender, System.Windows.Input.MouseEventArgs e)
    {
        _dismissTimer.Stop();
        ProgressFill.BeginAnimation(WidthProperty, null);
    }

    private void Card_MouseLeave(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (_closing) return;
        _dismissTimer.Interval = TimeSpan.FromSeconds(2.5);
        _dismissTimer.Start();
        ProgressFill.BeginAnimation(WidthProperty, new DoubleAnimation(ProgressFill.ActualWidth, 0, TimeSpan.FromSeconds(2.5)));
    }

    private void Card_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        DismissImmediate();
        _onClicked(_clipId);
    }
}
