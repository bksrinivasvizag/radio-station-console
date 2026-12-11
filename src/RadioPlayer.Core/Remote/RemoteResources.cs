using System.Collections.Concurrent;
using System.Reflection;

namespace RadioPlayer.Core.Remote;

/// <summary>The phone page (Remote\Web\*), embedded in the assembly with the logical names <c>remote/index.html</c> etc.</summary>
internal static class RemoteResources
{
    private static readonly ConcurrentDictionary<string, byte[]?> Cache = new();

    public static byte[]? Get(string file)
        => Cache.GetOrAdd(file, f =>
        {
            using var s = typeof(RemoteResources).Assembly.GetManifestResourceStream("remote/" + f);
            if (s == null) return null;
            using var ms = new MemoryStream();
            s.CopyTo(ms);
            return ms.ToArray();
        });

    public static string? GetText(string file)
        => Get(file) is { } b ? System.Text.Encoding.UTF8.GetString(b).TrimStart('﻿') : null;
}
