using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Gamelist_Manager.Classes.Helpers
{
    public static class EmuMoviesTextSearchHelper
    {
        private const int MaxCacheEntries = 50;

        private static readonly Dictionary<List<string>, Lazy<MediaIndex>> CachedLists
            = new(ReferenceEqualityComparer.Instance);

        private static readonly LinkedList<List<string>> CacheUsageOrder = new LinkedList<List<string>>();
        private static readonly Lock CacheLock = new Lock();

        // Cache for normalized search terms — compute all matching passes once per unique input
        private static readonly ConcurrentDictionary<string, SearchKeys> NormalizedSearchCache
            = new(StringComparer.Ordinal);

        private static readonly HashSet<string> StopWordsSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        { "the", "a", "an", "and", "in", "of", "on", "at", "for", "by", "to", "is", "it" };

        private static readonly Regex BracketRegex = new Regex(@"\([^)]*\)|\[.*?\]", RegexOptions.Compiled);
        private static readonly Regex NonWordRegex = new Regex(@"[\W_]+", RegexOptions.Compiled);

        // X is also a literal series name (Mega Man X and Mega Man 10 are different games).
        private static readonly Dictionary<string, string> RomanNumerals = new(StringComparer.Ordinal)
        {
            ["i"] = "1", ["ii"] = "2", ["iii"] = "3", ["iv"] = "4", ["v"] = "5",
            ["vi"] = "6", ["vii"] = "7", ["viii"] = "8", ["ix"] = "9",
            ["xi"] = "11", ["xii"] = "12", ["xiii"] = "13", ["xiv"] = "14"
        };

        internal readonly record struct SearchKeys(string Exact, string Tagged, string Title, string Relaxed);

        // Only the mixed filename/title helper accepts extensions. The scraper knows
        // which inputs are files and strips their real extension exactly once.
        private static readonly HashSet<string> MediaExtensions = new(StringComparer.OrdinalIgnoreCase)
        {
            ".png", ".jpg", ".jpeg", ".webp", ".gif", ".bmp", ".tif", ".tiff", ".svg",
            ".mp4", ".avi", ".flv", ".mkv", ".mov", ".webm", ".wmv", ".m4v",
            ".mp3", ".ogg", ".flac", ".wav", ".m4a", ".pdf", ".zip", ".7z"
        };

        private static string StripMediaExtension(string text) =>
            MediaExtensions.Contains(Path.GetExtension(text)) ? Path.GetFileNameWithoutExtension(text) : text;

        public static string NormalizeText(string text) =>
            string.IsNullOrWhiteSpace(text) ? string.Empty : BuildKeys(StripMediaExtension(text)).Relaxed;

        /// <summary>
        /// Returns a cached normalized form of the input - use this instead of calling
        /// NormalizeText directly when the same search term may appear multiple times.
        /// </summary>
        public static string GetNormalizedCached(string text) =>
            string.IsNullOrWhiteSpace(text) ? string.Empty : GetTitleKeys(StripMediaExtension(text)).Relaxed;

        internal static SearchKeys GetTitleKeys(string title) =>
            NormalizedSearchCache.GetOrAdd(title, static t => BuildKeys(t));

        private static SearchKeys BuildKeys(string title)
        {
            string text = RemoveDiacritics(title).ToLowerInvariant();
            string bare = BracketRegex.Replace(text, " ");
            string tagged = bare == text ? string.Empty : NonWordRegex.Replace(text, " ").Trim();
            // Trim before the length check so a removed region cannot change short titles.
            string words = NonWordRegex.Replace(bare, " ").Trim();
            string strict = words.Replace(" ", string.Empty);
            var relaxed = new StringBuilder(words.Length);
            foreach (string word in words.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                if (words.Length > 7 && StopWordsSet.Contains(word))
                    continue;

                relaxed.Append(RomanNumerals.GetValueOrDefault(word, word));
            }

            return new(title, tagged, strict, relaxed.Length == 0 ? strict : relaxed.ToString());
        }

        private static string RemoveDiacritics(string text)
        {
            var normalizedString = text.Normalize(NormalizationForm.FormD);

            if (normalizedString.Length <= 256)
            {
                Span<char> buffer = stackalloc char[normalizedString.Length];
                var index = 0;

                foreach (char c in normalizedString)
                {
                    if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
                        buffer[index++] = c;
                }

                return new string(buffer[..index]).Normalize(NormalizationForm.FormC);
            }
            else
            {
                var sb = new StringBuilder(normalizedString.Length);
                foreach (char c in normalizedString)
                {
                    if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
                        sb.Append(c);
                }
                return sb.ToString().Normalize(NormalizationForm.FormC);
            }
        }

        private sealed class MediaIndex
        {
            private readonly Dictionary<string, string?> _exact = new(StringComparer.OrdinalIgnoreCase);
            private readonly Dictionary<string, string?> _tagged = new();
            private readonly Dictionary<string, string?> _titles = new();
            private readonly Dictionary<string, string?> _relaxed = new();

            public MediaIndex(List<string> names)
            {
                static SearchKeys Keys(string name) => BuildKeys(Path.GetFileNameWithoutExtension(name));

                // Parallelize normalization only. Publish the completed index to all readers.
                var keys = names.Count > 2000
                    ? names.AsParallel().AsOrdered().Select(Keys).ToArray()
                    : names.Select(Keys).ToArray();

                for (int i = 0; i < names.Count; i++)
                {
                    Add(_exact, keys[i].Exact, names[i]);
                    Add(_tagged, keys[i].Tagged, names[i]);
                    Add(_titles, keys[i].Title, names[i]);
                    Add(_relaxed, keys[i].Relaxed, names[i]);
                }
            }

            // A null value records a tie. Neither list order nor worker timing should
            // decide which game's artwork to download. Identical repeats are harmless.
            private static void Add(Dictionary<string, string?> map, string key, string name)
            {
                if (key.Length != 0 && !map.TryAdd(key, name) && map[key] != name)
                    map[key] = null;
            }

            public string? Exact(string key) => _exact.GetValueOrDefault(key);
            public string? Relaxed(string key) => _relaxed.GetValueOrDefault(key);

            public string? Find(SearchKeys file, SearchKeys title) =>
                Exact(file.Exact) ?? Exact(title.Exact)
                ?? _tagged.GetValueOrDefault(file.Tagged) ?? _tagged.GetValueOrDefault(title.Tagged)
                ?? _titles.GetValueOrDefault(file.Title) ?? _titles.GetValueOrDefault(title.Title)
                ?? Relaxed(file.Relaxed) ?? Relaxed(title.Relaxed);
        }

        private static MediaIndex GetIndex(List<string> names)
        {
            Lazy<MediaIndex> index;
            lock (CacheLock)
            {
                if (CachedLists.TryGetValue(names, out var existing))
                {
                    index = existing;
                    CacheUsageOrder.Remove(names);
                }
                else
                {
                    if (CachedLists.Count >= MaxCacheEntries)
                    {
                        CachedLists.Remove(CacheUsageOrder.First!.Value);
                        CacheUsageOrder.RemoveFirst();
                    }

                    index = new Lazy<MediaIndex>(() => new MediaIndex(names));
                    CachedLists.Add(names, index);
                }
                CacheUsageOrder.AddLast(names);
            }

            // Only workers using this list wait for its first build.
            return index.Value;
        }

        public static void EnsureCached(List<string> names) => _ = GetIndex(names);

        internal static string? FindBestMatch(SearchKeys file, SearchKeys title, List<string> names) =>
            GetIndex(names).Find(file, title);

        public static string? FindExactMatch(string searchName, List<string> names) =>
            GetIndex(names).Exact(searchName);

        /// <summary>
        /// Standard overload - normalizes searchName internally (cached).
        /// </summary>
        public static string? FindTextMatch(string searchName, List<string> names)
        {
            var keys = GetTitleKeys(StripMediaExtension(searchName));
            return GetIndex(names).Find(keys, keys);
        }

        /// <summary>
        /// Fast overload - accepts an already-normalized search term, skipping NormalizeText entirely.
        /// Use when the caller pre-normalizes search terms (e.g. batch scraping).
        /// </summary>
        public static string? FindTextMatchNormalized(string normalizedSearchName, List<string> names) =>
            GetIndex(names).Relaxed(normalizedSearchName);

        public static string? FindTextMatchSingle(string searchName, string fileName)
        {
            if (string.IsNullOrEmpty(fileName))
                return null;

            string normalizedSearch = GetNormalizedCached(searchName);
            string normalizedFile = GetNormalizedCached(fileName);

            return normalizedSearch.Length > 0 && string.Equals(normalizedSearch, normalizedFile, StringComparison.OrdinalIgnoreCase)
                ? fileName
                : null;
        }

        public static void ClearCache()
        {
            lock (CacheLock)
            {
                CachedLists.Clear();
                CacheUsageOrder.Clear();
            }
            NormalizedSearchCache.Clear();
        }

        public static void ClearCache(List<string> names)
        {
            lock (CacheLock)
            {
                CachedLists.Remove(names);
                CacheUsageOrder.Remove(names);
            }
        }
    }

    public static class MediaScannerHelper
    {
        public static async Task<List<MediaSearchItem>> ScanMediaAsync(
            string folderToScan,
            List<(string RomPath, string Name)> romList,
            string mediaType,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrEmpty(folderToScan) || !Directory.Exists(folderToScan))
                throw new DirectoryNotFoundException($"Folder not found: {folderToScan}");

            var mediaFiles = Directory.GetFiles(folderToScan, "*.*", SearchOption.TopDirectoryOnly)
                .Select(f => new { FileName = Path.GetFileName(f), FullPath = f })
                .ToList();

            // Build normalized media dict — collision-safe
            var normalizedMediaDict = mediaFiles
                .AsParallel()
                .WithCancellation(cancellationToken)
                .GroupBy(m => EmuMoviesTextSearchHelper.NormalizeText(m.FileName), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().FullPath, StringComparer.OrdinalIgnoreCase);

            // Pre-normalize all ROM names once before the parallel loop
            var normalizedRomList = romList
                .AsParallel()
                .WithCancellation(cancellationToken)
                .Select(r => new
                {
                    r.RomPath,
                    NormalizedPath = FilePathHelper.NormalizeRomName(r.RomPath),
                    NormalizedName = EmuMoviesTextSearchHelper.GetNormalizedCached(r.Name)
                })
                .ToList();

            var foundMedia = new ConcurrentBag<MediaSearchItem>();

            await Task.Run(() =>
            {
                Parallel.ForEach(normalizedRomList, new ParallelOptions { CancellationToken = cancellationToken }, rom =>
                {
                    string? matchedFile;

                    if (normalizedMediaDict.TryGetValue(rom.NormalizedPath, out var match))
                        matchedFile = match;
                    else
                        normalizedMediaDict.TryGetValue(rom.NormalizedName, out matchedFile);

                    if (!string.IsNullOrEmpty(matchedFile))
                    {
                        foundMedia.Add(new MediaSearchItem
                        {
                            RomPath = rom.RomPath,
                            MediaType = mediaType,
                            MatchedFile = matchedFile
                        });
                    }
                });
            }, cancellationToken);

            return foundMedia.ToList();
        }
    }

    public class MediaSearchItem
    {
        public string RomPath { get; set; } = string.Empty;
        public string MediaType { get; set; } = string.Empty;
        public string MatchedFile { get; set; } = string.Empty;
    }
}
