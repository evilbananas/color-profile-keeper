using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Application = System.Windows.Application;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Screen = System.Windows.Forms.Screen;
using static ColorProfileKeeper.Native;

namespace ColorProfileKeeper;

/// <summary>The settings window's Identify button: a small label in the corner of one monitor, gone after a few seconds.</summary>
internal static class IdentifyOverlay
{
    private static Window? _current;

    public static void Show(MonitorInfo m, string title)
    {
        _current?.Close();

        var screen = Screen.AllScreens.FirstOrDefault(s => string.Equals(s.DeviceName, m.GdiName, StringComparison.OrdinalIgnoreCase));
        if (screen is null) return;

        var accent = Application.Current.TryFindResource("AccentFillColorDefaultBrush") as Brush ?? Brushes.SteelBlue;
        var onAccent = Application.Current.TryFindResource("TextOnAccentFillColorPrimaryBrush") as Brush ?? Brushes.White;

        var w = new Window
        {
            WindowStyle = WindowStyle.None,
            ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false,
            ShowActivated = false,
            Topmost = true,
            SizeToContent = SizeToContent.WidthAndHeight,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Background = accent,
            Content = new StackPanel
            {
                Margin = new Thickness(32, 20, 40, 24),
                Children =
                {
                    new TextBlock { Text = title, FontSize = 40, FontWeight = FontWeights.SemiBold, Foreground = onAccent },
                    new TextBlock { Text = m.GdiName.Replace(@"\\.\", ""), FontSize = 16, Foreground = onAccent, Opacity = 0.85 },
                },
            },
        };

        // Place it in physical pixels on the target monitor; WPF then rescales it for that monitor's DPI.
        w.SourceInitialized += (_, _) =>
            SetWindowPos(new WindowInteropHelper(w).Handle, IntPtr.Zero, screen.Bounds.Left + 48, screen.Bounds.Top + 48, 0, 0,
                SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);

        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        timer.Tick += (_, _) => w.Close();
        w.MouseLeftButtonUp += (_, _) => w.Close();
        w.Closed += (_, _) => { timer.Stop(); if (_current == w) _current = null; };

        _current = w;
        w.Show();
        timer.Start();
    }
}
