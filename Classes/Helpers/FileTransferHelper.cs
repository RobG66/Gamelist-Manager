using System;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace Gamelist_Manager.Classes.Helpers
{
    internal class FileTransferHelper
    {
        private readonly HttpClient _httpClient;

        public FileTransferHelper(HttpClient httpClient)
        {
            _httpClient = httpClient;
        }

        // Returns null on success. Never include request URLs, headers or credentials in errors.
        public async Task<string?> DownloadFileAsync(
            bool verify,
            string fileDownloadPath,
            string url,
            string bearerToken,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string? parentFolder = Path.GetDirectoryName(fileDownloadPath);
            if (string.IsNullOrEmpty(parentFolder))
                return "Missing destination folder";

            // Two rows may target the same name. Each worker owns only its own temporary file.
            string tempFilePath = $"{fileDownloadPath}.{Guid.NewGuid():N}.tmp";
            bool committed = false;
            try
            {
                Directory.CreateDirectory(parentFolder);
                using HttpRequestMessage request = new(HttpMethod.Get, url);
                if (!string.IsNullOrEmpty(bearerToken))
                {
                    request.Headers.Authorization =
                        new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", bearerToken);
                }

                using (var response = await _httpClient.SendAsync(
                    request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false))
                {
                    if (!response.IsSuccessStatusCode)
                        return $"HTTP {(int)response.StatusCode} ({response.StatusCode})";

                    await using var content = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
                    await using var file = new FileStream(tempFilePath, FileMode.CreateNew, FileAccess.Write,
                        FileShare.None, 81920, useAsync: true);
                    await CopyWithIdleTimeoutAsync(content, file, cancellationToken).ConfigureAwait(false);
                    await file.FlushAsync(cancellationToken).ConfigureAwait(false);
                }

                cancellationToken.ThrowIfCancellationRequested();
                // Verify image if requested (only for image files)
                if (verify && IsImageExtension(Path.GetExtension(fileDownloadPath).ToLowerInvariant()))
                {
                    if (new FileInfo(tempFilePath).Length == 0)
                        return "Empty image";

                    string result = ImageHelper.CheckImage(tempFilePath);
                    if (result != "OK")
                        return result;
                }

                // Replace existing file atomically
                cancellationToken.ThrowIfCancellationRequested();
                File.Move(tempFilePath, fileDownloadPath, overwrite: true);
                committed = true;
                return null;
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                // A media timeout must not cause the entire game's API lookup to be retried.
                return "Download timed out";
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                cancellationToken.ThrowIfCancellationRequested();
                return ex.GetType().Name;
            }
            finally
            {
                if (!committed)
                    CleanupTempFile(tempFilePath);
            }
        }

        private async Task CopyWithIdleTimeoutAsync(Stream content, Stream file, CancellationToken cancellationToken)
        {
            // ResponseHeadersRead ends HttpClient's timeout at the headers. Bound each network
            // read independently so a large video can keep downloading while it makes progress.
            using var idle = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            var buffer = new byte[65536];
            while (true)
            {
                idle.CancelAfter(_httpClient.Timeout);
                int count = await content.ReadAsync(buffer.AsMemory(), idle.Token).ConfigureAwait(false);
                idle.CancelAfter(Timeout.InfiniteTimeSpan);
                if (count == 0)
                    return;

                await file.WriteAsync(buffer.AsMemory(0, count), cancellationToken).ConfigureAwait(false);
            }
        }

        private static void CleanupTempFile(string tempFilePath)
        {
            try
            {
                if (File.Exists(tempFilePath))
                {
                    File.Delete(tempFilePath);
                }
            }
            catch
            {
                // Ignore cleanup failures
            }
        }

        private static bool IsImageExtension(string extension) => MediaExtensions.IsImageExtension(extension);
    }
}