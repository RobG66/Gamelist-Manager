using System;
using System.Collections.Generic;
using System.IO;

namespace Gamelist_Manager.Classes.Helpers;

internal static class M3uPlaylistHelper
{
    internal static bool IsPlaylist(string extension) =>
        extension.Equals(".m3u", StringComparison.OrdinalIgnoreCase) ||
        extension.Equals(".m3u8", StringComparison.OrdinalIgnoreCase);

    internal static void AddMembers(string playlist, HashSet<string> members)
    {
        string folder = Path.GetDirectoryName(Path.GetFullPath(playlist))!;
        var paths = new List<string>();
        try
        {
            foreach (string line in File.ReadLines(playlist))
            {
                string entry = line.Trim();
                if (entry.Length == 0 || entry.StartsWith('#') || entry.Contains("://", StringComparison.Ordinal))
                    continue;

                if (entry.Length >= 2 && entry[0] == '"' && entry[^1] == '"')
                    entry = entry[1..^1];

                if (string.IsNullOrWhiteSpace(entry))
                    continue;

                try
                {
                    // Resolve names against this playlist, never open a referenced path.
                    string path = Path.GetFullPath(entry.Replace('\\', Path.DirectorySeparatorChar), folder);
                    if (!IsPlaylist(Path.GetExtension(path)))
                        paths.Add(path);
                }
                catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
                {
                    // One malformed entry should not invalidate the rest of the playlist.
                    continue;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // An unreadable playlist must not hide any games.
            return;
        }

        members.UnionWith(paths);
    }
}
