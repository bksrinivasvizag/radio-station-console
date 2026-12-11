using TagLib;

namespace RadioPlayer.Core.Models;

/// <summary>Tag + duration information for one audio file.</summary>
public class TrackInfo
{
    public string Path { get; set; } = "";
    public string Title { get; set; } = "";
    public string Artist { get; set; } = "";
    public string Album { get; set; } = "";
    public string Genre { get; set; } = "";
    public uint Year { get; set; }
    public TimeSpan Duration { get; set; }

    public string DisplayName => string.IsNullOrWhiteSpace(Artist) ? Title : $"{Artist} - {Title}";

    public static readonly HashSet<string> AudioExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp3", ".wav", ".flac", ".ogg", ".m4a", ".aac", ".wma", ".aif", ".aiff", ".opus", ".mp4"
    };

    public static bool IsAudioFile(string path) => AudioExtensions.Contains(System.IO.Path.GetExtension(path));

    /// <summary>"MP3 128 kbit/s": the file type and its bit rate (only the type when the file cannot be read).</summary>
    public static string ReadFormat(string path)
    {
        string ext = System.IO.Path.GetExtension(path).TrimStart('.').ToUpperInvariant();
        try
        {
            using var f = TagLib.File.Create(path);
            int kbps = f.Properties.AudioBitrate;
            return kbps > 0 ? $"{ext} {kbps} kbit/s" : ext;
        }
        catch { return ext; }
    }

    /// <summary>Reads tags with TagLib; falls back to the file name when tags are missing or unreadable.</summary>
    /// <summary>The name of a song that is an internet address (a YouTube live stream): set by the front end, which keeps them.</summary>
    public static Func<string, (string Title, string Artist)?>? StreamInfo { get; set; }

    public static TrackInfo Read(string path)
    {
        if (Audio.AudioBackend.IsStream(path))
        {
            var named = StreamInfo?.Invoke(path);
            return new TrackInfo { Path = path, Title = named?.Title ?? "YouTube live", Artist = named?.Artist ?? "YouTube live", Album = "YouTube" };
        }
        var info = new TrackInfo { Path = path };
        try
        {
            using var f = TagLib.File.Create(path);
            info.Title = f.Tag.Title ?? "";
            info.Artist = f.Tag.FirstPerformer ?? f.Tag.FirstAlbumArtist ?? "";
            info.Album = f.Tag.Album ?? "";
            info.Genre = f.Tag.FirstGenre ?? "";
            info.Year = f.Tag.Year;
            info.Duration = f.Properties.Duration;
        }
        catch
        {
            // unreadable tags: handled by the filename fallback below
        }

        if (string.IsNullOrWhiteSpace(info.Title))
        {
            var name = System.IO.Path.GetFileNameWithoutExtension(path);
            var sep = name.IndexOf(" - ", StringComparison.Ordinal);
            if (sep > 0 && string.IsNullOrWhiteSpace(info.Artist))
            {
                info.Artist = name[..sep].Trim();
                info.Title = name[(sep + 3)..].Trim();
            }
            else
            {
                info.Title = name;
            }
        }
        return info;
    }
}
