using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json;
using RadioPlayer.Core.Models;

namespace RadioPlayer.Core.Services;

public sealed class CartPad : INotifyPropertyChanged
{
    private string _title = "";
    private string _path = "";
    private string _color = "#3A4A63";
    private bool _isPlaying;

    public int Index { get; set; }
    public string Title { get => _title; set => Set(ref _title, value); }
    public string Path { get => _path; set { Set(ref _path, value); OnChanged(nameof(IsEmpty)); } }
    public string Color { get => _color; set => Set(ref _color, value); }

    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsEmpty => string.IsNullOrEmpty(_path);

    /// <summary>Keyboard shortcut shown on the pad: F1–F12, then Shift+F1–F12.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string HotkeyLabel => Index < 12 ? $"F{Index + 1}" : $"⇧F{Index - 11}";

    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsPlaying { get => _isPlaying; set => Set(ref _isPlaying, value); }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnChanged(string n) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));
    private void Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        OnChanged(name!);
    }
}

/// <summary>A grid of instant-play pads (jingles, sweepers, ads) persisted to JSON.</summary>
public sealed class CartWallService
{
    public const int PadCount = 24;
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private readonly string _file;

    public IReadOnlyList<CartPad> Pads { get; }

    public CartWallService(string? file = null)
    {
        _file = file ?? System.IO.Path.Combine(AppSettings.DataDir, "cartwall.json");
        var pads = Enumerable.Range(0, PadCount).Select(i => new CartPad { Index = i }).ToList();
        try
        {
            if (File.Exists(_file))
            {
                var saved = JsonSerializer.Deserialize<List<CartPad>>(File.ReadAllText(_file)) ?? new();
                foreach (var s in saved.Where(s => s.Index >= 0 && s.Index < PadCount))
                {
                    var p = pads[s.Index];
                    p.Title = s.Title;
                    p.Path = s.Path;
                    p.Color = s.Color;
                }
            }
        }
        catch { /* ignore corrupt file */ }
        Pads = pads;
    }

    public void Assign(CartPad pad, string path)
    {
        pad.Path = path;
        pad.Title = System.IO.Path.GetFileNameWithoutExtension(path);
        Save();
    }

    public void Clear(CartPad pad)
    {
        pad.Path = "";
        pad.Title = "";
        Save();
    }

    public void Save()
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(_file)!);
        File.WriteAllText(_file, JsonSerializer.Serialize(Pads.Where(p => !p.IsEmpty || !string.IsNullOrEmpty(p.Title)).ToList(), Json));
    }
}
