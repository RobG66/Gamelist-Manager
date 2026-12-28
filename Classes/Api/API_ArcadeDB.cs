using Gamelist_Manager.Models;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Gamelist_Manager.Classes.Api
{
    internal class API_ArcadeDB
    {
        private const string ApiUrl = "https://adb.arcadeitalia.net/service_scraper.php";
        private readonly HttpClient _httpClient;

        public API_ArcadeDB(HttpClient httpClient)
        {
            _httpClient = httpClient;
        }

        private static async Task<string> ReadJsonAsync(HttpContent content, CancellationToken cancellationToken)
        {
            // Check the payload so missing gzip headers and already decoded responses both work.
            byte[] bytes = await content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
            if (bytes is not [0x1F, 0x8B, ..])
                return await content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);

            using var input = new MemoryStream(bytes, writable: false);
            using var gzip = new GZipStream(input, CompressionMode.Decompress);
            using var decoded = new StreamContent(gzip);
            decoded.Headers.ContentType = content.Headers.ContentType;
            const int maxDecodedBytes = 16 * 1024 * 1024;
            await decoded.LoadIntoBufferAsync(maxDecodedBytes, cancellationToken).ConfigureAwait(false);
            return await decoded.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        }

        private async Task<JsonElement?> FetchResultAsync(string query, string romName, CancellationToken cancellationToken)
        {
            string url = $"{ApiUrl}?ajax={query}&game_name={Uri.EscapeDataString(romName)}";
            using var response = await _httpClient.GetAsync(url, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                string request = query == "query_mame_media" ? "media" : "metadata";
                string retry = response.Headers.RetryAfter is { } after ? $" Retry-After: {after}." : string.Empty;
                throw new HttpRequestException(
                    $"HTTP {(int)response.StatusCode} ({request}) {response.ReasonPhrase}. Request URL length: {url.Length}.{retry}",
                    null, response.StatusCode);
            }
            string json = await ReadJsonAsync(response.Content, cancellationToken).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object ||
                !doc.RootElement.TryGetProperty("result", out var results) ||
                results.ValueKind != JsonValueKind.Array ||
                (results.GetArrayLength() > 0 && results[0].ValueKind != JsonValueKind.Object))
                throw new JsonException($"Invalid ArcadeDB {query} result.");

            return results.GetArrayLength() == 0 ? null : results[0].Clone();
        }

        private static bool SaveToCache(string json, string cacheFolder, string romName)
        {
            if (string.IsNullOrEmpty(cacheFolder) || string.IsNullOrEmpty(json))
                return false;

            string filePath = Path.Combine(cacheFolder, $"{romName}.json");
            string tmpPath = filePath + ".tmp";

            try
            {
                Directory.CreateDirectory(cacheFolder);
                File.WriteAllText(tmpPath, json);
                File.Move(tmpPath, filePath, overwrite: true);
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Ignore cache write errors
                try { File.Delete(tmpPath); } catch { }
                return false;
            }
        }

        private static JsonElement? ReadFromCache(string romName, string cacheFolder)
        {
            if (string.IsNullOrEmpty(cacheFolder))
                return null;

            string filePath = Path.Combine(cacheFolder, $"{romName}.json");

            if (!File.Exists(filePath))
                return null;

            try
            {
                string json = File.ReadAllText(filePath);

                if (string.IsNullOrWhiteSpace(json))
                {
                    try { File.Delete(filePath); } catch { }
                    return null;
                }

                using var doc = JsonDocument.Parse(json);
                return doc.RootElement.Clone();
            }
            catch
            {
                try { File.Delete(filePath); } catch { }
                return null;
            }
        }

        private static JsonElement MergeJsonElements(JsonElement? metadata, JsonElement? media)
        {
            var merged = new Dictionary<string, JsonElement>();

            // Add all properties from metadata first
            if (metadata.HasValue)
            {
                foreach (var prop in metadata.Value.EnumerateObject())
                {
                    merged[prop.Name] = prop.Value.Clone();
                }
            }

            // Overlay properties from media (overwrites duplicates)
            if (media.HasValue)
            {
                foreach (var prop in media.Value.EnumerateObject())
                {
                    merged[prop.Name] = prop.Value.Clone();
                }
            }

            // Serialize to JSON and parse back to JsonElement
            string mergedJson = JsonSerializer.Serialize(merged);
            using var doc = JsonDocument.Parse(mergedJson);
            return doc.RootElement.Clone();
        }

        private static string GetFileExtension(string mediaName)
        {
            string extension = "png";
            if (mediaName == "video")
                extension = "mp4";

            if (mediaName == "manual")
                extension = "pdf";

            return extension;
        }

        private static string GetPropertyValue(JsonElement element, string propertyName)
        {
            if (element.TryGetProperty(propertyName, out var value) && value.ValueKind != JsonValueKind.Null)
                return value.ToString();

            return string.Empty;
        }

        private static void AddMedia(ScrapedGameData data, JsonElement element, string sourceProperty, string mediaType)
        {
            if (string.IsNullOrEmpty(sourceProperty))
                return;

            string url = GetPropertyValue(element, sourceProperty);
            if (string.IsNullOrEmpty(url))
                return;

            data.Media.Add(new ScrapedGameData.MediaResult
            {
                Url = url,
                FileExtension = GetFileExtension(mediaType),
                Region = string.Empty,
                MediaType = mediaType
            });
        }

        private static ScrapedGameData ParseGameElement(JsonElement element, ScraperParameters parameters)
        {
            var result = new ScrapedGameData();

            if (parameters.ElementsToScrape == null)
                return result;

            foreach (string elementType in parameters.ElementsToScrape)
            {
                switch (elementType)
                {
                    case "publisher":
                        string publisher = GetPropertyValue(element, "manufacturer");
                        if (!string.IsNullOrEmpty(publisher))
                            result.Data["publisher"] = publisher;
                        break;

                    case "players":
                        string players = GetPropertyValue(element, "players");
                        if (!string.IsNullOrEmpty(players))
                            result.Data["players"] = players;
                        break;

                    case "rating":
                        string ratingStr = GetPropertyValue(element, "rate");
                        // ArcadeDB uses 0 for unrated and 1-100 for rated games.
                        if (int.TryParse(ratingStr, out int rating) && rating is >= 1 and <= 100)
                            result.Data["rating"] = (rating / 100m).ToString(CultureInfo.InvariantCulture);
                        break;

                    case "desc":
                        string desc = GetPropertyValue(element, "history");
                        if (!string.IsNullOrEmpty(desc))
                            result.Data["desc"] = desc;
                        break;

                    case "name":
                        string name = GetPropertyValue(element, "title");
                        if (!string.IsNullOrEmpty(name))
                            result.Data["name"] = name;
                        break;

                    case "genre":
                        string genre = GetPropertyValue(element, "genre");
                        if (!string.IsNullOrEmpty(genre))
                            result.Data["genre"] = genre;
                        break;

                    case "releasedate":
                        string year = GetPropertyValue(element, "year");
                        if (!string.IsNullOrEmpty(year))
                            result.Data["releasedate"] = year;
                        break;

                    case "image":
                        AddMedia(result, element, parameters.ImageSource ?? string.Empty, "image");
                        break;

                    case "thumbnail":
                        AddMedia(result, element, parameters.ThumbnailSource ?? string.Empty, "thumbnail");
                        break;

                    case "marquee":
                        AddMedia(result, element, parameters.MarqueeSource ?? string.Empty, "marquee");
                        break;

                    case "wheel":
                        AddMedia(result, element, parameters.WheelSource ?? string.Empty, "wheel");
                        break;

                    case "bezel":
                        AddMedia(result, element, "url_image_bezel", "bezel");
                        break;

                    case "manual":
                        AddMedia(result, element, "url_manual", "manual");
                        break;

                    case "titleshot":
                        AddMedia(result, element, "url_image_title", "titleshot");
                        break;

                    case "video":
                        string videoSource = parameters.VideoSource ?? "url_video_shortplay";
                        AddMedia(result, element, videoSource, "video");
                        break;
                }
            }

            return result;
        }

        public async Task<(bool Success, ScrapedGameData Data, List<string> Messages)> ScrapeArcadeDBAsync(ScraperParameters parameters, CancellationToken cancellationToken = default)
        {
            var messages = new List<string>();

            if (parameters.ElementsToScrape == null || parameters.ElementsToScrape.Count == 0)
            {
                messages.Add("No elements to scrape");
                return (false, new ScrapedGameData(), messages);
            }

            if (string.IsNullOrEmpty(parameters.RomFileName))
            {
                messages.Add("ROM filename is required");
                return (false, new ScrapedGameData(), messages);
            }

            string romName = Path.GetFileNameWithoutExtension(parameters.RomFileName);

            // Try cache first
            if (parameters.ScrapeByCache && !string.IsNullOrEmpty(parameters.CacheFolder))
            {
                var cached = ReadFromCache(romName, parameters.CacheFolder);

                if (cached.HasValue)
                {
                    return (true, ParseGameElement(cached.Value, parameters), messages);
                }
            }

            if (parameters.SkipNonCached)
            {
                messages.Add($"{romName} not found in cache and skip non-cached enabled");
                return (false, new ScrapedGameData(), messages);
            }

            // Fetch from API - always fetch both metadata and media
            try
            {
                var metadataElement = await FetchResultAsync("query_mame", romName, cancellationToken);
                var mediaElement = await FetchResultAsync("query_mame_media", romName, cancellationToken);

                // Check if we got at least something
                if (!metadataElement.HasValue && !mediaElement.HasValue)
                {
                    messages.Add($"Game {romName} not found in ArcadeDB");
                    return (false, new ScrapedGameData(), messages);
                }

                // Merge both responses into one
                var mergedElement = MergeJsonElements(metadataElement, mediaElement);

                // Save merged result to cache
                if (!string.IsNullOrEmpty(parameters.CacheFolder))
                {
                    string mergedJson = JsonSerializer.Serialize(mergedElement);
                    SaveToCache(mergedJson, parameters.CacheFolder, romName);
                }

                // Parse the merged element
                return (true, ParseGameElement(mergedElement, parameters), messages);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (JsonException ex)
            {
                messages.Add($"Failed to parse JSON for {romName}: {ex.Message}");
                return (false, new ScrapedGameData(), messages);
            }
            catch (Exception ex)
            {
                messages.Add($"Error scraping {romName}: {ex.Message}");
                return (false, new ScrapedGameData(), messages);
            }
        }
    }
}
