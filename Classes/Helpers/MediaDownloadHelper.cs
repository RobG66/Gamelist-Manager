using Gamelist_Manager.Models;
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Gamelist_Manager.Classes.Helpers
{
    internal static class MediaDownloadHelper
    {
        public static async Task DownloadMediaFilesAsync(
            ScrapedGameData scrapedData,
            ScraperParameters parameters,
            FileTransferHelper fileTransfer,
            Action<string> recordDownload,
            Action<string, LogLevel, string?, LogLevel>? log,
            CancellationToken cancellationToken = default)
        {
            if (scrapedData.Media == null || scrapedData.Media.Count == 0)
                return;

            foreach (var mediaResult in scrapedData.Media)
            {
                string mediaType = mediaResult.MediaType;
                string url = mediaResult.Url;
                string extension = mediaResult.FileExtension;

                try
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    if (parameters.MediaPaths == null || !parameters.MediaPaths.TryGetValue(mediaType, out string? mediaFolder))
                        continue;

                    if (!string.IsNullOrEmpty(extension) && !extension.StartsWith('.'))
                        extension = "." + extension;

                    string fileNamePrefix = FilePathHelper.NormalizeMediaRomName(
                        parameters.RomFileName ?? string.Empty,
                        parameters.RomFilePath,
                        parameters.PreserveDirectoryExtensionForMedia);
                    string fileName;
                    if (parameters.MediaSuffixes != null &&
                        parameters.MediaSuffixes.TryGetValue(mediaType, out var suffixInfo) &&
                        suffixInfo.IsSuffixEnabled &&
                        !string.IsNullOrEmpty(suffixInfo.Suffix))
                        fileName = $"{fileNamePrefix}-{suffixInfo.Suffix}{extension}";
                    else
                        fileName = $"{fileNamePrefix}{extension}";

                    string destinationFolder = FilePathHelper.MediaFolderForRom(
                        mediaFolder,
                        parameters.RomFilePath,
                        parameters.RomDirectory,
                        parameters.UseEsDeMediaLayout);
                    string fullPath = Path.Combine(destinationFolder, fileName);

                    string regionDisplay = !string.IsNullOrEmpty(mediaResult.Region) ? $" ({mediaResult.Region})" : string.Empty;

                    string? error = await fileTransfer.DownloadFileAsync(
                        verify: parameters.VerifyImageDownloads,
                        fileDownloadPath: fullPath,
                        url: url,
                        bearerToken: parameters.UserAccessToken ?? string.Empty,
                        cancellationToken: cancellationToken);

                    if (error == null)
                    {
                        scrapedData.Data[mediaType] = fullPath;
                        recordDownload(mediaType);
                        log?.Invoke($"{mediaType}{regionDisplay}: {Path.GetFileName(fullPath)}", LogLevel.Default, LogPrefix.Download, LogLevel.Success);
                    }
                    else
                    {
                        log?.Invoke($"{mediaType}{regionDisplay}: {Path.GetFileName(fullPath)} ({error})", LogLevel.Default, LogPrefix.Download, LogLevel.Error);
                    }
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    log?.Invoke($"Error downloading {mediaType}: {ex.Message}", LogLevel.Default, null, LogLevel.Default);
                }
            }
        }
    }
}
