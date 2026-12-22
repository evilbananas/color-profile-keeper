using System.Diagnostics;

namespace ColorProfileKeeper;

internal sealed class TrayApp : ApplicationContext
{
    // Display changes arrive in bursts while Windows settles a new layout; act once after it goes quiet.
    private const int DebounceMs = 750;

    // If something keeps undoing our profiles, stop fighting it for a while instead of looping.
    private const int MaxEnforcementsPerMinute = 5;
    private static readonly TimeSpan EnforcementPause = TimeSpan.FromMinutes(5);

    private readonly AppSettings _settings = AppSettings.Load();
    private readonly NotifyIcon _tray;
    private readonly ChangeWatcher _watcher;
    private readonly System.Windows.Forms.Timer _debounce = new() { Interval = DebounceMs };
    // Fires once when an enforcement pause ends, since changes made during the pause raise no new event.
    private readonly System.Windows.Forms.Timer _pauseEnd = new() { Interval = (int)EnforcementPause.TotalMilliseconds };
    private readonly ToolStripMenuItem _startupItem, _applyItem;
    private readonly Queue<DateTime> _recentEnforcements = new();
    private DateTime _enforcementPausedUntil;
    private bool _pendingForce;
    private bool _pendingRefresh; // a change that isn't restored, to show in the settings window
    private string _pendingReason = "";
    private SettingsWindow? _settingsForm;
    private DateTime _lastApplied;
    private string _lastReason = "";

    public TrayApp()
    {
        _startupItem = new ToolStripMenuItem("Start with Windows", null, (_, _) => ToggleStartup()) { Checked = Startup.IsEnabled() };
        _applyItem = new ToolStripMenuItem("Keep my profiles applied", null, (_, _) => ToggleApplying())
            { Checked = _settings.ApplyProfiles };

        var menu = new ContextMenuStrip();
        menu.Items.Add(new ToolStripMenuItem("Settings…", null, (_, _) => ShowSettings()) { Font = new Font(menu.Font, FontStyle.Bold) });
        menu.Items.Add("Apply profiles now", null, (_, _) => RunApply(force: true, "manual"));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(_startupItem);
        menu.Items.Add(_applyItem);
        menu.Items.Add("Show log file", null, (_, _) => ShowLog());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Exit", null, (_, _) => RequestExit());
        // The settings window can change these too, so read them fresh each time the menu opens.
        menu.Opening += (_, _) =>
        {
            _startupItem.Checked = Startup.IsEnabled();
            _applyItem.Checked = _settings.ApplyProfiles;
        };

        _tray = new NotifyIcon
        {
            Icon = MakeIcon(),
            Text = "Color Profile Keeper",
            ContextMenuStrip = menu,
            Visible = true,
        };
        _tray.DoubleClick += (_, _) => ShowSettings();
        // Hovering comes before the tooltip, so this keeps "yesterday" correct after midnight.
        _tray.MouseMove += (_, _) => UpdateTrayText();

        _debounce.Tick += (_, _) =>
        {
            _debounce.Stop();
            // An apply refreshes the settings window itself, so a refresh on its own is only for changes not restored.
            if (_pendingReason.Length > 0) RunApply(_pendingForce, _pendingReason);
            else if (_pendingRefresh) _settingsForm?.RefreshCurrent();
            ClearPending();
        };
        _pauseEnd.Tick += (_, _) =>
        {
            _pauseEnd.Stop();
            _enforcementPausedUntil = default; // the timer can fire a little early; the pause is over either way
            Log.Write("Enforcement pause ended; checking profiles.");
            OnChanged(ChangeSource.Registry);
        };

        _watcher = new ChangeWatcher();
        _watcher.Changed += OnChanged;

        Log.Write(_settings.ApplyProfiles ? "Started." : "Started. Applying profiles is turned off.");
        UpdateTrayText();
        if (_settings.IsNew)
        {
            // First run: show the monitors we found. Save once so this doesn't come back at every start,
            // even if the user closes the window without adding any (or later removes them all).
            ShowSettings();
            try { _settings.Save(); }
            catch (Exception ex) { Log.Write($"Could not save settings: {ex.Message}"); }
        }
        else RunApply(force: true, "startup");
    }

    private void OnChanged(ChangeSource source)
    {
        // A cable was plugged or pulled: the next enumeration re-reads serials from WMI once.
        if (source == ChangeSource.Device) MonitorSerials.Invalidate();

        if (!_settings.ApplyProfiles || (source == ChangeSource.Registry && DateTime.Now < _enforcementPausedUntil))
        {
            // Not applying, but an open settings window should still show the change. Don't restart a
            // running countdown: another app writing nonstop would keep putting off an apply already waiting.
            if (_settingsForm is null) return;
            _pendingRefresh = true;
            if (!_debounce.Enabled) _debounce.Start();
            return;
        }

        // A real display change: re-apply even if the registry already says the right thing,
        // so the newly (re)connected monitor gets its calibration loaded.
        if (source != ChangeSource.Registry) _pendingForce = true;

        if (!_pendingReason.Contains(source.ToString()))
            _pendingReason = _pendingReason.Length == 0 ? source.ToString() : $"{_pendingReason}+{source}";

        _debounce.Stop();
        _debounce.Start();
    }

    private void UpdateTrayText()
    {
        var text = "Color Profile Keeper";
        if (!_settings.ApplyProfiles) text += "\nProfiles aren't being applied";
        else if (_lastApplied != default) text += $"\nLast check {SettingsWindow.FormatWhen(_lastApplied)} ({_lastReason})";
        _tray.Text = text.Length > 127 ? text[..127] : text; // NotifyIcon throws above 127 characters
    }

    private void RunApply(bool force, string reason)
    {
        // Only Apply now still applies while it's turned off.
        if (!_settings.ApplyProfiles && reason != "manual")
        {
            _settingsForm?.RefreshCurrent();
            return;
        }

        int changed;
        var report = new ApplyReport();
        try { changed = ProfileApplier.Apply(_settings, force, reason, report); }
        catch (Exception ex) { Log.Write($"Apply failed: {ex}"); return; }

        // When enforcement pauses, its warning is the one to show; a "restored" toast as well would only add noise.
        bool pausing = changed > 0 && !force && reason.Contains(nameof(ChangeSource.Registry)) && TrackEnforcement();
        Notify(report, reason, includeRestored: !pausing);

        _lastApplied = DateTime.Now;
        _lastReason = reason;
        UpdateTrayText();
        _settingsForm?.ShowLastApplied(_lastApplied, reason);
        _settingsForm?.RefreshCurrent();
    }

    /// <summary>
    /// Tells the user, if they turned notifications on, that profiles were put back or paused for ACM.
    /// Restores are only reported for automatic checks: after a change in the settings window, Apply now or
    /// turning applying on, the user already knows profiles were set. A pause is always news, since ACM is switched in Windows.
    /// </summary>
    private void Notify(ApplyReport report, string reason, bool includeRestored)
    {
        if (!_settings.NotifyOnRestore) return;

        if (report.Paused.Count > 0)
            ShowNotification("Color profiles paused",
                $"{string.Join(", ", report.Paused)}: Auto color management (ACM) is on, so Windows uses the monitor's own color data. " +
                "Your profiles come back when ACM is turned off.");

        if (includeRestored && report.Restored.Count > 0 && reason is not ("settings saved" or "manual" or "turned on"))
        {
            // reason can combine sources, e.g. "Resume+Display"; waking up explains the rest.
            string why = reason == "startup" ? "at startup"
                : reason.Contains(nameof(ChangeSource.Resume)) ? "after the PC woke up"
                : reason == nameof(ChangeSource.Registry) ? "after another app changed them"
                : "after a display change";
            ShowNotification("Color profiles restored", $"{string.Join(", ", report.Restored)}: profiles put back {why}.");
        }
    }

    private void ShowNotification(string title, string text)
    {
        try
        {
            if (Toast.Show(title, text) is { } off) Log.Write($"Notification \"{title}\" not shown: notifications are off in Windows ({off}).");
        }
        catch (Exception ex)
        {
            Log.Write($"Could not show a toast notification ({ex.Message}); showing a balloon tip instead.");
            _tray.ShowBalloonTip(5000, title, text, ToolTipIcon.Info);
        }
    }

    /// <returns>True if this restore started a pause.</returns>
    private bool TrackEnforcement()
    {
        var now = DateTime.Now;
        _recentEnforcements.Enqueue(now);
        while (_recentEnforcements.Count > 0 && now - _recentEnforcements.Peek() > TimeSpan.FromMinutes(1))
            _recentEnforcements.Dequeue();

        if (_recentEnforcements.Count > MaxEnforcementsPerMinute)
        {
            _enforcementPausedUntil = now + EnforcementPause;
            _recentEnforcements.Clear();
            _pauseEnd.Stop();
            _pauseEnd.Start();
            Log.Write($"Something keeps changing profiles back; pausing enforcement until {_enforcementPausedUntil:HH:mm}.");
            ShowNotification("Color profiles not restored",
                "Another app keeps changing your color profiles. Pausing for 5 minutes, then checking again.");
            return true;
        }
        return false;
    }

    private void ShowSettings()
    {
        if (_settingsForm is not null)
        {
            if (_settingsForm.WindowState == System.Windows.WindowState.Minimized)
                _settingsForm.WindowState = System.Windows.WindowState.Normal;
            _settingsForm.Activate();
            return;
        }
        SettingsWindow.EnsureWpf();
        _settingsForm = new SettingsWindow(_settings);
        _settingsForm.Saved += () => RunApply(force: true, "settings saved");
        _settingsForm.ApplyRequested += () => RunApply(force: true, "manual");
        _settingsForm.ApplyingChanged += OnApplyingChanged;
        if (_lastApplied != default) _settingsForm.ShowLastApplied(_lastApplied, _lastReason);
        _settingsForm.Closed += (_, _) => _settingsForm = null;
        // A WPF window on a WinForms message loop needs this for keyboard input (Tab, typing, accelerators).
        System.Windows.Forms.Integration.ElementHost.EnableModelessKeyboardInterop(_settingsForm);
        _settingsForm.Show();
    }

    private void ToggleApplying()
    {
        bool wanted = !_settings.ApplyProfiles;
        _settings.ApplyProfiles = wanted;
        try
        {
            _settings.Save();
        }
        catch (Exception ex)
        {
            _settings.ApplyProfiles = !wanted;
            Log.Write($"Could not save settings: {ex.Message}");
            _tray.ShowBalloonTip(5000, "Color Profile Keeper", $"Could not save the setting: {ex.Message}", ToolTipIcon.Error);
        }
        _settingsForm?.RefreshOptions();
        if (_settings.ApplyProfiles == wanted) OnApplyingChanged();
    }

    /// <summary>
    /// Turning it on applies everything now, since changes made while it was off raise no new event. It also ends
    /// any pause from another app fighting back. Turning it off drops an apply that was about to run.
    /// </summary>
    private void OnApplyingChanged()
    {
        _applyItem.Checked = _settings.ApplyProfiles;
        _enforcementPausedUntil = default;
        _pauseEnd.Stop();
        _recentEnforcements.Clear();
        ClearPending();

        if (_settings.ApplyProfiles)
        {
            Log.Write("Applying profiles turned on.");
            RunApply(force: true, "turned on");
            return;
        }
        Log.Write("Applying profiles turned off.");
        try { ProfileApplier.HandBackAll("turned off"); }
        catch (Exception ex) { Log.Write($"Could not put back profiles paused for ACM: {ex}"); }
        UpdateTrayText();
        _settingsForm?.RefreshCurrent();
    }

    private void ClearPending()
    {
        _debounce.Stop();
        _pendingForce = false;
        _pendingRefresh = false;
        _pendingReason = "";
    }

    private void ToggleStartup()
    {
        try
        {
            Startup.Set(!Startup.IsEnabled());
        }
        catch (Exception ex)
        {
            Log.Write($"Could not change Start with Windows: {ex.Message}");
            _tray.ShowBalloonTip(5000, "Color Profile Keeper", $"Could not change Start with Windows: {ex.Message}", ToolTipIcon.Error);
        }
        _startupItem.Checked = Startup.IsEnabled();
        _settingsForm?.RefreshOptions();
    }

    private void ShowLog()
    {
        try { Log.ShowInExplorer(); }
        catch (Exception ex) { _tray.ShowBalloonTip(5000, "Color Profile Keeper", $"Could not show the log file: {ex.Message}", ToolTipIcon.Error); }
    }

    // The settings window saves as you go, so it has nothing to ask on close.
    private void RequestExit()
    {
        _settingsForm?.Close();
        ExitThread();
    }

    // app.ico is also the program icon (see the csproj). Pick the frame made for the tray size,
    // so Windows doesn't have to scale a larger one down.
    private static Icon MakeIcon()
    {
        using var stream = typeof(TrayApp).Assembly.GetManifestResourceStream("app.ico")!;
        return new Icon(stream, SystemInformation.SmallIconSize);
    }

    protected override void ExitThreadCore()
    {
        Log.Write("Exiting.");
        _settingsForm?.Close(); // already closed when exiting from the menu; this covers other exit paths
        _watcher.Dispose();
        _debounce.Dispose();
        _pauseEnd.Dispose();
        _tray.Visible = false;
        _tray.Icon?.Dispose();
        _tray.Dispose();
        base.ExitThreadCore();
    }
}
