using RadioPlayer.Core.Models;

namespace RadioPlayer.Core.Services;

/// <summary>
/// Which controls of the window are hidden. Every control that can be hidden has a stable key such as "transport.stop";
/// the keys the user hid are stored in the settings. The UI layer registers its controls, asks <see cref="IsHidden"/>
/// and listens to <see cref="Changed"/>. Same idea as the Show / hide section of BK Audio Player.
/// </summary>
public sealed class ControlVisibility
{
    private readonly AppSettings _settings;

    public ControlVisibility(AppSettings settings) => _settings = settings;

    /// <summary>Raised after any change, so the window can re-apply visibility.</summary>
    public event Action? Changed;

    public bool IsHidden(string key) => _settings.HiddenControls.Contains(key, StringComparer.OrdinalIgnoreCase);

    /// <summary>A list column's width and place as the user left it (null: as made).</summary>
    public ColumnState? ColumnOf(string key) => _settings.ColumnStates.TryGetValue(key, out var s) ? s : null;

    public void SetColumn(string key, ColumnState? state)
    {
        if (state == null) _settings.ColumnStates.Remove(key);
        else _settings.ColumnStates[key] = state;
    }

    public IReadOnlyList<string> Hidden => _settings.HiddenControls;

    public void SetHidden(string key, bool hidden) => SetHidden(new[] { key }, hidden);

    public void SetHidden(IEnumerable<string> keys, bool hidden)
    {
        bool changed = false;
        foreach (var key in keys)
        {
            bool now = IsHidden(key);
            if (hidden && !now) { _settings.HiddenControls.Add(key); changed = true; }
            else if (!hidden && now)
            {
                _settings.HiddenControls.RemoveAll(k => string.Equals(k, key, StringComparison.OrdinalIgnoreCase));
                changed = true;
            }
        }
        if (changed) Changed?.Invoke();
    }

    public void ShowAll()
    {
        if (_settings.HiddenControls.Count == 0) return;
        _settings.HiddenControls.Clear();
        Changed?.Invoke();
    }

    // ------------------------------------------------------------ profiles: each person's own view, kept under a name

    public IReadOnlyList<ViewProfile> Profiles => _settings.ViewProfiles;

    /// <summary>The profile picked last, or null.</summary>
    public ViewProfile? ActiveProfile => Find(_settings.ActiveViewProfile);

    /// <summary>True when what is hidden now is not what the active profile holds (ticks changed since it was picked or saved).</summary>
    public bool ActiveProfileChanged
        => ActiveProfile is { } p && !new HashSet<string>(p.Hidden, StringComparer.OrdinalIgnoreCase).SetEquals(_settings.HiddenControls);

    public ViewProfile? Find(string? name)
        => string.IsNullOrWhiteSpace(name) ? null
         : _settings.ViewProfiles.FirstOrDefault(p => string.Equals(p.Name, name.Trim(), StringComparison.CurrentCultureIgnoreCase));

    /// <summary>Puts a profile on screen: exactly what it shows is shown, the rest is hidden.</summary>
    public bool UseProfile(string name)
    {
        if (Find(name) is not { } p) return false;
        _settings.ActiveViewProfile = p.Name;
        _settings.HiddenControls.Clear();
        _settings.HiddenControls.AddRange(p.Hidden.Distinct(StringComparer.OrdinalIgnoreCase));
        Changed?.Invoke();
        return true;
    }

    /// <summary>Keeps what is on screen now under this name (a profile of that name is replaced), and makes it the active one.</summary>
    public ViewProfile SaveProfile(string name)
    {
        name = CleanName(name);
        if (name.Length == 0) throw new ArgumentException("A profile needs a name.", nameof(name));
        var p = Find(name);
        if (p == null) { p = new ViewProfile { Name = name }; _settings.ViewProfiles.Add(p); }
        p.Hidden = _settings.HiddenControls.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        p.Saved = DateTime.Now;
        _settings.ActiveViewProfile = p.Name;
        Changed?.Invoke();
        return p;
    }

    public bool RenameProfile(string name, string newName)
    {
        newName = CleanName(newName);
        if (newName.Length == 0 || Find(name) is not { } p) return false;
        if (Find(newName) is { } other && other != p) return false;      // (two profiles never share a name)
        bool active = string.Equals(_settings.ActiveViewProfile, p.Name, StringComparison.CurrentCultureIgnoreCase);
        p.Name = newName;
        if (active) _settings.ActiveViewProfile = newName;
        Changed?.Invoke();
        return true;
    }

    /// <summary>Deletes a profile. What is on screen stays as it is.</summary>
    public bool DeleteProfile(string name)
    {
        if (Find(name) is not { } p) return false;
        _settings.ViewProfiles.Remove(p);
        if (string.Equals(_settings.ActiveViewProfile, p.Name, StringComparison.CurrentCultureIgnoreCase)) _settings.ActiveViewProfile = "";
        Changed?.Invoke();
        return true;
    }

    /// <summary>No profile is active any more (what is on screen stays).</summary>
    public void LeaveProfile()
    {
        if (_settings.ActiveViewProfile.Length == 0) return;
        _settings.ActiveViewProfile = "";
        Changed?.Invoke();
    }

    /// <summary>A profile's name: one line, single spaces, at most 40 characters.</summary>
    public static string CleanName(string? name)
    {
        string s = string.Join(' ', (name ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return s.Length > 40 ? s[..40].Trim() : s;
    }

    /// <summary>A preset: hide every known control except the ones listed (e.g. a "Simple" view).</summary>
    public void ShowOnly(IEnumerable<string> keep, IEnumerable<string> allKeys)
    {
        var keepSet = new HashSet<string>(keep, StringComparer.OrdinalIgnoreCase);
        _settings.HiddenControls.Clear();
        _settings.HiddenControls.AddRange(allKeys.Where(k => !keepSet.Contains(k)).Distinct(StringComparer.OrdinalIgnoreCase));
        Changed?.Invoke();
    }
}
