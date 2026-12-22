using System.ComponentModel;
using System.Runtime.CompilerServices;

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
    /// The app-wide "Keep my profiles applied" switch. The window sets it before <see cref="Attach"/>, which
    /// updates everything that depends on it.
    /// </summary>
    public bool Applying { get; set; } = true;

    /// <summary>
    /// Nothing is being applied to this monitor right now (applying turned off, switched off, paused by ACM, skipped for system-wide
    /// profiles, turned off in Windows, or not connected), so the card's icon is dimmed.
    /// </summary>
    public bool IsDimmed => !Applying || !_enabled || IsPaused || _isSkipped || Live is not { Active: true };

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
        IsPaused = Applying && _enabled && m is { Active: true, AcmOn: true };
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
        string where = m?.DisplayName ?? "";
        Subtitle = m switch
        {
            null => "Not connected",
            { Active: false } => "Turned off in Windows display settings",
            // ACM only pauses a monitor the app is managing; a switched-off one just shows its mode.
            { AcmOn: true } when IsPaused => $"{where} · Paused while ACM is on",
            _ => $"{where} · {m.ColorModeText}",
        };

        // A monitor without HDR never gets the HDR profile, so don't warn about it being missing.
        string? hdrUsed = m is { HdrSupported: false } ? null : _hdr;
        string? missing = new[] { _sdr, hdrUsed }.FirstOrDefault(p => p is not null && !File.Exists(Path.Combine(Displays.ColorDirectory, p)));

        (Detail, DetailKind, Badge) = 0 switch
        {
            _ when !_enabled => ("Off. Its profiles are kept but not applied.", "Info", null),
            _ when missing is not null => ($"{missing} isn't in the color folder, so it can't be applied. Pick it again to install it.", "Warning", "Missing profile"),
            _ when !Applying && m is not { Active: true } => ("Its profiles are saved but not being applied.", "Info", null),
            _ when m is null => ("Profiles apply when this monitor is connected.", "Info", null),
            _ when !m.Active => ("Profiles apply when this monitor is turned on in Windows display settings.", "Info", null),
            _ when IsPaused => ("Paused while Auto color management (ACM) is on, so Windows uses the monitor's own color data.", "Info", null),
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
        // Expected while applying is off, so it's no warning.
        if (differences.Count > 0 && !Applying)
            return ($"Not applied. Windows is using {string.Join(" and ", differences)}.", "Info", null);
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
