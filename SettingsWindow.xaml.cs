using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using ComboBox = System.Windows.Controls.ComboBox;
using ContextMenu = System.Windows.Controls.ContextMenu;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using MenuItem = System.Windows.Controls.MenuItem;
using MessageBox = System.Windows.MessageBox;
using OpenFileDialog = Microsoft.Win32.OpenFileDialog;

namespace ColorProfileKeeper;

/// <summary>One entry in a profile dropdown. <see cref="File"/> null with Browse false is "None".</summary>
internal sealed record ProfileChoice(string? File, string Label, bool Browse = false)
{
    public static readonly ProfileChoice None = new(null, "None");
    public static readonly ProfileChoice BrowseItem = new(null, "Browse…", Browse: true);
}

/// <summary>One monitor card: a monitor the user chose to manage, connected or not.</summary>
internal sealed class MonitorRow : INotifyPropertyChanged
{
    public required string Id { get; init; }      // key it is saved under
    public string? Model { get; set; }
    public string? LastDevicePath { get; set; }
    public MonitorInfo? Live { get; private set; }

    private string _name = "", _identity = "", _subtitle = "", _detail = "", _detailKind = "Info";
    private string? _sdr, _hdr, _badge;
    private bool _expanded;
    private IReadOnlyList<string> _installed = [];

    public string Name { get => _name; set => Set(ref _name, value); }
    public string Identity { get => _identity; set => Set(ref _identity, value); }

    /// <summary>Under the name: where the monitor is and its color mode, or why it isn't being managed.</summary>
    public string Subtitle { get => _subtitle; private set => Set(ref _subtitle, value); }

    /// <summary>The status line in the expanded card. <see cref="DetailKind"/> is "Ok", "Info" or "Warning" and picks its icon.</summary>
    public string Detail { get => _detail; private set => Set(ref _detail, value); }
    public string DetailKind { get => _detailKind; private set => Set(ref _detailKind, value); }

    /// <summary>Short warning shown on the card header, so a problem is visible while the card is collapsed.</summary>
    public string? Badge { get => _badge; private set { Set(ref _badge, value); Changed(nameof(HasBadge)); } }
    public bool HasBadge => _badge is not null;

    public bool Expanded { get => _expanded; set => Set(ref _expanded, value); }

    public bool CanIdentify => Live is { Active: true };

    /// <summary>
    /// False for a connected monitor without HDR, whose HDR slot the applier leaves alone. The saved HDR profile
    /// is kept. A disconnected or turned-off monitor still shows it, since its HDR support isn't known then.
    /// </summary>
    public bool ShowHdr => Live is not { Active: true, HdrSupported: false };

    private bool _isPaused;
    /// <summary>ACM is active on this monitor, so its profiles are paused; the card's icon is dimmed.</summary>
    public bool IsPaused { get => _isPaused; private set => Set(ref _isPaused, value); }

    /// <summary>
    /// The monitor uses system-wide profiles, so the applier skips it; the card's icon is dimmed. Worked out in
    /// <see cref="Attach"/> so the scope API isn't called on every binding read.
    /// </summary>
    private bool _isSkipped;

    private bool _enabled = true;
    /// <summary>The card's switch. Off: the app leaves the monitor alone but keeps its profiles saved.</summary>
    public bool Enabled
    {
        get => _enabled;
        set { Set(ref _enabled, value); Changed(nameof(IsDimmed)); Attach(Live); }
    }

    /// <summary>
    /// Nothing is being applied to this monitor right now (switched off, paused by ACM, skipped for system-wide
    /// profiles, turned off in Windows, or not connected), so the card's icon is dimmed.
    /// </summary>
    public bool IsDimmed => !_enabled || IsPaused || _isSkipped || Live is not { Active: true };

    /// <summary>List order: 0 active, 1 connected but display off in Windows, 2 switched off, paused or not connected.</summary>
    public int SortGroup => Live switch
    {
        _ when !_enabled => 2,
        null => 2,
        { Active: false } => 1,
        { AcmOn: true } => 2,
        _ => 0,
    };

    public string? SdrProfile
    {
        get => _sdr;
        set { if (Set(ref _sdr, value)) { RebuildChoices(); UpdateStatus(); } }
    }

    public string? HdrProfile
    {
        get => _hdr;
        set { if (Set(ref _hdr, value)) { RebuildChoices(); UpdateStatus(); } }
    }

    public IReadOnlyList<ProfileChoice> SdrChoices { get; private set; } = [];
    public IReadOnlyList<ProfileChoice> HdrChoices { get; private set; } = [];
    public ProfileChoice? SdrSelected => Find(SdrChoices, _sdr);
    public ProfileChoice? HdrSelected => Find(HdrChoices, _hdr);

    /// <summary>The color folder's profiles, shared by every card's dropdowns.</summary>
    public void SetInstalled(IReadOnlyList<string> installed)
    {
        _installed = installed;
        RebuildChoices();
        UpdateStatus();
    }

    /// <summary>Puts the dropdowns back on the saved choice, after Browse… was picked and cancelled.</summary>
    public void ResetSelection()
    {
        Changed(nameof(SdrSelected));
        Changed(nameof(HdrSelected));
    }

    private void RebuildChoices()
    {
        // ItemsSource first, then the selection, so the selection finds its item in the new list.
        SdrChoices = BuildChoices(_sdr);
        Changed(nameof(SdrChoices));
        Changed(nameof(SdrSelected));
        HdrChoices = BuildChoices(_hdr);
        Changed(nameof(HdrChoices));
        Changed(nameof(HdrSelected));
    }

    private List<ProfileChoice> BuildChoices(string? chosen)
    {
        var list = new List<ProfileChoice> { ProfileChoice.None };
        // A saved profile that has since been deleted from the color folder still has to show as the selection.
        if (chosen is not null && !_installed.Contains(chosen, StringComparer.OrdinalIgnoreCase))
            list.Add(new ProfileChoice(chosen, $"{chosen} (not installed)"));
        list.AddRange(_installed.Select(f => new ProfileChoice(f, f)));
        list.Add(ProfileChoice.BrowseItem);
        return list;
    }

    private static ProfileChoice? Find(IReadOnlyList<ProfileChoice> choices, string? file) =>
        choices.FirstOrDefault(c => !c.Browse && string.Equals(c.File, file, StringComparison.OrdinalIgnoreCase));

    public void Attach(MonitorInfo? m)
    {
        Live = m;
        // ACM only pauses a monitor the app is managing; a switched-off one isn't touched either way.
        IsPaused = _enabled && m is { Active: true, AcmOn: true };
        _isSkipped = _enabled && m is { Active: true, AcmOn: false } && !Displays.UsesUserScope(m);
        Changed(nameof(IsDimmed));
        Changed(nameof(CanIdentify));
        Changed(nameof(ShowHdr));
        if (m is not null)
        {
            // Keep the saved key even when this matched by the port fallback. That match only happens when the
            // driver serial couldn't be read; re-keying would save the degraded id, and once the serial reads
            // again neither the exact match nor the fallback would find this row.
            Model = m.Model ?? Model;
            LastDevicePath = m.DevicePath;
        }
        UpdateStatus();
    }

    private void UpdateStatus()
    {
        var m = Live;
        string where = m?.GdiName.Replace(@"\\.\", "") ?? "";
        Subtitle = m switch
        {
            null => "Not connected",
            { Active: false } => "Turned off in Windows display settings",
            // ACM only pauses a monitor the app is managing; a switched-off one just shows its mode.
            { AcmOn: true } when _enabled => $"{where} · Paused while ACM is on",
            _ => $"{where} · {m.ColorModeText}",
        };

        // A monitor without HDR never gets the HDR profile, so don't warn about it being missing.
        string? hdrUsed = m is { HdrSupported: false } ? null : _hdr;
        string? missing = new[] { _sdr, hdrUsed }.FirstOrDefault(p => p is not null && !File.Exists(Path.Combine(Displays.ColorDirectory, p)));

        (Detail, DetailKind, Badge) = 0 switch
        {
            _ when !_enabled => ("Off. Its profiles are kept but not applied.", "Info", null),
            _ when missing is not null => ($"{missing} isn't in the color folder, so it can't be applied. Pick it again to install it.", "Warning", "Missing profile"),
            _ when m is null => ("Profiles apply when this monitor is connected.", "Info", null),
            _ when !m.Active => ("Profiles apply when this monitor is turned on in Windows display settings.", "Info", null),
            _ when m.AcmOn => ("Paused while Auto color management (ACM) is on, so Windows uses the monitor's own color data.", "Info", null),
            _ when _isSkipped =>("Skipped: this monitor uses system-wide profiles. Turn on \"Use my settings for this device\" for it in Color Management.", "Warning", "Skipped"),
            _ => Compare(m),
        };
    }

    /// <summary>
    /// What Windows uses now against what's saved. The applier sets the HDR slot only on monitors that support
    /// HDR, so that's the only time it is checked.
    /// </summary>
    private (string, string, string?) Compare(MonitorInfo m)
    {
        var differences = new List<string>();
        string? sdrNow = Displays.GetDefaultProfile(m, ProfileKind.Sdr);
        if (!string.Equals(sdrNow, _sdr, StringComparison.OrdinalIgnoreCase)) differences.Add($"{sdrNow ?? "no profile"} for SDR");
        if (m.HdrSupported)
        {
            string? hdrNow = Displays.GetDefaultProfile(m, ProfileKind.Hdr);
            if (!string.Equals(hdrNow, _hdr, StringComparison.OrdinalIgnoreCase)) differences.Add($"{hdrNow ?? "no profile"} for HDR");
        }
        if (differences.Count > 0)
            return ($"Windows is using {string.Join(" and ", differences)}.", "Warning", "Doesn't match");
        return (m.HdrSupported ? "Windows is using these profiles." : "Windows is using this profile.", "Ok", null);
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void Changed(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    private bool Set<T>(ref T field, T value, [CallerMemberName] string name = "")
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        Changed(name);
        return true;
    }
}

internal partial class SettingsWindow : Window
{
    private readonly AppSettings _settings;
    private readonly ObservableCollection<MonitorRow> _rows = [];
    private IReadOnlyList<string> _installed = [];
    private (MonitorRow Row, int Index)? _removed;

    /// <summary>A change was saved; the tray applies it and then calls <see cref="RefreshCurrent"/>.</summary>
    public event Action? Saved;

    /// <summary>Apply now was clicked.</summary>
    public event Action? ApplyRequested;

    /// <summary>Restoring was switched on; the tray checks for changes made while it was off.</summary>
    public event Action? EnforceTurnedOn;

    /// <summary>
    /// The tray runs a WinForms message loop, which also pumps WPF windows. WPF still needs an Application
    /// object for the Fluent theme resources; it is created once and never Run.
    /// </summary>
    public static void EnsureWpf()
    {
        if (System.Windows.Application.Current is not null) return;
        _ = new System.Windows.Application
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown,
            ThemeMode = ThemeMode.System,
        };
    }

    public SettingsWindow(AppSettings settings)
    {
        _settings = settings;
        InitializeComponent();
        RowsList.ItemsSource = _rows;
        _rows.CollectionChanged += (_, _) => UpdateEmptyState();
        LoadRows();
        RefreshOptions();
    }

    private void LoadRows()
    {
        _installed = Displays.InstalledProfiles();
        _rows.Clear();
        foreach (var (id, cfg) in _settings.Monitors)
        {
            var row = new MonitorRow
            {
                Id = id,
                Model = cfg.Model,
                LastDevicePath = cfg.LastDevicePath,
                Name = cfg.FriendlyName,
                Identity = cfg.Identity,
                SdrProfile = cfg.SdrProfile,
                HdrProfile = cfg.HdrProfile,
                Enabled = cfg.Enabled,
            };
            row.SetInstalled(_installed);
            _rows.Add(row);
        }
        SyncLive();
        // With a single monitor there's nothing to choose between, so show its profiles straight away.
        if (_rows.Count == 1) _rows[0].Expanded = true;
        UpdateEmptyState();
    }

    private void UpdateEmptyState() =>
        EmptyState.Visibility = _rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>Updates connection status and the profile check from the live system.</summary>
    public void RefreshCurrent() => SyncLive();

    /// <summary>The time of the tray's last apply, shown in the General section.</summary>
    public void ShowLastApplied(DateTime when, string reason)
    {
        LastAppliedText.Text = $"Last applied {when:HH:mm}";
        LastAppliedText.ToolTip = $"{when:HH:mm:ss} ({reason})";
    }

    /// <summary>Reads the General switches from their sources; the tray menu can change them too.</summary>
    public void RefreshOptions()
    {
        StartupSwitch.IsChecked = Startup.IsEnabled();
        EnforceSwitch.IsChecked = _settings.EnforceOnExternalChange;
        NotifySwitch.IsChecked = _settings.NotifyOnRestore;
    }

    private void SyncLive()
    {
        var matches = MatchRows(Displays.Enumerate());
        foreach (var row in _rows)
        {
            row.Attach(matches.GetValueOrDefault(row));
            if (row.Live is { } m) { row.Name = m.Label; row.Identity = m.IdentityText; }
        }
        SortRows();
    }

    /// <summary>Active monitors first (by display number), then display off, then the rest. Moves rows in place so the list doesn't redraw.</summary>
    private void SortRows()
    {
        var ordered = _rows
            .OrderBy(r => r.SortGroup)
            .ThenBy(r => r.Live?.GdiName is { Length: > 0 } gdi ? DisplayNumber(gdi) : int.MaxValue)
            .ThenBy(r => r.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
        for (int i = 0; i < ordered.Count; i++)
        {
            int from = _rows.IndexOf(ordered[i]);
            if (from != i) _rows.Move(from, i);
        }

        // "\\.\DISPLAY10" sorts after "\\.\DISPLAY2".
        static int DisplayNumber(string gdi) =>
            int.TryParse(gdi.AsSpan(gdi.LastIndexOf('Y') + 1), out int n) ? n : int.MaxValue;
    }

    // The same one-to-one rule the applier uses, so the window shows what will actually be applied.
    private Dictionary<MonitorRow, MonitorInfo> MatchRows(IReadOnlyList<MonitorInfo> live) =>
        MonitorMatcher.Assign(_rows.ToList(), live, r => r.Id, r => r.Model, r => r.LastDevicePath);

    private static MonitorRow RowOf(object sender) => (MonitorRow)((FrameworkElement)sender).DataContext;

    private void Window_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) Close();
    }

    // ---------- Window height ----------
    // The window sizes its height to the cards (SizeToContent="Height"), so it grows as cards expand and shrinks as
    // they collapse. WPF turns that off by itself once the user resizes the window, which leaves their size alone.
    // Limits on that growth: no taller than MaxAutoHeight, nor than the screen it's on (the ScrollViewer takes over
    // from there), and moved up when growing would push its bottom below the taskbar.

    /// <summary>
    /// Tallest the window makes itself, in DIPs: a 1080p screen at 100% scaling has 1032 above a standard 48 px taskbar,
    /// and this leaves a little room around it. On bigger screens the window still stops here, so it looks the same everywhere.
    /// </summary>
    private const double MaxAutoHeight = 1000;

    private void Window_SourceInitialized(object? sender, EventArgs e)
    {
        ShowTitleIcon();
        FitToScreen(move: false);
    }

    // The title bar is drawn by the window itself (see WindowChrome in the XAML), so it needs the icon too. Pick
    // the frame made for 16 px at this DPI, so it isn't scaled down from a larger one.
    private void ShowTitleIcon()
    {
        using var stream = typeof(SettingsWindow).Assembly.GetManifestResourceStream("app.ico")!;
        var frames = new System.Windows.Media.Imaging.IconBitmapDecoder(stream,
            System.Windows.Media.Imaging.BitmapCreateOptions.None, System.Windows.Media.Imaging.BitmapCacheOption.OnLoad).Frames;
        int want = (int)Math.Ceiling(16 * System.Windows.Media.VisualTreeHelper.GetDpi(this).DpiScaleX);
        TitleIcon.Source = frames.Where(f => f.PixelWidth >= want).MinBy(f => f.PixelWidth) ?? frames.MaxBy(f => f.PixelWidth);
    }

    // With custom chrome, a maximized window reaches past the screen by its resize border on each side; pad it back in.
    private void Window_StateChanged(object? sender, EventArgs e)
    {
        var b = SystemParameters.WindowResizeBorderThickness;
        Root.Margin = WindowState == WindowState.Maximized
            ? new Thickness(b.Left + 4, b.Top + 4, b.Right + 4, b.Bottom + 4) // plus the padded border Windows adds
            : new Thickness(0);
    }

    // Moving to another monitor can change the room available, but don't move a window the user is dragging.
    private void Window_LocationChanged(object? sender, EventArgs e) => FitToScreen(move: false);
    private void Window_DpiChanged(object sender, System.Windows.DpiChangedEventArgs e)
    {
        ShowTitleIcon();
        FitToScreen(move: false);
    }

    private void Window_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        // Only follow growth the window did itself; a user's resize already ends inside the screen.
        // SizeChanged comes before the native window has its new size, so measure once that has happened.
        if (e.HeightChanged && SizeToContent == SizeToContent.Height)
            Dispatcher.BeginInvoke(() => FitToScreen(move: true), System.Windows.Threading.DispatcherPriority.Background);
        else if (SizeToContent != SizeToContent.Height)
            FitToScreen(move: false); // the user's first resize lifts the MaxAutoHeight cap for the next drag
    }

    private void FitToScreen(bool move)
    {
        var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;

        // Win32 and WinForms work in physical pixels; WPF sizes are in DIPs.
        var work = System.Windows.Forms.Screen.FromHandle(hwnd).WorkingArea;
        double scale = System.Windows.Media.VisualTreeHelper.GetDpi(this).DpiScaleY;
        double max = work.Height / scale;
        // The cap is for the window's own growth; a window the user resized can be as tall as the screen.
        if (SizeToContent == SizeToContent.Height) max = Math.Min(max, MaxAutoHeight);
        if (Math.Abs(MaxHeight - max) > 0.5) MaxHeight = max;

        if (!move || !IsLoaded) return; // before the first show, CenterScreen places it after sizing
        if (Native.DwmGetWindowAttribute(hwnd, Native.DWMWA_EXTENDED_FRAME_BOUNDS, out var frame,
                System.Runtime.InteropServices.Marshal.SizeOf<Native.RECT>()) != 0) return;
        if (frame.Bottom <= work.Bottom) return;

        // Up by the overflow, but never past the top of the work area.
        int dy = Math.Max(work.Bottom - frame.Bottom, work.Top - frame.Top);
        Native.GetWindowRect(hwnd, out var r);
        Native.SetWindowPos(hwnd, IntPtr.Zero, r.Left, r.Top + dy, 0, 0,
            Native.SWP_NOSIZE | Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
    }

    // ---------- Monitors: refresh / add / remove ----------

    private void Refresh_Click(object sender, RoutedEventArgs e)
    {
        // Serials are cached until a plug or unplug; a refresh re-reads them, which fixes a lookup that failed once.
        MonitorSerials.Invalidate();
        _installed = Displays.InstalledProfiles();
        foreach (var row in _rows) row.SetInstalled(_installed);
        SyncLive();
        Log.Write("Monitor list refreshed.");
    }

    private void Add_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = AddButton, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        var live = Displays.Enumerate();
        var claimed = new HashSet<MonitorInfo>(MatchRows(live).Values, ReferenceEqualityComparer.Instance);
        var available = live.Where(m => !claimed.Contains(m)).ToList();

        foreach (var m in available)
        {
            // A new row starts from the profiles Windows reports. A monitor that is off in Windows has none to read,
            // and one with ACM on may have had them cleared by the ACM pause, so adding either would save it with
            // none and strip its calibration later. List them, but only let them be added once that changes.
            var item = m switch
            {
                { Active: false } => new MenuItem { Header = $"{m.Label}   (display off, turn it on in Windows to add it)", IsEnabled = false },
                { AcmOn: true } => new MenuItem { Header = $"{m.Label}   (ACM is on, turn it off in Windows to add it)", IsEnabled = false },
                _ => new MenuItem { Header = $"{m.Label}   ({m.GdiName.Replace(@"\\.\", "")}, {m.IdentityText})" },
            };
            item.Click += (_, _) => AddRow(m);
            menu.Items.Add(item);
        }
        if (available.Count == 0)
            menu.Items.Add(new MenuItem { Header = "All connected monitors are already added", IsEnabled = false });

        menu.IsOpen = true;
    }

    private void AddRow(MonitorInfo m)
    {
        HideUndo(); // undoing an older remove could now clash with this monitor
        // Start from what Windows uses now. An empty slot means "no profile" and is applied at once,
        // so starting empty would strip the monitor's calibration until a file is picked.
        var row = new MonitorRow
        {
            Id = m.Id,
            Name = m.Label,
            Identity = m.IdentityText,
            SdrProfile = Displays.GetDefaultProfile(m, ProfileKind.Sdr),
            HdrProfile = Displays.GetDefaultProfile(m, ProfileKind.Hdr),
            Expanded = true,
        };
        row.SetInstalled(_installed);
        row.Attach(m);
        _rows.Add(row);
        SortRows();
        Commit();
    }

    // The switch has already flipped Enabled through its binding; save it and move the card to its new group.
    private void Enabled_Click(object sender, RoutedEventArgs e)
    {
        SortRows();
        Commit();
    }

    // Removing a monitor only stops managing it; its current profiles stay as they are.
    private void Remove_Click(object sender, RoutedEventArgs e)
    {
        var row = RowOf(sender);
        _removed = (row, _rows.IndexOf(row));
        _rows.Remove(row);
        UndoText.Text = $"Removed {row.Name}.";
        UndoBar.Visibility = Visibility.Visible;
        Commit();
    }

    private void Undo_Click(object sender, RoutedEventArgs e)
    {
        if (_removed is not { } r) return;
        _rows.Insert(Math.Min(r.Index, _rows.Count), r.Row);
        HideUndo();
        SyncLive();
        Commit();
    }

    private void HideUndo()
    {
        _removed = null;
        UndoBar.Visibility = Visibility.Collapsed;
    }

    // ---------- Monitor card ----------

    private void Expand_Click(object sender, RoutedEventArgs e)
    {
        var row = RowOf(sender);
        row.Expanded = !row.Expanded;
    }

    // Buttons and the switch mark their own mouse-up handled, so this only sees clicks on the rest of the header.
    private void Header_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        var row = RowOf(sender);
        row.Expanded = !row.Expanded;
    }

    private void Identify_Click(object sender, RoutedEventArgs e)
    {
        var row = RowOf(sender);
        if (row.Live is { Active: true } m) IdentifyOverlay.Show(m, row.Name);
    }

    // ---------- Profiles ----------

    private void Profile_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        var combo = (ComboBox)sender;
        if (combo.DataContext is not MonitorRow row || combo.SelectedItem is not ProfileChoice choice) return;
        bool hdr = (string)combo.Tag == "Hdr";

        // This also fires when the list is rebuilt or the binding sets the saved choice; those match and are ignored.
        if (!choice.Browse && string.Equals(choice.File, hdr ? row.HdrProfile : row.SdrProfile, StringComparison.OrdinalIgnoreCase))
            return;

        // Finish the selection change before changing the list it came from (or opening a dialog).
        Dispatcher.BeginInvoke(() =>
        {
            string? file = choice.File;
            if (choice.Browse)
            {
                file = Browse(row, hdr);
                if (file is null) { row.ResetSelection(); return; }
            }
            bool changed = !string.Equals(file, hdr ? row.HdrProfile : row.SdrProfile, StringComparison.OrdinalIgnoreCase);
            if (hdr) row.HdrProfile = file; else row.SdrProfile = file;
            // Browsing to the file that's already chosen doesn't change the profile, so the dropdown
            // would stay on "Browse…"; put it back on the choice.
            row.ResetSelection();
            if (changed) Commit();
        });
    }

    /// <summary>File dialog for a profile anywhere on disk. Returns the installed file name, or null if cancelled.</summary>
    private string? Browse(MonitorRow row, bool hdr)
    {
        var dlg = new OpenFileDialog
        {
            Title = $"{(hdr ? "HDR" : "SDR")} profile for {row.Name}",
            Filter = "Color profiles (*.icc, *.icm)|*.icc;*.icm|All files (*.*)|*.*",
            InitialDirectory = Displays.ColorDirectory,
            CheckFileExists = true,
        };
        if (dlg.ShowDialog(this) != true) return null;

        string? name = EnsureInstalled(dlg.FileName);
        if (name is not null && !_installed.Contains(name, StringComparer.OrdinalIgnoreCase))
        {
            // Just installed: every dropdown should offer it now.
            _installed = Displays.InstalledProfiles();
            foreach (var r in _rows) r.SetInstalled(_installed);
        }
        return name;
    }

    /// <summary>
    /// Windows only assigns profiles that are in its color folder. Returns the file name to save,
    /// installing the file first (with the user's OK and a UAC prompt) when it lives somewhere else.
    /// </summary>
    private string? EnsureInstalled(string path)
    {
        string file = Path.GetFileName(path);
        string colorDir = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Displays.ColorDirectory));
        string? dir = Path.GetDirectoryName(Path.GetFullPath(path));
        if (string.Equals(dir, colorDir, StringComparison.OrdinalIgnoreCase)) return file;

        string installed = Path.Combine(colorDir, file);
        if (File.Exists(installed))
        {
            if (SameContents(path, installed)) return file;
            var use = MessageBox.Show(this,
                $"A different profile named \"{file}\" is already installed.\n\nUse the installed one instead? To install yours, rename it first.",
                "Profile already installed", MessageBoxButton.YesNo, MessageBoxImage.Question);
            return use == MessageBoxResult.Yes ? file : null;
        }

        var ok = MessageBox.Show(this,
            $"\"{file}\" isn't installed. Windows can only use profiles in its color folder.\n\nInstall it now? Windows will ask for administrator permission.",
            "Install color profile", MessageBoxButton.OKCancel, MessageBoxImage.Question);
        if (ok != MessageBoxResult.OK) return null;

        string? error = InstallElevated(path, installed);
        if (error is null)
        {
            Log.Write($"Installed profile {file} from {path}.");
            return file;
        }
        MessageBox.Show(this, error, "Install color profile", MessageBoxButton.OK, MessageBoxImage.Warning);
        return null;
    }

    private static string? InstallElevated(string source, string installed)
    {
        // The elevated process runs under the admin token, which doesn't see this session's mapped drive letters
        // (and may not reach the share at all). Stage a copy in the user's temp folder, which it can read, under
        // the same file name, since Windows installs the profile under the name it's given.
        string staging = Path.Combine(Path.GetTempPath(), $"ColorProfileKeeper-{Guid.NewGuid():N}");
        string staged = Path.Combine(staging, Path.GetFileName(source));
        try
        {
            Directory.CreateDirectory(staging);
            File.Copy(source, staged);
        }
        catch (Exception ex)
        {
            TryDeleteFolder(staging);
            return $"Could not read the profile: {ex.Message}";
        }

        try
        {
            using var p = Process.Start(new ProcessStartInfo(Environment.ProcessPath!)
            {
                Arguments = $"--install-profile \"{staged}\"",
                UseShellExecute = true,
                Verb = "runas",
            });
            if (p is null) return "Could not start the installer.";
            if (!p.WaitForExit(TimeSpan.FromSeconds(30))) return "The installer did not finish.";
            if (p.ExitCode == 0 && File.Exists(installed)) return null;
            return $"Windows could not install the profile (error {p.ExitCode}).";
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223) // ERROR_CANCELLED: UAC declined
        {
            return "The profile wasn't installed because administrator permission was declined.";
        }
        catch (Win32Exception ex)
        {
            return $"Could not start the installer: {ex.Message}";
        }
        finally
        {
            TryDeleteFolder(staging);
        }
    }

    private static void TryDeleteFolder(string path)
    {
        try { Directory.Delete(path, recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } // only a temp copy
    }

    private static bool SameContents(string a, string b)
    {
        try
        {
            var fa = new FileInfo(a);
            var fb = new FileInfo(b);
            return fa.Length == fb.Length && File.ReadAllBytes(a).AsSpan().SequenceEqual(File.ReadAllBytes(b));
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    // ---------- General ----------

    private void Startup_Click(object sender, RoutedEventArgs e)
    {
        bool wanted = StartupSwitch.IsChecked == true;
        try
        {
            Startup.Set(wanted);
            ShowError(null);
        }
        catch (Exception ex)
        {
            Log.Write($"Could not change Start with Windows: {ex.Message}");
            ShowError($"Couldn't change Start with Windows: {ex.Message}");
        }
        StartupSwitch.IsChecked = Startup.IsEnabled();
    }

    private void Enforce_Click(object sender, RoutedEventArgs e)
    {
        bool wanted = EnforceSwitch.IsChecked == true;
        _settings.EnforceOnExternalChange = wanted;
        try
        {
            _settings.Save();
            ShowError(null);
        }
        catch (Exception ex)
        {
            _settings.EnforceOnExternalChange = !wanted;
            Log.Write($"Could not save settings: {ex.Message}");
            ShowError($"Couldn't save: {ex.Message}");
        }
        EnforceSwitch.IsChecked = _settings.EnforceOnExternalChange;
        if (wanted && _settings.EnforceOnExternalChange) EnforceTurnedOn?.Invoke();
    }

    private void Notify_Click(object sender, RoutedEventArgs e)
    {
        bool wanted = NotifySwitch.IsChecked == true;
        _settings.NotifyOnRestore = wanted;
        try
        {
            _settings.Save();
            ShowError(null);
        }
        catch (Exception ex)
        {
            _settings.NotifyOnRestore = !wanted;
            Log.Write($"Could not save settings: {ex.Message}");
            ShowError($"Couldn't save: {ex.Message}");
        }
        NotifySwitch.IsChecked = _settings.NotifyOnRestore;
    }

    private void ShowLog_Click(object sender, RoutedEventArgs e)
    {
        try { Log.ShowInExplorer(); }
        catch (Exception ex) { ShowError($"Couldn't show the log file: {ex.Message}"); }
    }

    private void ApplyNow_Click(object sender, RoutedEventArgs e) => ApplyRequested?.Invoke();

    // ---------- Save ----------

    /// <summary>
    /// Saves every monitor and applies them. Called after every change, so there is never anything unsaved.
    /// The window is the source of truth: if a save fails, the next successful one writes everything shown.
    /// </summary>
    private void Commit()
    {
        var monitors = new Dictionary<string, MonitorConfig>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in _rows)
        {
            // Matching is one-to-one, so this shouldn't happen; if it does, refuse rather than silently drop a row.
            if (monitors.ContainsKey(row.Id))
            {
                ShowError($"Two entries refer to the same monitor ({row.Name}). Remove one of them.");
                return;
            }
            monitors[row.Id] = new MonitorConfig
            {
                FriendlyName = row.Name,
                Identity = row.Identity,
                Model = row.Model,
                LastDevicePath = row.LastDevicePath,
                SdrProfile = row.SdrProfile,
                HdrProfile = row.HdrProfile,
                Enabled = row.Enabled,
            };
        }

        var previous = _settings.Monitors;
        _settings.Monitors = monitors;
        try
        {
            _settings.Save();
        }
        catch (Exception ex)
        {
            _settings.Monitors = previous;
            Log.Write($"Could not save settings: {ex.Message}");
            ShowError($"Couldn't save: {ex.Message} The last change isn't in effect.");
            return;
        }

        Log.Write($"Settings saved ({monitors.Count} monitor(s) configured).");
        ShowError(null);
        Saved?.Invoke(); // the tray applies and then calls RefreshCurrent, which updates each card's status
    }

    private void ShowError(string? message)
    {
        ErrorText.Text = message ?? "";
        ErrorText.Visibility = message is null ? Visibility.Collapsed : Visibility.Visible;
    }
}
