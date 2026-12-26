using System.IO;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using RadioPlayer.Controls;
using RadioPlayer.Core.Models;
using RadioPlayer.Core.Recording;
using RadioPlayer.Core.Services;

namespace RadioPlayer;

/// <summary>
/// The recorders 1, 2 and 3 (Core's <see cref="RecorderRack"/>), beside the Recorder (MainWindow.Recorder.cs): each has its own times, sound,
/// format and folder, and all can record at the same time. The button "REC 1 2 3" beside AUTO shows which one records, and opens their window.
/// </summary>
public partial class MainWindow
{
    private RecorderRack _rack = null!;
    private RecordersWindow? _rackWin;
    private readonly Painter _rackPaint = new();

    private void InitRack()
    {
        _rack = new RecorderRack(_settings.Recorders, () => _engine, a => Dispatcher.UIThread.Post(a));
        foreach (var u in _rack.Units)
        {
            u.Changed += RackChanged;
            u.Save += () => { try { _settings.Save(); } catch { /* the recording goes on; the next save tries again */ } };
            u.Said += (words, problem) =>
            {
                if (_shuttingDown) return;
                SetStatus(words, problem);
                _log.LogSystem(words);
            };
        }
        RackUi();
    }

    /// <summary>Every 60 ms (from the Recorder's timer): the level bars; now and then the words; once a second what is due.</summary>
    private void RackTick(int tick)
    {
        _rackWin?.Meters();
        if (tick % 4 == 0 && _rackWin != null && _rack.AnyRecording) _rackWin.Refresh();
        if (tick % 16 != 0) return;
        _ = RackDue();
        RackUi();
    }

    private async Task RackDue()
    {
        try { await _rack.TickAsync(DateTime.Now); }
        catch (Exception ex) { _log.LogSystem("Recorders 1, 2, 3: " + ex.Message); }          // (the next second tries again)
    }

    private void RackChanged()
    {
        if (!_shuttingDown) RackUi();
    }

    /// <summary>The numbers beside AUTO: red while it records, orange when it needs a look.</summary>
    private void RackUi()
    {
        var now = DateTime.Now;
        var boxes = new[] { (Rack1, Rack1Text), (Rack2, Rack2Text), (Rack3, Rack3Text) };
        for (int i = 0; i < boxes.Length; i++)
        {
            var u = _rack.Units[i];
            var (box, text) = boxes[i];
            bool warn = u.State(now).Warn;
            _rackPaint.Set(text, TextBlock.ForegroundProperty, warn ? "WarnBrush" : u.IsRecording ? "MuteOnBrush" : "MutedBrush");
            _rackPaint.Set(box, Border.BackgroundProperty, u.IsRecording ? "MuteOnBgBrush" : "");
        }
        ToolTip.SetTip(RackBtn, "Recorders 1, 2, 3: record at set times, all at the same time\n" + _rack.Words(now));
        _rackWin?.Refresh();
    }

    private void Rack_Click(object? sender, RoutedEventArgs e) => OpenRack();

    private void OpenRack(Window? owner = null)
    {
        if (_rackWin != null) { _rackWin.Window.Activate(); return; }
        var w = new RecordersWindow(owner ?? this, _rack, RackSettings, RackFolder);
        w.Window.Closed += (_, _) => _rackWin = null;
        _rackWin = w;
        Ui.Show(w.Window, owner ?? this);
    }

    private void RackSettings(RecorderUnit u)
    {
        if (!OpOk(OperatorArea.RecordingSchedules, "Recording schedules are locked. Type the PIN to open them.")) return;     // (the operator lock)
        if (RecorderSettingsWindow.Show(_rackWin?.Window ?? this, u, OpLockedTag) is not { } s) return;
        u.Use(s);
        SetStatus($"{u.Name}: saved. {u.State(DateTime.Now).Words}");
    }

    private void RackFolder(RecorderUnit u)
    {
        try
        {
            Directory.CreateDirectory(u.Folder);
            Ui.OpenPath(u.Folder);
        }
        catch (Exception ex) { SetStatus("Could not open the folder: " + ex.Message, true); }
    }
}
