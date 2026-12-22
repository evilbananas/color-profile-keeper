using System.Text;

namespace ColorProfileKeeper;

/// <summary>What an apply did that the user may want to hear about. Monitors are listed by label.</summary>
internal sealed class ApplyReport
{
    public List<string> Restored { get; } = [];
    public List<string> Paused { get; } = [];
}

internal static class ProfileApplier
{
    // Monitors already warned about this session, so a skipped monitor doesn't log on every apply.
    private static readonly HashSet<string> WarnedSystemScope = new(StringComparer.OrdinalIgnoreCase);

    // Monitors whose profiles are paused because ACM is on, so the pause and resume are each logged once, with
    // the profiles the pause cleared. Those are put back if the monitor stops being managed while paused.
    private static readonly Dictionary<string, (string? Sdr, string? Hdr)> PausedForAcm = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Sets the configured SDR and HDR profile on every active monitor that has one.
    /// With <paramref name="force"/> false, a profile that is already the default is left alone,
    /// which is what stops our own registry writes from triggering another round.
    /// </summary>
    /// <param name="report">If given, gets the monitors that had a profile put back, and those just paused because ACM came on.</param>
    /// <returns>How many profiles were changed.</returns>
    public static int Apply(AppSettings settings, bool force, string reason, ApplyReport? report = null)
    {
        int changed = 0;
        int reapplied = 0, reappliedMonitors = 0; // forced writes of a profile that was already set, summed up in one line
        var live = Displays.Enumerate();
        var matches = settings.Match(live);
        var stillPaused = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var m in live)
        {
            if (!m.Active) continue;
            if (!matches.TryGetValue(m, out var match) || !match.Config.Enabled)
            {
                // Removed or switched off in the app: leave this monitor as it is. If the ACM pause cleared its
                // profiles, put them back first, so it isn't left with none after the app lets go of it. Not counted
                // in changed: that count is for restores, and feeds the "another app keeps changing" check.
                if (PausedForAcm.Remove(m.Id, out var cleared))
                    HandBack(m, cleared, reason);
                continue;
            }
            var cfg = match.Config;

            // We write per-user defaults. On a monitor set to system-wide profiles those writes never become the
            // default, so comparing would never settle and every write would retrigger the registry watcher.
            if (!Displays.UsesUserScope(m))
            {
                if (WarnedSystemScope.Add(m.Id))
                    Log.Write($"{m.Label} [{m.Id}]: uses system-wide profiles, so it is skipped. " +
                              "Turn on \"Use my settings for this device\" in Color Management for this monitor.");
                continue;
            }
            WarnedSystemScope.Remove(m.Id);

            // With ACM active, Windows color-manages the SDR desktop with the advanced-color profile, the same
            // slot HDR uses, so our HDR calibration would land on SDR content. Pause instead: no profiles and
            // straight curves, so ACM works from the monitor's own data. Turning ACM off is a display change,
            // which re-applies the normal profiles.
            if (m.AcmOn)
            {
                // Apply now with applying turned off: nothing would resume the profiles when ACM goes off again.
                if (!settings.ApplyProfiles)
                {
                    Log.Write($"{m.Label}: ACM is on, so its profiles weren't applied.");
                    continue;
                }
                stillPaused.Add(m.Id);
                if (!PausedForAcm.ContainsKey(m.Id))
                {
                    Log.Write($"{m.Label}: ACM is on, so its profiles are paused.");
                    report?.Paused.Add(m.Label);
                }
                PausedForAcm[m.Id] = (cfg.SdrProfile, cfg.HdrProfile); // the latest choice, if changed while paused
                changed += ApplyOne(m, ProfileKind.Sdr, null, force, $"{reason}, ACM on", ref reapplied);
                changed += ApplyOne(m, ProfileKind.Hdr, null, force, $"{reason}, ACM on", ref reapplied);
                continue;
            }
            if (PausedForAcm.Remove(m.Id)) Log.Write($"{m.Label}: ACM is off, so its profiles are restored.");

            // Leave the HDR slot alone on a monitor without HDR. Windows may report no default there, so every
            // pass would see a mismatch and write again, and each write retriggers the registry watcher.
            int before = reapplied;
            int n = ApplyOne(m, ProfileKind.Sdr, cfg.SdrProfile, force, reason, ref reapplied)
                  + (m.HdrSupported ? ApplyOne(m, ProfileKind.Hdr, cfg.HdrProfile, force, reason, ref reapplied) : 0);
            if (reapplied > before) reappliedMonitors++;
            if (n > 0) report?.Restored.Add(m.Label);
            changed += n;
        }

        // One line per pass rather than one per profile: it still shows the pass ran (on wake, say) without
        // filling the log with writes that changed nothing.
        if (reapplied > 0)
            Log.Write($"{Capitalize(reason)}: re-applied {reapplied} profile(s) on {reappliedMonitors} monitor(s).");

        // Forget monitors that were skipped this time (unplugged, off in Windows), so a pause after they come back
        // is reported again. Ones switched off or removed in the app were already handed back above.
        foreach (var id in PausedForAcm.Keys.Where(id => !stillPaused.Contains(id)).ToList())
            PausedForAcm.Remove(id);
        return changed;
    }

    /// <summary>
    /// Applying was turned off: puts back what the ACM pause cleared on any monitor, since turning ACM off won't
    /// do it anymore.
    /// </summary>
    public static void HandBackAll(string reason)
    {
        if (PausedForAcm.Count == 0) return;
        foreach (var m in Displays.Enumerate())
            if (m.Active && PausedForAcm.Remove(m.Id, out var cleared))
                HandBack(m, cleared, reason);
        PausedForAcm.Clear();
    }

    /// <summary>
    /// Puts back the profiles the ACM pause cleared, on a monitor the app has stopped managing, so it's left
    /// as Windows would have it without the app.
    /// </summary>
    private static void HandBack(MonitorInfo m, (string? Sdr, string? Hdr) profiles, string reason)
    {
        Log.Write($"{m.Label}: no longer managed, so the profiles the ACM pause removed are put back.");
        string why = $"{reason}, handed back";
        int unused = 0; // not forced, so nothing is re-applied
        if (profiles.Sdr is not null) ApplyOne(m, ProfileKind.Sdr, profiles.Sdr, force: false, why, ref unused);
        if (profiles.Hdr is not null && m.HdrSupported) ApplyOne(m, ProfileKind.Hdr, profiles.Hdr, force: false, why, ref unused);
    }

    private static string Capitalize(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];

    /// <param name="reapplied">Counts a forced write of a profile that was already the default; such writes aren't logged one by one.</param>
    private static int ApplyOne(MonitorInfo m, ProfileKind kind, string? wanted, bool force, string reason, ref int reapplied)
    {
        string? current = Displays.GetDefaultProfile(m, kind);

        // No profile chosen for this mode: Windows should use none.
        if (string.IsNullOrEmpty(wanted))
        {
            int cleared = current is null ? 0 : Displays.ClearDefaultProfile(m, kind);
            if (current is not null)
                Log.Write(cleared == 0
                    ? $"{m.Label} {kind}: {current} -> (none)  ({reason})"
                    : $"{m.Label} {kind}: removing {current} failed, HRESULT 0x{cleared:X8}  ({reason})");

            // Removing an SDR profile leaves its calibration curves loaded, so load straight ones. Also on a
            // forced pass (startup, display change), in case something else left curves behind.
            if (kind == ProfileKind.Sdr && cleared == 0 && (current is not null || force) && !Displays.ResetCalibration(m))
                Log.Write($"{m.Label} Sdr: could not reset the calibration curves  ({reason})");
            return current is not null && cleared == 0 ? 1 : 0;
        }

        bool same = string.Equals(current, wanted, StringComparison.OrdinalIgnoreCase);
        if (same && !force) return 0;

        if (!File.Exists(Path.Combine(Displays.ColorDirectory, wanted)))
        {
            Log.Write($"{m.Label} {kind}: profile \"{wanted}\" is not installed; skipped.");
            return 0;
        }

        string? error = Displays.SetDefaultProfile(m, kind, wanted);
        if (error is not null)
            Log.Write($"{m.Label} {kind}: setting {wanted} failed, {error}  ({reason})");
        else if (same)
            reapplied++;
        else
            Log.Write($"{m.Label} {kind}: {current ?? "(none)"} -> {wanted}  ({reason})");
        return error is null && !same ? 1 : 0;
    }

    /// <summary>Read-only report of what the app sees. Changes nothing.</summary>
    public static string Diagnose(AppSettings settings)
    {
        var sb = new StringBuilder();
        var live = Displays.Enumerate();
        var matches = settings.Match(live);
        foreach (var m in live)
        {
            sb.AppendLine($"{m.Label}  {(m.Active ? $"{m.DisplayName} ({m.GdiName})" : "(connected, not on desktop)")}");
            sb.AppendLine($"  id:        {m.Id}");
            sb.AppendLine($"  edid:      {m.IdentityText}");
            sb.AppendLine($"  path:      {m.DevicePath}");
            sb.AppendLine($"  hdr:       supported={m.HdrSupported} on={m.HdrOn}");
            sb.AppendLine($"  acm:       supported={m.AcmSupported} on={m.AcmOn}");
            if (m.Active)
            {
                sb.AppendLine($"  scope:     {(Displays.UsesUserScope(m) ? "current user" : "system")}");
                sb.AppendLine($"  sdr now:   {Displays.GetDefaultProfile(m, ProfileKind.Sdr) ?? "(none)"}");
                sb.AppendLine($"  hdr now:   {Displays.GetDefaultProfile(m, ProfileKind.Hdr) ?? "(none)"}");
            }
            sb.AppendLine(matches.TryGetValue(m, out var match)
                ? $"  config:    sdr={match.Config.SdrProfile ?? "-"} hdr={match.Config.HdrProfile ?? "-"}{(match.Config.Enabled ? "" : " (disabled)")}{(match.Id == m.Id ? "" : $" (matched by port fallback, saved as {match.Id})")}"
                : "  config:    (not configured)");
        }
        sb.AppendLine($"{Displays.InstalledProfiles().Count} profiles installed in {Displays.ColorDirectory}");
        return sb.ToString();
    }
}
