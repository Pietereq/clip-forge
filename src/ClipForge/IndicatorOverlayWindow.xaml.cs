using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace ClipForge;

public partial class IndicatorOverlayWindow : Window
{
    private const int GWL_EXSTYLE = -20;
    private const int WS_EX_TRANSPARENT = 0x00000020;
    private const int WS_EX_TOOLWINDOW = 0x00000080;
    private const int WS_EX_NOACTIVATE = 0x08000000;

    [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr hwnd, int index);
    [DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr hwnd, int index, int newStyle);

    public IndicatorOverlayWindow()
    {
        InitializeComponent();
        SourceInitialized += (_, _) =>
        {
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            int ex = GetWindowLong(hwnd, GWL_EXSTYLE);
            SetWindowLong(hwnd, GWL_EXSTYLE, ex | WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE);
            PositionTopRight();
        };
    }

    private void PositionTopRight()
    {
        var wa = SystemParameters.PrimaryScreenWidth;
        Left = Math.Max(8, wa - Width - 14);
        Top = 14;
    }

    public void UpdateState(string mode, bool pausedDrm, bool enabled)
    {
        if (!enabled || mode == "idle")
        {
            if (IsVisible) Hide();
            return;
        }

        if (pausedDrm)
        {
            Dot.Fill = new SolidColorBrush(System.Windows.Media.Color.FromRgb(245, 158, 11));
            Label.Text = Core.Loc.T("PAUZA", "PAUSED");
        }
        else if (mode == "recording")
        {
            Dot.Fill = new SolidColorBrush(System.Windows.Media.Color.FromRgb(239, 68, 68));
            Label.Text = "REC";
        }
        else
        {
            Dot.Fill = new SolidColorBrush(System.Windows.Media.Color.FromRgb(16, 185, 129));
            Label.Text = "REPLAY";
        }

        PositionTopRight();
        if (!IsVisible) Show();
    }
}
