using CommunityToolkit.Mvvm.Input;
using Gamelist_Manager.Classes.Helpers;
using Gamelist_Manager.Models;
using Gamelist_Manager.Services;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace Gamelist_Manager.ViewModels;

public partial class MainWindowViewModel
{
    #region Commands

    [RelayCommand]
    private async Task FindNewItems()
    {
        await FindNewItemsCore(silent: false);
    }

    private async Task FindNewItemsCore(bool silent)
    {
        var scanDir = _sessionState.CurrentRomFolder;
        var systemName = _sessionState.CurrentSystem;

        if (string.IsNullOrEmpty(scanDir) || string.IsNullOrEmpty(systemName))
            return;

        var fileTypes = _settingsService.GetFileTypes();

        if (!fileTypes.TryGetValue(systemName, out var extensionsCsv))
        {
            await _dialogService.ShowInfoAsync("Find New Items", $"No file types are defined for system '{systemName}'.");
            return;
        }

        var extensions = extensionsCsv
            .Split(',', StringSplitOptions.RemoveEmptyEntries)
            .Select(e => e.Trim())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var mediaFolders = GetMediaFolderNames();

        var existingPaths = new HashSet<string>(FilePathHelper.PathComparer);

        if (_sessionState.GamelistData != null)
        {
            foreach (var row in _sessionState.GamelistData)
                existingPaths.Add(FilePathHelper.GamelistPathToFullPath(row.Path, scanDir));
        }

        List<string> newFiles;

        _sessionState.IsBusy = true;
        try
        {
            newFiles = await Task.Run(() =>
                ScanForRoms(scanDir, extensions, mediaFolders, _settingsState.SearchDepth,
                    _settingsState.IgnoreRomsInM3uPlaylists));

            newFiles = newFiles
                .Where(f => !existingPaths.Contains(f))
                .ToList();
        }
        catch (Exception ex)
        {
            await _dialogService.ShowErrorAsync("Find New Items", $"Error scanning directory: {ex.Message}");
            return;
        }
        finally
        {
            _sessionState.IsBusy = false;
        }

        if (newFiles.Count == 0)
        {
            if (!silent)
            {
                await _dialogService.ShowInfoAsync("Find New Items", "No new items were found.");
            }
            return;
        }

        var result = await _dialogService.ShowConfirmAsync(
            "Find New Items",
            $"{newFiles.Count} new items were found. Add them to the gamelist?",
            confirmText: "Yes",
            cancelText: "No",
            icon: DialogIconTheme.Question);

        if (!result) return;

        bool newGamelist =
            _sessionState.GamelistData == null ||
            !_sessionState.GamelistData.Any();

        var newRows = newFiles
            .Select(f => BuildNewItemRow(f, scanDir))
            .ToList();

        AddNewFoundItems(newRows);

        if (!newGamelist)
        {
            var newPaths = new HashSet<string>(
                newRows.Select(r => r.Path),
                FilePathHelper.PathComparer);

            RaiseFindReportColumn("New", newPaths);
        }
    }


    [RelayCommand]
    private async Task FindMissingItems()
    {
        await FindMissingItemsCore(silent: false);
    }

    private async Task FindMissingItemsCore(bool silent)
    {
        var directoryToScan = _sessionState.CurrentRomFolder;

        if (string.IsNullOrEmpty(directoryToScan) || _sessionState.GamelistData == null)
            return;

        var allRows = _sessionState.GamelistData.ToList();
        var extensions = GetRomExtensionsForCurrentSystem();

        HashSet<string> missingGamelistPaths;

        _sessionState.IsBusy = true;
        try
        {
            missingGamelistPaths = await Task.Run(() =>
                FindMissingPaths(allRows, directoryToScan, extensions));
        }
        catch (Exception ex)
        {
            await _dialogService.ShowErrorAsync("Find Missing Items", $"Error checking files: {ex.Message}");
            return;
        }
        finally
        {
            _sessionState.IsBusy = false;
        }

        if (missingGamelistPaths.Count == 0)
        {
            if (!silent)
            {
                await _dialogService.ShowInfoAsync("Find Missing Items", "No missing items were found.");
            }
            return;
        }

        var itemLabel = missingGamelistPaths.Count == 1 ? "item" : "items";

        var result = await _dialogService.ShowConfirmAsync(
            "Find Missing Items",
            $"Found {missingGamelistPaths.Count} missing {itemLabel}.",
            confirmText: "Yes",
            cancelText: "No",
            icon: DialogIconTheme.Question,
            detail: "Identify them in a 'Missing' report column?");

        if (!result)
            return;

        RaiseFindReportColumn("Missing", missingGamelistPaths);
    }

    #endregion


    #region Helpers

    // Returns the set of media subfolder names (e.g. "images", "videos") to exclude from ROM scans.
    private HashSet<string> GetMediaFolderNames()
    {
        return _sessionState.AvailableMedia
            .Where(m => !string.IsNullOrEmpty(m.FolderPath))
            .Select(m => Path.GetFileName(m.FolderPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)))
            .Where(n => !string.IsNullOrEmpty(n))
            .ToHashSet(FilePathHelper.PathComparer)!;
    }

    // Returns the valid ROM extensions for the current system, or an empty set if not defined.
    private HashSet<string> GetRomExtensionsForCurrentSystem()
    {
        var systemName = _sessionState.CurrentSystem;
        if (string.IsNullOrEmpty(systemName))
            return [];

        var fileTypes = _settingsService.GetFileTypes();

        if (!fileTypes.TryGetValue(systemName, out var csv))
            return [];

        return csv
            .Split(',', StringSplitOptions.RemoveEmptyEntries)
            .Select(e => e.Trim())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    private static List<string> ScanForRoms(
        string rootDir,
        HashSet<string> extensions,
        HashSet<string> mediaFolders,
        int maxDepth,
        bool ignoreRomsInM3uPlaylists)
    {
        var results = new ConcurrentBag<string>();
        var members = ignoreRomsInM3uPlaylists ? new HashSet<string>(FilePathHelper.PathComparer) : null;

        ScanDirectory(rootDir, maxDepth);

        // Filter after traversal so playlist and disc discovery order does not matter.
        if (members is { Count: > 0 })
            return results.Where(path => !members.Contains(path)).ToList();

        return [.. results];

        void ScanDirectory(string dir, int depth)
        {
            string[] files;
            string[] subDirs;

            try { files = Directory.GetFiles(dir); }
            catch { files = []; }

            foreach (var file in files)
            {
                string extension = GetRomExtension(file);
                if (!extensions.Contains(extension))
                    continue;

                results.Add(file);
                if (members != null && M3uPlaylistHelper.IsPlaylist(extension))
                    M3uPlaylistHelper.AddMembers(file, members);
            }

            try { subDirs = Directory.GetDirectories(dir); }
            catch { subDirs = []; }

            foreach (var subDir in subDirs)
            {
                var dirName = Path.GetFileName(subDir);

                // Check if the directory itself is a ROM (e.g. .ps3, .ps3dir, .chd folders)
                // Only matches if the folder extension is in this system's filetypes
                var dirExt = Path.GetExtension(dirName);
                if (!string.IsNullOrEmpty(dirExt) && extensions.Contains(dirExt))
                {
                    results.Add(subDir);
                    continue; // Don't recurse into ROM directories
                }

                // Skip media folders, respect depth limit, recurse into everything else
                if (depth <= 0) continue;
                if (mediaFolders.Contains(dirName)) continue;

                ScanDirectory(subDir, depth - 1);
            }
        }
    }

    private static HashSet<string> FindMissingPaths(
        IReadOnlyList<GameMetadataRow> rows,
        string gamelistDir,
        HashSet<string> extensions)
    {
        var missing = new ConcurrentBag<string>();

        var options = new ParallelOptions
        {
            MaxDegreeOfParallelism = Environment.ProcessorCount * 4
        };

        Parallel.ForEach(rows, options, row =>
        {
            if (string.IsNullOrEmpty(row.Path))
                return;

            if (extensions.Count > 0 &&
                !extensions.Contains(GetRomExtension(row.Path)))
                return;

            var fullPath = FilePathHelper.GamelistPathToFullPath(row.Path, gamelistDir);

            if (!File.Exists(fullPath) && !Directory.Exists(fullPath))
                missing.Add(row.Path);
        });

        return new HashSet<string>(missing, FilePathHelper.PathComparer);
    }

    // ES system extension lists use "." for files with no extension.
    // Directory-as-game detection deliberately keeps its separate nonempty-extension check.
    private static string GetRomExtension(string path)
    {
        var extension = Path.GetExtension(path);
        return string.IsNullOrEmpty(extension) ? "." : extension;
    }

    private static GameMetadataRow BuildNewItemRow(
    string fullPath,
    string gamelistDir)
    {
        var row = new GameMetadataRow();

        row.SetValue(
            MetaDataKeys.path,
            FilePathHelper.PathToRelativePathWithDotSlashPrefix(
                fullPath,
                gamelistDir));

        row.SetValue(
            MetaDataKeys.name,
            Path.GetFileNameWithoutExtension(fullPath));

        foreach (var decl in MetadataService.GetBoolMetadata())
            row.SetValue(decl.Key, false);

        return row;
    }

    #endregion
}


public sealed record FindReportColumnEventArgs(
    string ColumnName,
    HashSet<string> PathSet);