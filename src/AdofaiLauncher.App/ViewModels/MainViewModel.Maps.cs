using System.Diagnostics;
using System.IO;
using System.Windows;
using AdofaiLauncher.App.Infrastructure;
using AdofaiLauncher.Core.Localization;
using AdofaiLauncher.Core.Models;
using AdofaiLauncher.Core.Providers;
using Microsoft.Win32;

namespace AdofaiLauncher.App.ViewModels;

public sealed partial class MainViewModel
{
    private async Task FetchTufMapsPageAsync(int page)
    {
        ClearError();
        var filter = new TufSearchFilter
        {
            Query = TufSearchQuery,
            MinDifficulty = IsFullDifficultyRange ? string.Empty : TufMinDifficultyLabel,
            MaxDifficulty = IsFullDifficultyRange ? string.Empty : TufMaxDifficultyLabel,
            SortBy = SelectedTufSort.Value,
            Limit = TufPageSize,
            Offset = (page - 1) * TufPageSize
        };

        var res = await _tufMapProvider.SearchMapsPageAsync(filter, TufApiBaseUrl);
        TufSearchResults.Clear();
        if (!res.Success || res.Data is null)
        {
            HasNextTufPage = false;
            TufTotalCount = 0;
            RaisePropertyChanged(nameof(HasNoTufResults));
            RaisePropertyChanged(nameof(ShowTufPagination));
            SetError(res.Message, res.ErrorDetail);
            return;
        }

        foreach (var item in res.Data.Items)
            TufSearchResults.Add(item);

        TufTotalCount = res.Data.TotalCount;
        HasNextTufPage = res.Data.HasMore;
        TufCurrentPage = page;
        RaisePropertyChanged(nameof(HasNoTufResults));
        RaisePropertyChanged(nameof(ShowTufPagination));
        NotifyStatus(CoreStrings.T(
            $"Showing {TufSearchResults.Count} TUF maps (Page {TufCurrentPage}).",
            $"TUF 맵 {TufSearchResults.Count}개 표시 ({TufCurrentPage} 페이지)"));
    }

    private async Task InstallTufMapAsync(TufMapItem? item)
    {
        if (item is null) return;
        ClearError();
        var progress = CreateProgressReporter();
        try
        {
            var res = await _mapService.InstallFromTufAsync(item, progress);
            if (!res.Success)
            {
                SetError(res.Message, res.ErrorDetail);
                return;
            }

            RefreshInstalledMaps();
            NotifyStatus(res.Message);
        }
        finally
        {
            IsProgressVisible = false;
        }
    }

    private void ImportExternalMapZip()
    {
        ClearError();
        var dialog = new OpenFileDialog
        {
            Title = CoreStrings.T("Select External ADOFAI Map File (.zip / .adozip)", "외부 얼불춤 맵 파일 선택 (.zip / .adozip)"),
            Filter = CoreStrings.T(
                "ADOFAI Map Archives (*.zip;*.adozip;*.adofaizip)|*.zip;*.adozip;*.adofaizip|ZIP Files (*.zip)|*.zip|ADOZIP Files (*.adozip;*.adofaizip)|*.adozip;*.adofaizip",
                "얼불춤 맵 파일 (*.zip;*.adozip;*.adofaizip)|*.zip;*.adozip;*.adofaizip|ZIP 파일 (*.zip)|*.zip|ADOZIP 파일 (*.adozip;*.adofaizip)|*.adozip;*.adofaizip")
        };

        if (dialog.ShowDialog() != true)
            return;

        var progress = CreateProgressReporter();
        try
        {
            var res = _mapService.ImportExternalZip(dialog.FileName, progress: progress);
            if (!res.Success)
            {
                SetError(res.Message, res.ErrorDetail);
                return;
            }

            RefreshInstalledMaps();
            NotifyStatus(res.Message);
        }
        finally
        {
            IsProgressVisible = false;
        }
    }

    private void RefreshInstalledMaps()
    {
        InstalledMaps.Clear();
        foreach (var map in _mapService.GetInstalledMaps(InstalledMapSearchQuery, FavoritesOnly))
            InstalledMaps.Add(map);

        RecentMaps.Clear();
        foreach (var map in _mapService.GetInstalledMaps().Take(4))
            RecentMaps.Add(map);

        RaisePropertyChanged(nameof(HasNoRecentMaps));
        RaisePropertyChanged(nameof(HasNoInstalledMaps));
        RaisePropertyChanged(nameof(InstalledMapsTabLabel));
        SyncDetailInstalledState();
    }

    private async Task LoadTufMapDetailAsync(TufMapItem item)
    {
        _detailCts?.Cancel();
        _detailCts = new CancellationTokenSource();
        var ct = _detailCts.Token;

        _detailTufItem = item;
        _detailInstalledMap = _mapService.GetInstalledMaps()
            .FirstOrDefault(m => m.Id.Equals($"tuf-{item.Id}", StringComparison.OrdinalIgnoreCase));
        IsDetailLocalOnly = false;
        HasSelectedMapDetail = true;

        DetailTitle = item.Title;
        DetailArtist = string.IsNullOrWhiteSpace(item.Artist) ? "-" : item.Artist;
        DetailAuthor = string.IsNullOrWhiteSpace(item.Author) ? "-" : item.Author;
        DetailDifficulty = item.Difficulty;
        DetailVideoUrl = item.VideoUrl;
        DetailVideoThumbnailUrl = TufApiMapProvider.BuildYouTubeThumbnailUrl(item.VideoUrl);
        DetailSourceUrl = item.SourceUrl;
        DetailWorkshopUrl = string.Empty;
        DetailBpmDisplay = item.Bpm > 0 ? $"{item.Bpm:0.#}" : "-";
        DetailTilesDisplay = item.TileCount > 0 ? $"{item.TileCount:N0}" : "-";
        DetailLengthDisplay = FormatLengthMs(item.LengthMs);
        DetailClearsDisplay = item.Clears > 0 ? $"{item.Clears:N0}" : "-";
        DetailDownloads = item.DownloadCount;
        DetailLikes = item.Likes;
        DetailTags.Clear();
        DetailLeaderboard.Clear();
        RaiseDetailStateProperties();

        await FetchAndApplyTufDetailAsync(item.Id, ct);
    }

    private async Task LoadInstalledMapDetailAsync(InstalledMapRecord map)
    {
        _detailCts?.Cancel();
        _detailCts = new CancellationTokenSource();
        var ct = _detailCts.Token;

        _detailInstalledMap = map;
        _detailTufItem = null;
        HasSelectedMapDetail = true;

        DetailTitle = map.Title;
        DetailArtist = string.IsNullOrWhiteSpace(map.Artist) ? "-" : map.Artist;
        DetailAuthor = string.IsNullOrWhiteSpace(map.Author) ? "-" : map.Author;
        DetailDifficulty = map.Difficulty;
        DetailVideoUrl = string.Empty;
        DetailVideoThumbnailUrl = string.Empty;
        DetailSourceUrl = map.SourceUrl;
        DetailWorkshopUrl = string.Empty;
        DetailBpmDisplay = "-";
        DetailTilesDisplay = "-";
        DetailLengthDisplay = "-";
        DetailClearsDisplay = "-";
        DetailDownloads = 0;
        DetailLikes = 0;
        DetailTags.Clear();
        DetailLeaderboard.Clear();

        var isTufMap = map.Id.StartsWith("tuf-", StringComparison.OrdinalIgnoreCase) && map.Id.Length > 4;
        IsDetailLocalOnly = !isTufMap;
        RaiseDetailStateProperties();

        if (isTufMap)
            await FetchAndApplyTufDetailAsync(map.Id[4..], ct);
    }

    private async Task FetchAndApplyTufDetailAsync(string tufLevelId, CancellationToken ct)
    {
        IsMapDetailLoading = true;
        try
        {
            var res = await _tufMapProvider.GetMapDetailAsync(tufLevelId, TufApiBaseUrl, ct);
            if (ct.IsCancellationRequested || !res.Success || res.Data is null)
                return;

            var d = res.Data;
            if (!string.IsNullOrWhiteSpace(d.Author) && d.Author != "-") DetailAuthor = d.Author;
            if (!string.IsNullOrWhiteSpace(d.Artist) && d.Artist != "-") DetailArtist = d.Artist;
            if (!string.IsNullOrWhiteSpace(d.Difficulty) && d.Difficulty != "-") DetailDifficulty = d.Difficulty;
            if (!string.IsNullOrWhiteSpace(d.VideoUrl))
            {
                DetailVideoUrl = d.VideoUrl;
                DetailVideoThumbnailUrl = d.VideoThumbnailUrl;
            }
            if (!string.IsNullOrWhiteSpace(d.SourceUrl)) DetailSourceUrl = d.SourceUrl;
            DetailWorkshopUrl = d.WorkshopUrl;
            DetailBpmDisplay = d.Bpm > 0 ? $"{d.Bpm:0.#}" : "-";
            DetailTilesDisplay = d.TileCount > 0 ? $"{d.TileCount:N0}" : "-";
            DetailLengthDisplay = FormatLengthMs(d.LengthMs);
            DetailClearsDisplay = d.Clears > 0 ? $"{d.Clears:N0}" : "0";
            if (d.DownloadCount > 0) DetailDownloads = d.DownloadCount;
            if (d.Likes > 0) DetailLikes = d.Likes;

            DetailTags.Clear();
            foreach (var tag in d.Tags)
                DetailTags.Add(tag);

            DetailLeaderboard.Clear();
            foreach (var entry in d.Leaderboard)
                DetailLeaderboard.Add(entry);

            RaiseDetailStateProperties();
        }
        catch (OperationCanceledException) { }
        finally
        {
            if (!ct.IsCancellationRequested)
                IsMapDetailLoading = false;
        }
    }

    private void SyncDetailInstalledState()
    {
        if (_detailTufItem is not null)
        {
            _detailInstalledMap = _mapService.GetInstalledMaps()
                .FirstOrDefault(m => m.Id.Equals($"tuf-{_detailTufItem.Id}", StringComparison.OrdinalIgnoreCase));
        }
        else if (_detailInstalledMap is not null)
        {
            _detailInstalledMap = _mapService.GetInstalledMaps()
                .FirstOrDefault(m => m.Id.Equals(_detailInstalledMap.Id, StringComparison.OrdinalIgnoreCase));
        }
        RaiseDetailStateProperties();
    }

    private void RaiseDetailStateProperties()
    {
        RaisePropertyChanged(nameof(HasDetailTags));
        RaisePropertyChanged(nameof(HasDetailLeaderboard));
        RaisePropertyChanged(nameof(ShowDetailLeaderboardEmpty));
        RaisePropertyChanged(nameof(DetailCanInstall));
        RaisePropertyChanged(nameof(DetailCanPlay));
    }

    private async Task InstallSelectedDetailMapAsync()
    {
        if (_detailTufItem is not null)
            await InstallTufMapAsync(_detailTufItem);
    }

    private async Task PlaySelectedDetailMapAsync()
    {
        if (_detailInstalledMap is not null)
            await LaunchMapAsync(_detailInstalledMap);
    }

    private void OpenSelectedMapFolder()
    {
        if (_detailInstalledMap is null) return;
        var dir = _paths.GetMapStorePath(_detailInstalledMap.FolderName);
        if (Directory.Exists(dir))
            Process.Start(new ProcessStartInfo { FileName = dir, UseShellExecute = true });
    }

    private static void OpenExternalUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri))
            return;
        if (uri.Scheme is not ("http" or "https"))
            return;
        Process.Start(new ProcessStartInfo { FileName = uri.AbsoluteUri, UseShellExecute = true });
    }

    private static string FormatLengthMs(double lengthMs)
    {
        if (lengthMs <= 0) return "-";
        var ts = TimeSpan.FromMilliseconds(lengthMs);
        return ts.TotalHours >= 1 ? $"{(int)ts.TotalHours}:{ts.Minutes:D2}:{ts.Seconds:D2}" : $"{ts.Minutes}:{ts.Seconds:D2}";
    }

    private void ToggleMapFavorite(InstalledMapRecord? map)
    {
        if (map is null) return;
        ClearError();
        var res = _mapService.ToggleFavorite(map.Id);
        if (!res.Success) SetError(res.Message, res.ErrorDetail);
        else
        {
            RefreshInstalledMaps();
            NotifyStatus(res.Message);
        }
    }

    private async Task LaunchMapAsync(InstalledMapRecord? map)
    {
        if (map is null || IsLaunchingMap)
            return;

        ClearError();

        var activeGamePath = GetActiveGamePath();
        var pathCheck = _gamePathService.ValidateGamePath(activeGamePath);
        if (!pathCheck.IsValid)
        {
            SetError(pathCheck.Message);
            return;
        }

        RefreshLoaderStatus();
        var wasRunning = _gameProcessService.IsGameRunning;
        if (!IsBridgeModInstalled)
        {
            if (!IsUmmInstalled)
            {
                SetError(
                    CoreStrings.T(
                        "UMM and Map Bridge mod are required to open maps directly in ADOFAI.",
                        "맵을 게임에서 바로 열려면 UMM과 '맵 연동 모드'가 필요합니다."),
                    showInstallUmmAction: true);
            }
            else
            {
                var msg = wasRunning
                    ? CoreStrings.T(
                        "Game is already running. Install Map Bridge mod to open maps directly while running.",
                        "게임이 이미 실행 중입니다. 실행 중인 게임에서 맵을 바로 열려면 '맵 연동 모드'를 설치해 주세요.")
                    : CoreStrings.T(
                        "Map Bridge mod is not installed. Install it to open maps directly in ADOFAI.",
                        "맵 연동 모드가 설치되어 있지 않습니다. 맵을 게임에서 바로 열려면 '맵 연동 모드'를 설치해 주세요.");
                SetError(msg, showInstallBridgeAction: true);
            }

            return;
        }

        var charts = _mapService.GetMapChartFiles(map);
        if (charts.Count == 0)
        {
            SetError(CoreStrings.T("No .adofai chart files found in this map folder.", "이 맵 폴더에서 .adofai 파일을 찾을 수 없습니다."));
            return;
        }

        string chosenRelativePath = charts[0].RelativePath;
        if (charts.Count > 1)
        {
            var picker = new ChartPickerWindow(map.Title, charts)
            {
                Owner = Application.Current?.MainWindow
            };
            if (picker.ShowDialog() != true || picker.SelectedChart is null)
                return;

            chosenRelativePath = picker.SelectedChart.RelativePath;
        }

        IsLaunchingMap = true;
        IsProgressVisible = true;
        IsProgressIndeterminate = true;
        ProgressLabel = CoreStrings.T($"Opening '{map.Title}' in ADOFAI...", $"'{map.Title}' 맵을 얼불춤에서 여는 중...");

        try
        {
            wasRunning = _gameProcessService.IsGameRunning;

            // Auto-refresh bundled bridge DLL when game is stopped so bridge updates apply without manual reinstall.
            if (!wasRunning)
            {
                var bridgeDir = Path.Combine(AppContext.BaseDirectory, "Resources", "BridgeMod");
                _ = _modService.InstallBridgeMod(activeGamePath, bridgeDir, isGameRunning: false);
            }

            var res = _mapService.LaunchMap(map.Id, activeGamePath, MapLaunchArgsTemplate, chosenRelativePath, IsBridgeModInstalled);
            if (!res.Success || res.Data is null)
            {
                SetError(res.Message, res.ErrorDetail, showInstallBridgeAction: !IsBridgeModInstalled);
                return;
            }

            try { Clipboard.SetText(res.Data); } catch { }
            NotifyStatus(res.Message);

            if (wasRunning && IsBridgeModInstalled)
            {
                _gameProcessService.BringGameWindowToFront();

                // Wait briefly until BridgeMod consumes pending-map-launch.json so rapid clicks cannot overlap.
                var deadline = DateTime.UtcNow.AddSeconds(3.5);
                while (DateTime.UtcNow < deadline && File.Exists(_paths.PendingMapLaunchFile))
                    await Task.Delay(150);

                // Short settle cooldown after BridgeMod picks up the request.
                await Task.Delay(450);
            }
            else
            {
                // Cooldown while ADOFAI boots up to prevent accidental double-clicks.
                await Task.Delay(1800);
            }
        }
        finally
        {
            IsProgressVisible = false;
            IsLaunchingMap = false;
        }
    }

    private void DeleteMap(InstalledMapRecord? map)
    {
        if (map is null) return;
        OpenConfirmModal(
            Loc.Get("ConfirmDeleteMapTitle"),
            Loc.Format("ConfirmDeleteMapBody", map.Title),
            Loc.Get("BtnDelete"),
            () =>
            {
                ClearError();
                var res = _mapService.DeleteMap(map.Id);
                if (!res.Success) SetError(res.Message, res.ErrorDetail);
                else
                {
                    if (_detailInstalledMap is not null && _detailInstalledMap.Id.Equals(map.Id, StringComparison.OrdinalIgnoreCase))
                        HasSelectedMapDetail = false;
                    RefreshInstalledMaps();
                    NotifyStatus(res.Message);
                }
            });
    }

}
