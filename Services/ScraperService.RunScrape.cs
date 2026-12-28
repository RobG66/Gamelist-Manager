using Gamelist_Manager.Classes.Helpers;
using Gamelist_Manager.Models;
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Gamelist_Manager.Services
{
    internal partial class ScraperService
    {
        #region Public Methods

        public async Task<bool> RunScrapeAsync(
            ScraperParameters baseParameters,
            IReadOnlyList<GameMetadataRow> rows,
            ScrapingCallbacks callbacks,
            CancellationToken cancellationToken)
        {
            // Snapshot the directory listing off the UI thread. Overwrite mode never consults it.
            if (!baseParameters.OverwriteMedia)
                await Task.Run(() => BuildExistingMediaCache(baseParameters, cancellationToken), cancellationToken);

            int maxConcurrency = baseParameters.MaxConcurrency;
            if (maxConcurrency <= 0)
            {
                Log("Max concurrency must be positive, aborting.", LogLevel.Error);
                return false;
            }

            using var semaphore = new SemaphoreSlim(maxConcurrency, maxConcurrency);

            var tasks = new List<Task>();
            int doneCount = 0;
            int totalCount = rows.Count;
            bool completed = false;

            // First-wave stagger: empirically tuned to reduce
            // first-wave rate-limit retries on ScreenScraper. Replaced an earlier
            // explicit rate limiter that benchmarked worse. The semaphore handles
            // steady-state pacing; this just softens the initial burst.
            // 
            // Optional user-tunable concurrency override is in Settings → Scraper Options
            // → Override Concurrency. ProcessRowAsync retries network timeouts only.
            try
            {
                foreach (var row in rows)
                {
                    if (doneCount < maxConcurrency)
                        await Task.Delay(100, cancellationToken);

                    await semaphore.WaitAsync(cancellationToken);

                    int current = Interlocked.Increment(ref doneCount);
                    string romPath = row.GetValue(MetaDataKeys.path)?.ToString() ?? string.Empty;
                    callbacks.OnProgress(current, totalCount, Path.GetFileName(romPath));

                    // Keep failures for WhenAll, but release completed rows during long runs.
                    if (tasks.Count >= maxConcurrency * 2)
                        tasks.RemoveAll(static task => task.IsCompletedSuccessfully);

                    tasks.Add(Task.Run(() => ProcessRowAsync(
                        row, baseParameters, callbacks, semaphore, cancellationToken)));
                }

                completed = true;
            }
            catch (OperationCanceledException)
            {
                Log("Scraping cancelled.", LogLevel.Warning);
            }
            finally
            {
                try { await Task.WhenAll(tasks); }
                catch (OperationCanceledException) { }
                catch (Exception ex) { Log($"Unexpected error during task completion: {ex.Message}", LogLevel.Error); }
            }

            return completed && !cancellationToken.IsCancellationRequested;
        }

        #endregion

        #region Private Methods

        private async Task ProcessRowAsync(
            GameMetadataRow row,
            ScraperParameters baseParameters,
            ScrapingCallbacks callbacks,
            SemaphoreSlim semaphore,
            CancellationToken cancellationToken)
        {
            try
            {
                cancellationToken.ThrowIfCancellationRequested();

                string romName = Path.GetFileNameWithoutExtension(
                    row.GetValue(MetaDataKeys.path)?.ToString() ?? string.Empty);

                for (int attempt = 0; attempt <= TimeoutRetryCount; attempt++)
                {
                    try
                    {
                        var (success, data) = await ScrapeGameAsync(
                            row, baseParameters,
                            callbacks.OnLimitUpdate, callbacks.OnQuotaExceeded, cancellationToken);

                        if (success || data.Data.ContainsKey(nameof(MetaDataKeys.region)) || data.Data.ContainsKey(nameof(MetaDataKeys.lang)))
                        {
                            await SaveScrapedDataAsync(row, data, baseParameters, callbacks.OnDataChanged);
                        }

                        break;
                    }
                    catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested && IsRetryableNetworkError(ex))
                    {
                        if (attempt < TimeoutRetryCount)
                        {
                            double delaySecs = Math.Min(
                                TimeoutRetryBaseDelaySeconds * Math.Pow(2, attempt),
                                TimeoutRetryMaxDelaySeconds);
                            Log($"Timeout for '{romName}', retry {attempt + 1}/{TimeoutRetryCount} in {delaySecs:0}s...", LogLevel.Warning);
                            await Task.Delay(TimeSpan.FromSeconds(delaySecs), cancellationToken);
                        }
                        else
                        {
                            Log($"Skipping '{romName}' after {TimeoutRetryCount} retries.", LogLevel.Error);
                        }
                    }
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { Log($"Error: {ex.Message}", LogLevel.Error); }
            finally
            {
                semaphore.Release();
            }
        }

        private static bool IsRetryableNetworkError(OperationCanceledException ex) =>
            ex.InnerException is TimeoutException or IOException;

        #endregion
    }
}