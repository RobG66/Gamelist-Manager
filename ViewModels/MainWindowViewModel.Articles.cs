using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DynamicData;
using Gamelist_Manager.Classes.Helpers;
using Gamelist_Manager.Models;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace Gamelist_Manager.ViewModels;

public partial class MainWindowViewModel
{
    private const string SelectedArticleScope = "Selected items";
    private const string GridArticleScope = "All in grid";
    private const string FullArticleScope = "Entire gamelist";
    private const string MoveToFront = "To beginning";
    private const string MoveToEnd = "To end";

    public static IReadOnlyList<string> ArticleLanguages => TitleArticles.Languages;
    public IReadOnlyList<TitleArticles> ArticleOptions => TitleArticles.ForLanguage(ArticleLanguage);
    public static IReadOnlyList<string> ArticleDirections { get; } = [MoveToEnd, MoveToFront];
    public static IReadOnlyList<string> ArticleScopes { get; } = [SelectedArticleScope, GridArticleScope, FullArticleScope];

    [ObservableProperty] private bool _isArticlePanelVisible;
    [ObservableProperty] private string? _articleLanguage = "English";
    [ObservableProperty] private TitleArticles? _selectedArticles = TitleArticles.ForLanguage("English")[0];
    [ObservableProperty] private string? _articleDirection = MoveToEnd;
    [ObservableProperty] private string? _articleScope = SelectedArticleScope;
    [ObservableProperty] private string _articlePreviewText = string.Empty;
    [ObservableProperty] private string _articlePosition = string.Empty;
    [ObservableProperty] private string _articleApplyLabel = "Apply";
    [ObservableProperty] private bool _canBrowseArticles;

    private sealed record ArticleChange(GameMetadataRow Row, string Before, string After);
    private List<ArticleChange> _articleChanges = [];
    private int _articleIndex;
    private bool _articlePreviewQueued;

    [RelayCommand]
    private void ToggleArticlePanel() => IsArticlePanelVisible = !IsArticlePanelVisible;

    partial void OnIsArticlePanelVisibleChanged(bool value)
    {
        if (value)
        {
            IsSearchPanelVisible = false;
            ArticleScope = SelectedArticleScope;
        }
        RefreshArticlePreview();
    }

    partial void OnArticleLanguageChanged(string? value)
    {
        OnPropertyChanged(nameof(ArticleOptions));
        SelectedArticles = ArticleOptions.FirstOrDefault();
    }

    partial void OnSelectedArticlesChanged(TitleArticles? value) => RefreshArticlePreview();
    partial void OnArticleDirectionChanged(string? value) => RefreshArticlePreview();
    partial void OnArticleScopeChanged(string? value) => RefreshArticlePreview();

    // Coalesce grid refreshes and selection events from the same UI operation.
    private void QueueArticlePreview()
    {
        if (!IsArticlePanelVisible || _articlePreviewQueued) return;
        _articlePreviewQueued = true;
        Dispatcher.UIThread.Post(() =>
        {
            if (_articlePreviewQueued) RefreshArticlePreview();
        });
    }

    private List<ArticleChange> GetArticleChanges()
    {
        if (!IsArticlePanelVisible || !IsEditToggleEnabled || _isLoadingData ||
            SelectedArticles == null || ArticleDirection == null) return [];

        IEnumerable<GameMetadataRow> rows = ArticleScope switch
        {
            SelectedArticleScope => SelectedGames?.OfType<GameMetadataRow>() ?? [],
            GridArticleScope => GetFindRows?.Invoke() ?? Games,
            FullArticleScope => _sourceCache.Items,
            _ => []
        };

        var changes = new List<ArticleChange>();
        foreach (var row in rows)
        {
            string before = row.Name;
            string after = SelectedArticles.Move(before, ArticleDirection == MoveToFront);
            if (before != after) changes.Add(new(row, before, after));
        }
        return changes;
    }

    private void RefreshArticlePreview()
    {
        _articlePreviewQueued = false;
        _articleChanges = GetArticleChanges();
        _articleIndex = 0;
        CanBrowseArticles = _articleChanges.Count > 1;
        ArticleApplyLabel = _articleChanges.Count == 0 ? "Apply" : $"Apply ({_articleChanges.Count:N0})";
        ShowArticleChange();
        ApplyArticlesCommand.NotifyCanExecuteChanged();
    }

    private void ShowArticleChange()
    {
        if (_articleChanges.Count == 0)
        {
            ArticlePosition = string.Empty;
            ArticlePreviewText = ArticleScope == SelectedArticleScope && SelectedGames is not { Count: > 0 }
                ? "Select games in the grid or change the scope."
                : "No matching names in this scope.";
            return;
        }

        var change = _articleChanges[_articleIndex];
        ArticlePosition = $"{_articleIndex + 1:N0} / {_articleChanges.Count:N0}";
        ArticlePreviewText = $"{change.Before}  →  {change.After}";
    }

    [RelayCommand]
    private void BrowseArticle(string direction)
    {
        int count = _articleChanges.Count;
        if (count == 0) return;
        _articleIndex = (_articleIndex + (direction == "next" ? 1 : -1) + count) % count;
        ShowArticleChange();
    }

    private bool CanApplyArticles() => IsEditToggleEnabled && IsArticlePanelVisible && _articleChanges.Count > 0;

    [RelayCommand(CanExecute = nameof(CanApplyArticles))]
    private async Task ApplyArticlesAsync()
    {
        if (!CanApplyArticles()) return;
        var preview = _articleChanges;
        if (!await PromptBulkConfirmationAsync(preview.Count,
            $"Change {preview.Count:N0} game names?\n{ArticleScope} · {ArticleLanguage} · {SelectedArticles} · {ArticleDirection}")) return;

        // Reject a stale preview if the selection, filter or names changed during confirmation.
        if (!preview.SequenceEqual(GetArticleChanges()))
        {
            RefreshArticlePreview();
            return;
        }

        // SetValue raises multiple notifications per name. Refresh the affected rows once.
        _isLoadingData = true;
        try
        {
            foreach (var change in preview) change.Row.Name = change.After;
        }
        finally
        {
            _isLoadingData = false;
        }
        _sessionState.IsDataChanged = true;
        IsSaveEnabled = true;
        _sourceCache.Refresh(preview.Select(change => change.Row));
        RefreshArticlePreview();
        if (_articleChanges.Count == 0)
            ArticlePreviewText = preview.Count == 1 ? "Changed 1 name." : $"Changed {preview.Count:N0} names.";
    }
}
