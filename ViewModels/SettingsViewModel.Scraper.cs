using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Gamelist_Manager.Classes.Helpers;
using Gamelist_Manager.Models;
using Gamelist_Manager.Services;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;

namespace Gamelist_Manager.ViewModels;

public partial class SettingsViewModel
{
    #region Fields

    private static readonly string DefaultFallbackJson = SettingKeys.ScreenScraperRegionFallback.Default;
    private bool _credentialsDirty;
    private bool _screenScraperOptionsVisited;
    private string SetupScraperName => GetSetupScraperName(SelectedSetupScraperIndex);

    private static string GetSetupScraperName(int index) => index switch
    {
        0 => ScraperRegistry.ArcadeDB.Name,
        1 => ScraperRegistry.EmuMovies.Name,
        2 => ScraperRegistry.ScreenScraper.Name,
        _ => ScraperRegistry.ArcadeDB.Name
    };

    #endregion

    #region Observable Properties

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSetupScreenScraper))]
    [NotifyPropertyChangedFor(nameof(IsSetupRequiresCredentials))]
    private int _selectedSetupScraperIndex;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveCredentialsCommand))]
    private string _scraperUsername = string.Empty;
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveCredentialsCommand))]
    private string _scraperPassword = string.Empty;
    [ObservableProperty] private string? _selectedScraperLanguage;
    [ObservableProperty] private string? _selectedScraperPrimaryRegion;
    [ObservableProperty] private bool _scraperGenreAlwaysEnglish;
    [ObservableProperty] private bool _scraperScrapeAnyMedia;
    [ObservableProperty] private NamePriorityOption _selectedNamePriority = NamePriorities[0];
    [ObservableProperty] private bool _scraperMediaRegionFirst;
    [ObservableProperty] private string? _selectedScraperAvailableRegion;
    [ObservableProperty] private string? _selectedScraperFallbackRegion;
    [ObservableProperty] private bool _showScraperPassword;

    #endregion

    #region Public Properties

    public sealed record NamePriorityOption(GameNamePriority Value, string Label)
    {
        public override string ToString() => Label;
    }

    public static IReadOnlyList<NamePriorityOption> NamePriorities { get; } =
    [
        new(GameNamePriority.RomRegion, "ROM region first"),
        new(GameNamePriority.SelectedLanguage, "Selected language first"),
        new(GameNamePriority.PrimaryRegion, "Primary region first")
    ];

    public ObservableCollection<string> ScraperLanguages { get; } = new();
    public ObservableCollection<string> ScraperPrimaryRegions { get; } = new();
    public ObservableCollection<string> ScraperAvailableRegions { get; } = new();
    public ObservableCollection<string> ScraperFallbackRegions { get; } = new();

    public bool IsSetupScreenScraper => SelectedSetupScraperIndex == 2;
    public bool IsSetupRequiresCredentials => SelectedSetupScraperIndex > 0;

    #endregion

    #region Property Change Callbacks

    partial void OnSelectedSetupScraperIndexChanged(int oldValue, int newValue)
    {
        if (_isProfileLoading) return;

        if (_credentialsDirty)
        {
            ShowScraperPassword = false;
            // Capture the previous provider and its edits before loading the new fields.
            _ = PromptToSaveScraperCredentials(
                GetSetupScraperName(oldValue), ScraperUsername, ScraperPassword);
            // Always false after prompt because it was either saved or discarded.
            _credentialsDirty = false;
        }

        _isProfileLoading = true;

        try
        {
            LoadScraperCredentials();
            // Options are loaded with the profile. Switching providers must retain pending edits.
            _screenScraperOptionsVisited |= IsSetupScreenScraper;
        }

        finally { _isProfileLoading = false; }
    }

    private async Task PromptToSaveScraperCredentials(string scraperName, string username, string password)
    {
        if (await _dialogService.ShowConfirmAsync(
                "Unsaved Credentials",
                "You have unsaved credentials. Save them before switching scrapers?",
                confirmText: "Save",
                cancelText: "Discard",
                icon: DialogIconTheme.Question))
        {
            if (!CredentialHelper.SaveCredentials(scraperName, username, password))
                await _dialogService.ShowErrorAsync("Save Error", $"Credentials for {scraperName} could not be saved.");
        }
    }

    partial void OnScraperUsernameChanged(string value)
    {
        if (!_isProfileLoading)
            _credentialsDirty = true;
    }

    partial void OnScraperPasswordChanged(string value)
    {
        if (!_isProfileLoading) _credentialsDirty = true;
    }

    partial void OnSelectedScraperAvailableRegionChanged(string? value) =>
        AddScraperRegionCommand.NotifyCanExecuteChanged();

    partial void OnSelectedScraperFallbackRegionChanged(string? value)
    {
        RemoveScraperRegionCommand.NotifyCanExecuteChanged();
        MoveScraperRegionUpCommand.NotifyCanExecuteChanged();
        MoveScraperRegionDownCommand.NotifyCanExecuteChanged();
    }

    #endregion

    #region Load / Save

    private void LoadScraperCredentials()
    {
        var scraperName = SetupScraperName;
        var (userName, password) = CredentialHelper.GetCredentials(scraperName);
        ScraperUsername = userName ?? string.Empty;
        ScraperPassword = password ?? string.Empty;

        _credentialsDirty = false;
        SaveCredentialsCommand.NotifyCanExecuteChanged();
    }

    private void LoadRegionsAndLanguages()
    {
        ScraperLanguages.Clear();
        ScraperPrimaryRegions.Clear();

        foreach (var region in ScraperConfigService.Instance.GetScraperRegions(ScraperRegistry.ScreenScraper.Name))
            ScraperPrimaryRegions.Add(region);

        foreach (var lang in ScraperConfigService.Instance.GetScraperLanguages(ScraperRegistry.ScreenScraper.Name))
            ScraperLanguages.Add(lang);

        var settings = SettingsService.Instance;
        var savedLanguage = settings.GetValue(SettingKeys.ScreenScraperLanguage);
        SelectedScraperLanguage = ScraperLanguages.FirstOrDefault(l => l == savedLanguage) ?? ScraperLanguages.FirstOrDefault();

        var savedRegion = settings.GetValue(SettingKeys.ScreenScraperPrimaryRegion);
        SelectedScraperPrimaryRegion = ScraperPrimaryRegions.FirstOrDefault(r => r == savedRegion) ?? ScraperPrimaryRegions.FirstOrDefault();

        ScraperGenreAlwaysEnglish = settings.GetBool(SettingKeys.ScreenScraperGenreEnglish);
        ScraperScrapeAnyMedia = settings.GetBool(SettingKeys.ScreenScraperAnyMedia);
        _screenScraperOptionsVisited = IsSetupScreenScraper;
        SelectedNamePriority = NamePriorities.First(option => option.Value == _settingsState.ScreenScraperNamePriority);
        ScraperMediaRegionFirst = settings.GetBool(SettingKeys.ScreenScraperMediaRegionFirst);

        LoadScraperFallbackRegions();
    }

    private void LoadScraperFallbackRegions()
    {
        ScraperAvailableRegions.Clear();
        ScraperFallbackRegions.Clear();

        foreach (var region in ScraperPrimaryRegions)
            ScraperAvailableRegions.Add(region);

        var json = SettingsService.Instance.GetValue(SettingKeys.ScreenScraperRegionFallback);
        List<string> fallback;
        try { fallback = JsonSerializer.Deserialize<List<string>>(json) ?? []; }
        catch { fallback = JsonSerializer.Deserialize<List<string>>(DefaultFallbackJson) ?? []; }

        foreach (var region in fallback)
        {
            if (ScraperAvailableRegions.Remove(region))
                ScraperFallbackRegions.Add(region);
        }
    }

    #endregion

    #region Commands

    [RelayCommand(CanExecute = nameof(CanSaveCredentials))]
    private void SaveCredentials()
    {
        CredentialHelper.SaveCredentials(SetupScraperName, ScraperUsername, ScraperPassword);
        _credentialsDirty = false;
        SaveCredentialsCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand]
    private void ToggleShowScraperPassword() => ShowScraperPassword = !ShowScraperPassword;

    private bool CanSaveCredentials() => _credentialsDirty;

    [RelayCommand(CanExecute = nameof(CanAddScraperRegion))]
    private void AddScraperRegion()
    {
        if (SelectedScraperAvailableRegion == null) return;
        var item = SelectedScraperAvailableRegion;
        ScraperAvailableRegions.Remove(item);
        ScraperFallbackRegions.Add(item);
        SelectedScraperAvailableRegion = null;
        SelectedScraperFallbackRegion = item;
    }

    private bool CanAddScraperRegion() => SelectedScraperAvailableRegion != null;

    [RelayCommand(CanExecute = nameof(CanRemoveScraperRegion))]
    private void RemoveScraperRegion()
    {
        if (SelectedScraperFallbackRegion == null) return;
        var item = SelectedScraperFallbackRegion;
        ScraperFallbackRegions.Remove(item);

        // Re-insert into available regions in sorted order
        var insertIndex = ScraperAvailableRegions
        .ToList()
        .BinarySearch(item, StringComparer.OrdinalIgnoreCase);
        if (insertIndex < 0) insertIndex = ~insertIndex;
        ScraperAvailableRegions.Insert(insertIndex, item);

        SelectedScraperFallbackRegion = null;
        SelectedScraperAvailableRegion = item;
    }

    private bool CanRemoveScraperRegion() => SelectedScraperFallbackRegion != null;

    [RelayCommand(CanExecute = nameof(CanMoveScraperRegionUp))]
    private void MoveScraperRegionUp()
    {
        if (SelectedScraperFallbackRegion == null) return;
        var index = ScraperFallbackRegions.IndexOf(SelectedScraperFallbackRegion);
        if (index <= 0) return;
        var item = SelectedScraperFallbackRegion;
        SelectedScraperFallbackRegion = null;
        ScraperFallbackRegions.Move(index, index - 1);
        SelectedScraperFallbackRegion = item;
        MoveScraperRegionUpCommand.NotifyCanExecuteChanged();
        MoveScraperRegionDownCommand.NotifyCanExecuteChanged();
    }

    private bool CanMoveScraperRegionUp() =>
        SelectedScraperFallbackRegion != null &&
        ScraperFallbackRegions.IndexOf(SelectedScraperFallbackRegion) > 0;

    [RelayCommand(CanExecute = nameof(CanMoveScraperRegionDown))]
    private void MoveScraperRegionDown()
    {
        if (SelectedScraperFallbackRegion == null) return;
        var i = ScraperFallbackRegions.IndexOf(SelectedScraperFallbackRegion);
        if (i < 0 || i >= ScraperFallbackRegions.Count - 1) return;
        var item = SelectedScraperFallbackRegion;
        SelectedScraperFallbackRegion = null;
        ScraperFallbackRegions.Move(i, i + 1);
        SelectedScraperFallbackRegion = item;
        MoveScraperRegionUpCommand.NotifyCanExecuteChanged();
        MoveScraperRegionDownCommand.NotifyCanExecuteChanged();
    }

    private bool CanMoveScraperRegionDown() =>
        SelectedScraperFallbackRegion != null &&
        ScraperFallbackRegions.IndexOf(SelectedScraperFallbackRegion) < ScraperFallbackRegions.Count - 1;

    [RelayCommand]
    private void ResetScraperFallback()
    {
        ProfileService.Instance.Save(new()
        {
            [SettingKeys.ScraperOptionsSection] = new() { [SettingKeys.ScreenScraperRegionFallback.Key] = DefaultFallbackJson }
        });
        LoadScraperFallbackRegions();
    }

    #endregion
}
