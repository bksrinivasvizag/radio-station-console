using RadioPlayer.Controls;
using RadioPlayer.Core.Models;
using System.IO;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using RadioPlayer.Core.Remote;

namespace RadioPlayer;

/// <summary>The phone remote control: settings, start/stop and the QR code.</summary>
public partial class MainWindow
{
    private PlayerRemoteHost? _remoteHost;
    private RemoteServer? _remote;

    private void InitRemote(SynchronizationContext ui)
    {
        if (string.IsNullOrEmpty(_settings.RemoteKey)) _settings.RemoteKey = RemoteServer.NewKey();

        _remoteHost = new PlayerRemoteHost(_playlist, _engine, _library, _auto, _settings, ui);
        _remoteHost.YouTube = YtRemoteAdd;          // the phone's YouTube pane (MainWindow.YouTubeSchedule.cs)
        // things the phone changed: let the PC's own controls follow (these arrive on the UI thread)
        _remoteHost.VolumeChanged += v => SetMasterVolume(v / 100.0);
        _remoteHost.LoopChanged += on => RepeatCheck.IsChecked = on;
        _remoteHost.AutoModeChanged += _ => { UpdateAutoButton(); ShowAutoStatus(); };
        // (its Message is for the phones: the main window shows the same words by itself, without "Remote")

        _remote = new RemoteServer(_remoteHost, new RemoteOptions
        {
            Enabled = _settings.RemoteEnabled,
            Port = _settings.RemotePort,
            AccessKey = _settings.RemoteKey!,
            AllowLan = _settings.RemoteAllowLan,
        });

        RemoteEnabledCheck.IsChecked = _settings.RemoteEnabled;
        RemoteLanCheck.IsChecked = _settings.RemoteAllowLan;
        RemotePortBox.Text = _settings.RemotePort.ToString();
        RemoteKeyBox.Text = _settings.RemoteKey;
    }

    /// <summary>Starts, restarts or stops the server to match the settings, and shows what happened.</summary>
    private void RefreshRemote()
    {
        if (_remote == null) return;
        _remote.Options.Enabled = _settings.RemoteEnabled;
        _remote.Options.Port = _settings.RemotePort;
        _remote.Options.AccessKey = _settings.RemoteKey!;
        _remote.Options.AllowLan = _settings.RemoteAllowLan;

        if (!_settings.RemoteEnabled)
        {
            _remote.Stop();
            RemoteStatus.Text = "The remote control is off.";
            RemoteUrlBox.Text = "";
            UpdateRemoteButton();
            return;
        }
        if (_remote.Restart())
        {
            // MAC: the app adds no firewall rule on either system (the system asks by itself). The note names the Mac's question
            // ("Allow incoming network connections?") instead of Windows' "Private networks", and "this Mac" instead of "this PC".
            RemoteStatus.Text = _settings.RemoteAllowLan
                ? Ui.IsMac
                    ? $"On, port {_remote.Port}. Open this link on a phone connected to the same Wi-Fi. The first time, macOS may ask whether to allow incoming network connections: choose Allow."
                    : $"On, port {_remote.Port}. Open this link on a phone connected to the same Wi-Fi. The first time, Windows may ask to allow network access: choose Private networks."
                : $"On, port {_remote.Port}, for this {(Ui.IsMac ? "Mac" : "PC")} only (other devices cannot connect).";
            RemoteStatus.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
            RemoteUrlBox.Text = _remote.BestUrl;
        }
        else
        {
            RemoteStatus.Text = "The remote control could not start: " + _remote.LastError;
            RemoteStatus.SetResourceReference(TextBlock.ForegroundProperty, "DangerBrush");
            RemoteUrlBox.Text = "";
        }
        UpdateRemoteButton();
    }

    private void Remote_Changed(object? sender, RoutedEventArgs e)
    {
        if (_remote == null || _loadingSettings) return;
        _settings.RemoteEnabled = RemoteEnabledCheck.IsChecked == true;
        _settings.RemoteAllowLan = RemoteLanCheck.IsChecked == true;
        if (int.TryParse((RemotePortBox.Text ?? "").Trim(), out int port) && port is >= 1024 and <= 65535) _settings.RemotePort = port;
        else RemotePortBox.Text = _settings.RemotePort.ToString();
        _settings.Save();
        RefreshRemote();
    }

    private void RemoteNewKey_Click(object? sender, RoutedEventArgs e)
    {
        if (!Ui.Confirm(this, "Make a new key?\n\nPhones that use the old link or QR code will be locked out until you share the new one.")) return;
        _settings.RemoteKey = RemoteServer.NewKey();
        RemoteKeyBox.Text = _settings.RemoteKey;
        _settings.Save();
        RefreshRemote();
    }

    private void RemoteCopy_Click(object? sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(RemoteUrlBox.Text)) { SetStatus("Turn the remote control on first."); return; }
        try { Ui.CopyText(RemoteUrlBox.Text); SetStatus("Remote link copied."); }
        catch (Exception ex) { SetStatus("Could not copy: " + ex.Message, true); }
    }

    private void RemoteQr_Click(object? sender, RoutedEventArgs e)
    {
        if (_remote is not { IsRunning: true })
        {
            Ui.Info(this, "Turn the remote control on first, then scan the code with the phone camera.");
            return;
        }
        var url = _remote.BestUrl;
        Bitmap image;
        using (var ms = new MemoryStream(RemoteQr.QrPng(url)))
            image = new Bitmap(ms);                    // (Core's QRCoder makes the PNG; read whole here, so the stream can go)

        var root = new StackPanel { Margin = new Thickness(20) };
        // a QR code needs a light background to be scanned, whatever the theme is
        var picture = new Image { Source = image, Width = 260, Height = 260, Stretch = Stretch.Uniform };
        RenderOptions.SetBitmapInterpolationMode(picture, BitmapInterpolationMode.None);      // (sharp squares, as WPF's SnapsToDevicePixels)
        root.Children.Add(new Border
        {
            Background = Brushes.White,
            Padding = new Thickness(12),
            CornerRadius = new CornerRadius(8),
            HorizontalAlignment = HorizontalAlignment.Center,
            Child = picture,
        });
        var text = Ui.Text("Scan with the phone camera, on the same Wi-Fi.\n" + url, muted: true, size: 12);
        text.Margin = new Thickness(0, 12, 0, 0);
        text.TextAlignment = TextAlignment.Center;
        root.Children.Add(text);
        var close = Ui.Button("Close", null, primary: true, minWidth: 90);
        close.IsCancel = true;
        close.IsDefault = true;
        root.Children.Add(Ui.ButtonBar(close));
        var win = Ui.Dialog(this, "Remote control QR code", 400, 200, root, resizable: false);
        CornerHelp.Attach(win, WindowHelp.RemoteQr);
        win.SizeToContent = SizeToContent.Height;
        close.Click += (_, _) => win.Close();
        win.Closed += (_, _) => image.Dispose();
        Ui.ShowDialog(win, this);
    }
}
