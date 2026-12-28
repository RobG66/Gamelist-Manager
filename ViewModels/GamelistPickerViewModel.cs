using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Gamelist_Manager.Classes.Helpers;
using Gamelist_Manager.Models;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;

namespace Gamelist_Manager.ViewModels;

#region SystemPickerItem

public partial class SystemPickerItem : ObservableObject
{
    #region Properties

    internal const int LogoDecodeWidth = 216;

    public string Name { get; init; } = string.Empty;
    public string FolderPath { get; init; } = string.Empty;
    public Bitmap? Logo { get; init; }
    public Bitmap? LightLogo { get; internal set; }
    public Bitmap? DarkLogo { get; internal set; }
    public bool HasGamelist { get; init; }

    [ObservableProperty]
    private bool _isSelected;

    [ObservableProperty]
    private int _gameCount = -1; // -1 = not yet counted

    public string GameCountText => GameCount switch
    {
        -1 => HasGamelist ? "Counting…" : "No gamelist",
        0 => "Empty",
        1 => "1 game",
        _ => $"{GameCount:N0} games"
    };

    #endregion

    #region Property Change Handlers

    partial void OnGameCountChanged(int value) => OnPropertyChanged(nameof(GameCountText));

    #endregion
}

#endregion

#region GamelistPickerViewModel

public partial class GamelistPickerViewModel : ObservableObject
{
    #region Fields

    private readonly bool _showAllSystems;
    private readonly List<SystemPickerItem> _allSystems;
    private CancellationTokenSource? _countCts;
    private bool _isCleanedUp;

    #endregion

    #region Observable Properties

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FilteredSystems))]
    private string _searchText = string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ConfirmCommand))]
    private SystemPickerItem? _selectedSystem;

    #endregion

    #region Public Properties

    public ObservableCollection<SystemPickerItem> FilteredSystems { get; } = [];
    public string ConfirmButtonText { get; }
    public bool HasNoMatches => FilteredSystems.Count == 0;
    public string SystemCountText => FilteredSystems.Count == _allSystems.Count
        ? _allSystems.Count.ToString()
        : $"{FilteredSystems.Count} / {_allSystems.Count}";
    public bool ShowGamelistBadge { get; }   
    public string RomFolder => SettingsState.Instance.RootRomFolder;

    #endregion

    #region Events

    public event EventHandler? ConfirmRequested;
    public event EventHandler? CancelRequested;

    #endregion


    #region Property Change Handlers

    partial void OnSearchTextChanged(string value) => RefreshFilter();

    #endregion

    #region Constructor

    public GamelistPickerViewModel(IEnumerable<SystemPickerItem> candidates, bool showAllSystems)
    {
        _showAllSystems = showAllSystems;

        var all = candidates.OrderBy(s => s.Name);
        _allSystems = (showAllSystems ? all : all.Where(s => s.HasGamelist)).ToList();

        foreach (var item in _allSystems)
        {
            item.LightLogo ??= SystemLogoLoader.Load(item.Name, SystemPickerItem.LogoDecodeWidth, "Light");
            item.DarkLogo ??= SystemLogoLoader.Load(item.Name, SystemPickerItem.LogoDecodeWidth, "Dark");
        }

        ConfirmButtonText = showAllSystems ? "Create Gamelist" : "Open Gamelist";
        ShowGamelistBadge = showAllSystems;

        RefreshFilter();
    }

    #endregion

    #region Commands

    [RelayCommand]
    private void SelectSystem(SystemPickerItem? item)
    {
        if (item == null) return;

        if (SelectedSystem != null)
            SelectedSystem.IsSelected = false;

        SelectedSystem = item;
        item.IsSelected = true;
    }

    [RelayCommand]
    private void ConfirmSystem(SystemPickerItem? item)
    {
        if (item == null) return;
        SelectSystem(item);
        Confirm();
    }

    [RelayCommand(CanExecute = nameof(CanConfirm))]
    private void Confirm() => ConfirmRequested?.Invoke(this, EventArgs.Empty);

    [RelayCommand]
    private void Cancel() => CancelRequested?.Invoke(this, EventArgs.Empty);

    #endregion

    #region Command Guards

    private bool CanConfirm() => SelectedSystem != null;

    #endregion

    #region Filtering

    private void RefreshFilter()
    {
        FilteredSystems.Clear();

        var search = SearchText.Trim();
        var matches = string.IsNullOrEmpty(search)
            ? _allSystems
            : _allSystems.Where(s => s.Name.Contains(search, StringComparison.OrdinalIgnoreCase));

        foreach (var item in matches)
            FilteredSystems.Add(item);

        if (SelectedSystem != null && !FilteredSystems.Contains(SelectedSystem))
        {
            SelectedSystem.IsSelected = false;
            SelectedSystem = null;
        }

        OnPropertyChanged(nameof(SystemCountText));
        OnPropertyChanged(nameof(HasNoMatches));
    }

    #endregion

    #region Game Counting

    public void StartCountingGames()
    {
        _countCts?.Cancel();
        _countCts = new CancellationTokenSource();
        var token = _countCts.Token;

        var itemsToCount = _allSystems.Where(s => s.HasGamelist).ToList();

        Task.Run(async () =>
        {
            foreach (var item in itemsToCount)
            {
                if (token.IsCancellationRequested) break;

                var gamelistPath = Path.Combine(item.FolderPath, "gamelist.xml");
                var count = CountGamesInGamelist(gamelistPath);

                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    if (!token.IsCancellationRequested)
                        item.GameCount = count;
                });

                await Task.Delay(10, token).ContinueWith(_ => { });
            }
        }, token);
    }

    public void CancelCounting()
    {
        _countCts?.Cancel();
        _countCts = null;
    }

    public void Cleanup()
    {
        if (_isCleanedUp) return;
        _isCleanedUp = true;

        foreach (var item in _allSystems)
        {
            item.Logo?.Dispose();
            item.LightLogo?.Dispose();
            item.LightLogo = null;
            item.DarkLogo?.Dispose();
            item.DarkLogo = null;
        }
    }

    private static int CountGamesInGamelist(string path)
    {
        if (!File.Exists(path)) return 0;
        try
        {
            var count = 0;
            var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore };
            using var reader = XmlReader.Create(path, settings);
            while (reader.Read())
            {
                if (reader.NodeType == XmlNodeType.Element &&
                    string.Equals(reader.Name, "game", StringComparison.OrdinalIgnoreCase))
                    count++;
            }
            return count;
        }
        catch { return 0; }
    }

    #endregion
}

#endregion