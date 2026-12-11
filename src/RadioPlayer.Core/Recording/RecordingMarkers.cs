using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace RadioPlayer.Core.Recording;

/// <summary>A marker of a recording: "Marker 01" at <see cref="Frame"/> (samples from the start, at the recording's rate).</summary>
public sealed record RecordingMarker(int N, string Name, long Frame, double Seconds);

/// <summary>
/// Markers of a recording, kept the way Adobe Audition keeps them (as in BK Audio Player), so the file opens there and in other
/// editors with "Marker 01", "Marker 02" … at their places:
///   WAV — cue points with their names (the "cue " and "LIST adtl / labl" parts of the file);
///   MP3 — the XMP "CuePoint Markers" list in the file's ID3 tag (a PRIV frame named XMP);
///   any — a list beside the recording in the layout of Audition's own "Export markers" (Markers panel › Import markers reads it;
///         Excel opens it). A FLAC file has no place Audition reads markers from: it gets the list.
/// </summary>
public static class RecordingMarkers
{
    public static string MarkerName(int n) => $"Marker {n:00}";

    public static string CleanName(string? s)
    {
        var t = new string((s ?? "").Select(c => c < 32 || c == 127 ? ' ' : c).ToArray());
        t = string.Join(' ', t.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return t.Length > 80 ? t[..80].Trim() : t;
    }

    /// <summary>"Murli class 2026-12-09 06-30-00 markers.csv", beside the recording.</summary>
    public static string ListFile(string file)
        => Path.Combine(Path.GetDirectoryName(file) ?? "", Path.GetFileNameWithoutExtension(file) + " markers.csv");

    /// <summary>0:07.250 · 12:31.000 · 1:02:03.500 — Audition's "decimal" time.</summary>
    public static string DecimalTime(double secs)
    {
        long ms = Math.Max(0, (long)Math.Round(secs * 1000));
        long h = ms / 3600000, m = ms / 60000 % 60, s = ms / 1000 % 60;
        return $"{(h > 0 ? $"{h}:{m:00}" : m.ToString(CultureInfo.InvariantCulture))}:{s:00}.{ms % 1000:000}";
    }

    public static string CsvText(IReadOnlyList<RecordingMarker> marks, int rate)
    {
        static string Cell(string s) => s.Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ');
        var sb = new StringBuilder("Name\tStart\tDuration\tTime Format\tType\tDescription\r\n");
        foreach (var m in marks) sb.Append($"{Cell(m.Name)}\t{DecimalTime(m.Frame / (double)rate)}\t0:00.000\tdecimal\tCue\t\r\n");
        return sb.ToString();
    }

    public static void WriteList(string file, IReadOnlyList<RecordingMarker> marks, int rate)
        => File.WriteAllText(ListFile(file), CsvText(marks, rate), new UTF8Encoding(true));

    private static string Xml(string s) => s.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");

    public static string XmpPacket(IReadOnlyList<RecordingMarker> marks, int rate)
    {
        var sb = new StringBuilder();
        sb.Append("<?xpacket begin=\"﻿\" id=\"W5M0MpCehiHzreSzNTczkc9d\"?>\n");
        sb.Append("<x:xmpmeta xmlns:x=\"adobe:ns:meta/\">\n <rdf:RDF xmlns:rdf=\"http://www.w3.org/1999/02/22-rdf-syntax-ns#\">\n");
        sb.Append("  <rdf:Description rdf:about=\"\" xmlns:xmp=\"http://ns.adobe.com/xap/1.0/\" xmlns:xmpDM=\"http://ns.adobe.com/xmp/1.0/DynamicMedia/\">\n");
        sb.Append("   <xmp:CreatorTool>Radio Station Console</xmp:CreatorTool>\n   <xmpDM:Tracks>\n    <rdf:Bag>\n     <rdf:li rdf:parseType=\"Resource\">\n");
        sb.Append($"      <xmpDM:trackName>CuePoint Markers</xmpDM:trackName>\n      <xmpDM:trackType>Cue</xmpDM:trackType>\n      <xmpDM:frameRate>f{rate}</xmpDM:frameRate>\n");
        sb.Append("      <xmpDM:markers>\n       <rdf:Seq>\n");
        foreach (var m in marks)
            sb.Append($"        <rdf:li rdf:parseType=\"Resource\"><xmpDM:startTime>{Math.Max(0, m.Frame)}</xmpDM:startTime><xmpDM:name>{Xml(m.Name)}</xmpDM:name></rdf:li>\n");
        sb.Append("       </rdf:Seq>\n      </xmpDM:markers>\n     </rdf:li>\n    </rdf:Bag>\n   </xmpDM:Tracks>\n  </rdf:Description>\n </rdf:RDF>\n</x:xmpmeta>\n<?xpacket end=\"w\"?>");
        return sb.ToString();
    }

    /// <summary>The markers go into the finished file where its format has a place for them. True: they are in the file.</summary>
    public static bool Embed(string file, string format, IReadOnlyList<RecordingMarker> marks, int rate)
    {
        if (marks.Count == 0) return false;
        try
        {
            return format switch
            {
                "wav" => EmbedWav(file, marks),
                "mp3" => EmbedMp3(file, marks, rate),
                _ => false,
            };
        }
        catch { return false; }
    }

    // ---------------------------------------------------------------- WAV: "cue " + "LIST adtl" after the sound

    public static byte[] WavChunks(IReadOnlyList<RecordingMarker> marks)
    {
        var cue = new byte[12 + marks.Count * 24];
        Encoding.ASCII.GetBytes("cue ").CopyTo(cue, 0);
        BinaryPrimitives.WriteUInt32LittleEndian(cue.AsSpan(4), (uint)(4 + marks.Count * 24));
        BinaryPrimitives.WriteUInt32LittleEndian(cue.AsSpan(8), (uint)marks.Count);
        using var labels = new MemoryStream();
        for (int i = 0; i < marks.Count; i++)
        {
            int o = 12 + i * 24;
            uint pos = (uint)Math.Clamp(marks[i].Frame, 0, uint.MaxValue);
            BinaryPrimitives.WriteUInt32LittleEndian(cue.AsSpan(o), (uint)(i + 1));
            BinaryPrimitives.WriteUInt32LittleEndian(cue.AsSpan(o + 4), pos);
            Encoding.ASCII.GetBytes("data").CopyTo(cue, o + 8);
            BinaryPrimitives.WriteUInt32LittleEndian(cue.AsSpan(o + 20), pos);

            var text = Encoding.UTF8.GetBytes(marks[i].Name + "\0");
            var l = new byte[12 + text.Length + (text.Length & 1)];
            Encoding.ASCII.GetBytes("labl").CopyTo(l, 0);
            BinaryPrimitives.WriteUInt32LittleEndian(l.AsSpan(4), (uint)(4 + text.Length));
            BinaryPrimitives.WriteUInt32LittleEndian(l.AsSpan(8), (uint)(i + 1));
            text.CopyTo(l, 12);
            labels.Write(l);
        }
        var body = labels.ToArray();
        var list = new byte[12];
        Encoding.ASCII.GetBytes("LIST").CopyTo(list, 0);
        BinaryPrimitives.WriteUInt32LittleEndian(list.AsSpan(4), (uint)(4 + body.Length));
        Encoding.ASCII.GetBytes("adtl").CopyTo(list, 8);
        return cue.Concat(list).Concat(body).ToArray();
    }

    public static bool EmbedWav(string file, IReadOnlyList<RecordingMarker> marks)
    {
        using var fs = new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.Read);
        long size = fs.Length;
        var head = new byte[28];
        if (ReadFull(fs, head) < 28) return false;
        string kind = Encoding.ASCII.GetString(head, 0, 4);
        if ((kind != "RIFF" && kind != "RF64") || Encoding.ASCII.GetString(head, 8, 4) != "WAVE") return false;
        var add = WavChunks(marks);
        long at = size + (size & 1), total = at + add.Length;
        if (kind == "RIFF" && total - 8 > uint.MaxValue) return false;
        if (kind == "RF64" && Encoding.ASCII.GetString(head, 12, 4) != "ds64") return false;
        if (at > size) { fs.Position = size; fs.WriteByte(0); }
        fs.Position = at;
        fs.Write(add);
        var b = new byte[8];
        if (kind == "RIFF") { BinaryPrimitives.WriteUInt32LittleEndian(b, (uint)(total - 8)); fs.Position = 4; fs.Write(b, 0, 4); }
        else { BinaryPrimitives.WriteUInt64LittleEndian(b, (ulong)(total - 8)); fs.Position = 20; fs.Write(b, 0, 8); }
        return true;
    }

    // ---------------------------------------------------------------- MP3: a PRIV frame "XMP" in the ID3 tag at the start

    private static byte[] Synchsafe(int n) => new[] { (byte)((n >> 21) & 127), (byte)((n >> 14) & 127), (byte)((n >> 7) & 127), (byte)(n & 127) };
    private static int Unsynch(byte[] b, int o) => (b[o] << 21) | (b[o + 1] << 14) | (b[o + 2] << 7) | b[o + 3];

    private static byte[] PrivFrame(IReadOnlyList<RecordingMarker> marks, int rate, int ver)
    {
        var body = Encoding.Latin1.GetBytes("XMP\0").Concat(Encoding.UTF8.GetBytes(XmpPacket(marks, rate))).ToArray();
        var head = new byte[10];
        Encoding.ASCII.GetBytes("PRIV").CopyTo(head, 0);
        if (ver >= 4) Synchsafe(body.Length).CopyTo(head, 4);
        else BinaryPrimitives.WriteInt32BigEndian(head.AsSpan(4), body.Length);
        return head.Concat(body).ToArray();
    }

    public static bool EmbedMp3(string file, IReadOnlyList<RecordingMarker> marks, int rate)
    {
        byte[] newHead;
        long from;
        using (var fs = new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.Read))
        {
            var h = new byte[10];
            int got = ReadFull(fs, h);
            bool id3 = got == 10 && h[0] == 'I' && h[1] == 'D' && h[2] == '3';
            bool tagged = id3 && (h[3] == 3 || h[3] == 4) && (h[5] & 0xC0) == 0;     // (no unsynchronisation, no extended header)
            if (id3 && !tagged) return false;
            int ver = tagged ? h[3] : 4, tagLen = tagged ? Unsynch(h, 6) : 0;
            var tag = new byte[tagLen];
            if (tagLen > 0) { fs.Position = 10; if (ReadFull(fs, tag) < tagLen) return false; }
            int end = 0;                                         // where the tag's frames end and its empty room starts
            while (end + 10 <= tagLen && tag[end] != 0)
            {
                int len = ver >= 4 ? Unsynch(tag, end + 4) : BinaryPrimitives.ReadInt32BigEndian(tag.AsSpan(end + 4));
                if (len <= 0 || end + 10 + len > tagLen) return false;
                end += 10 + len;
            }
            var frame = PrivFrame(marks, rate, ver);
            if (tagged && end + frame.Length <= tagLen)
            {
                fs.Position = 10 + end;
                fs.Write(frame);
                return true;
            }
            // no room: the tag (its frames + the markers + a little room) and the sound go into a new file that takes the old one's place
            const int room = 2048;
            int newLen = end + frame.Length + room;
            if (newLen > 0x0FFFFFFF) return false;
            newHead = Encoding.ASCII.GetBytes("ID3").Concat(new byte[] { (byte)ver, 0, 0 }).Concat(Synchsafe(newLen))
                      .Concat(tag.Take(end)).Concat(frame).Concat(new byte[room]).ToArray();
            from = tagged ? 10 + tagLen : 0;
        }
        string tmp = file + ".markers.tmp";
        try
        {
            using (var outp = new FileStream(tmp, FileMode.Create, FileAccess.Write))
            using (var inp = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                outp.Write(newHead);
                inp.Position = from;
                inp.CopyTo(outp, 1 << 20);
            }
            File.Move(tmp, file, overwrite: true);
            return true;
        }
        catch
        {
            try { File.Delete(tmp); } catch { /* nothing left behind if it can be helped */ }
            throw;
        }
    }

    private static int ReadFull(Stream s, byte[] buf)
    {
        int n = 0;
        while (n < buf.Length)
        {
            int r = s.Read(buf, n, buf.Length - n);
            if (r <= 0) break;
            n += r;
        }
        return n;
    }
}
