using System.IO;
using AdofaiLauncher.App.Infrastructure;
using AdofaiLauncher.Core.Localization;
using AdofaiLauncher.Core.Models;
using Microsoft.Win32;

namespace AdofaiLauncher.App.ViewModels;

public sealed partial class MainViewModel
{
    private void RefreshLoaderStatus()
    {
        var activePath = GetActiveGamePath();
        var status = _modLoaderService.GetStatus(activePath);
        _installedUmmVersion = status.InstalledVersion;
        ModLoaderState = status.State;
        ModLoaderStatusText = status.Message;
        IsBridgeModInstalled = _modService.IsBridgeModInstalled(activePath);
        RaiseUmmUpdateProperties();
    }

    private async Task CheckLatestUmmReleaseAsync()
    {
        var latest = await _modLoaderService.GetLatestReleaseAsync();
        if (latest is null)
            return;

        _latestUmmVersion = latest.Version;
        RaiseUmmUpdateProperties();
    }

    private void InstallBridgeMod()
    {
        ClearError();
        var bridgeDir = Path.Combine(AppContext.BaseDirectory, "Resources", "BridgeMod");
        var res = _modService.InstallBridgeMod(GetActiveGamePath(), bridgeDir, IsGameRunning);
        if (!res.Success || res.Data is null)
        {
            SetError(res.Message, res.ErrorDetail);
            return;
        }

        if (!string.IsNullOrWhiteSpace(_settings.ActiveInstanceId))
            _instanceService.SyncModIntoInstance(_settings.ActiveInstanceId, res.Data, enabled: true);

        RefreshLoaderStatus();
        RefreshInstalledModsList();
        RefreshInstances();
        NotifyStatus(res.Message);
    }

    private async Task InstallOrUpdateUmmAsync(bool isUpdate)
    {
        ClearError();
        var progress = CreateProgressReporter();
        try
        {
            var res = await _modLoaderService.InstallOrUpdateAsync(GetActiveGamePath(), isUpdate, IsGameRunning, null, progress);
            RefreshLoaderStatus();
            if (!res.Success)
            {
                SetError(res.Message, res.ErrorDetail);
                return;
            }

            if (!string.IsNullOrWhiteSpace(_settings.ActiveInstanceId))
            {
                var activeInst = _instanceService.LoadInstanceConfig(_settings.ActiveInstanceId);
                if (activeInst is not null && !activeInst.EnableUmm)
                {
                    activeInst.EnableUmm = true;
                    _instanceService.SaveInstanceConfig(activeInst);
                    RefreshInstances();
                }
            }

            NotifyStatus(res.Message);
        }
        finally
        {
            IsProgressVisible = false;
        }
    }

    private void UninstallUmm()
    {
        OpenConfirmModal(
            Loc.Get("ConfirmUninstallUmmTitle"),
            Loc.Get("ConfirmUninstallUmmBody"),
            Loc.Get("BtnUninstall"),
            () =>
            {
                ClearError();
                var res = _modLoaderService.Uninstall(GetActiveGamePath(), IsGameRunning);
                if (!res.Success)
                {
                    RefreshLoaderStatus();
                    SetError(res.Message, res.ErrorDetail);
                    return;
                }

                if (!string.IsNullOrWhiteSpace(_settings.ActiveInstanceId))
                {
                    var activeInst = _instanceService.LoadInstanceConfig(_settings.ActiveInstanceId);
                    if (activeInst is not null && activeInst.EnableUmm)
                    {
                        activeInst.EnableUmm = false;
                        _instanceService.SaveInstanceConfig(activeInst);
                    }
                }

                RefreshLoaderStatus();
                RefreshInstalledModsList();
                RefreshInstances();
                NotifyStatus(res.Message);
            });
    }

    private async Task RefreshModsAndCatalogAsync()
    {
        RefreshLoaderStatus();
        var ummCheckTask = CheckLatestUmmReleaseAsync();
        var catRes = await _modCatalogProvider.FetchCatalogAsync(ModCatalogUrl);
        if (catRes.Success && catRes.Data is not null)
        {
            _allCatalogMods = catRes.Data.ToList();
            RaisePropertyChanged(nameof(ModCatalogTabLabel));
            ApplyCatalogFilterAndPaging(resetPage: true);
        }
        else
        {
            SetError(catRes.Message, catRes.ErrorDetail);
        }

        RefreshInstalledModsList();
        PopulateInstanceEditor(SelectedInstance);
        await ummCheckTask;
    }

    private void ApplyCatalogFilterAndPaging(bool resetPage)
    {
        IEnumerable<ModCatalogItem> items = _allCatalogMods;
        if (!string.IsNullOrWhiteSpace(ModSearchQuery))
        {
            var q = ModSearchQuery.Trim();
            items = items.Where(m =>
                m.Name.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                m.Author.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                m.Description.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                m.Tags.Any(t => t.Contains(q, StringComparison.OrdinalIgnoreCase)));
        }

        items = (_selectedModSort?.Value ?? "DOWNLOADS_DESC") switch
        {
            "LIKES_DESC" => items.OrderByDescending(m => m.Likes).ThenByDescending(m => m.DownloadCount).ThenBy(m => m.Name, StringComparer.OrdinalIgnoreCase),
            "NEWEST_DESC" => items.OrderByDescending(m => m.UpdatedAtUtc ?? DateTimeOffset.MinValue).ThenByDescending(m => m.DownloadCount),
            "NAME_ASC" => items.OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase),
            _ => items.OrderByDescending(m => m.IsPinned).ThenByDescending(m => m.DownloadCount).ThenByDescending(m => m.Likes)
        };

        var filtered = items.ToList();
        _modTotalFilteredCount = filtered.Count;
        var totalPages = ModTotalPages;
        if (resetPage || ModCurrentPage > totalPages)
            _modCurrentPage = 1;

        CatalogMods.Clear();
        foreach (var item in filtered.Skip((_modCurrentPage - 1) * ModPageSize).Take(ModPageSize))
            CatalogMods.Add(item);

        RaisePropertyChanged(nameof(ModCurrentPage));
        RaisePropertyChanged(nameof(HasPrevModPage));
        RaisePropertyChanged(nameof(HasNextModPage));
        RaisePropertyChanged(nameof(ShowModPagination));
        RaisePropertyChanged(nameof(ModPageLabel));
        RaisePropertyChanged(nameof(HasNoCatalogMods));
    }

    private void RefreshInstalledModsList()
    {
        _allInstalledMods = [];
        var activePath = GetActiveGamePath();
        var res = _modService.GetInstalledMods(activePath, _allCatalogMods);
        if (res.Success && res.Data is not null)
            _allInstalledMods = res.Data.ToList();

        RaisePropertyChanged(nameof(InstalledModsTabLabel));
        FilterInstalledMods();
        SyncModDetailInstalledState();
    }

    private void FilterInstalledMods()
    {
        InstalledMods.Clear();
        IEnumerable<InstalledModView> items = _allInstalledMods;
        if (!string.IsNullOrWhiteSpace(InstalledModSearchQuery))
        {
            var q = InstalledModSearchQuery.Trim();
            items = items.Where(m =>
                m.DisplayName.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                m.Author.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                m.SourceName.Contains(q, StringComparison.OrdinalIgnoreCase));
        }

        foreach (var mod in items)
            InstalledMods.Add(mod);

        RaisePropertyChanged(nameof(HasNoInstalledMods));
    }

    private InstalledModView? FindInstalledMatch(ModCatalogItem catalog) =>
        _allInstalledMods.FirstOrDefault(m =>
            m.Id.Equals(catalog.Id, StringComparison.OrdinalIgnoreCase) ||
            m.DisplayName.Equals(catalog.Name, StringComparison.OrdinalIgnoreCase));

    private ModCatalogItem? FindCatalogMatch(InstalledModView installed) =>
        _allCatalogMods.FirstOrDefault(c =>
            c.Id.Equals(installed.Id, StringComparison.OrdinalIgnoreCase) ||
            c.Name.Equals(installed.DisplayName, StringComparison.OrdinalIgnoreCase));

    private void ShowModDetail(ModCatalogItem? catalog, InstalledModView? installed)
    {
        _detailCatalogMod = catalog;
        _detailInstalledMod = installed;
        HasSelectedModDetail = catalog is not null || installed is not null;
        if (!HasSelectedModDetail)
            return;

        ModDetailName = installed?.DisplayName ?? catalog?.Name ?? string.Empty;
        ModDetailVersion = installed?.Version ?? catalog?.Version ?? "-";
        ModDetailAuthor = !string.IsNullOrWhiteSpace(catalog?.Author) ? catalog.Author : installed?.Author ?? "-";
        ModDetailSourceName = !string.IsNullOrWhiteSpace(catalog?.SourceName) ? catalog.SourceName : installed?.SourceName ?? "-";
        ModDetailImageUrl = catalog?.ImageUrl;
        var desc = !string.IsNullOrWhiteSpace(catalog?.FullDescription)
            ? catalog.FullDescription
            : catalog?.Description;
        ModDetailDescription = string.IsNullOrWhiteSpace(desc) ? Loc.Get("ModNoDescription") : desc;
        ModDetailDownloadsDisplay = catalog is not null && catalog.DownloadCount > 0 ? $"{catalog.DownloadCount:N0}" : "-";
        ModDetailLikesDisplay = catalog is not null && catalog.Likes > 0 ? $"{catalog.Likes:N0}" : "-";
        ModDetailUpdatedDisplay = catalog?.UpdatedAtUtc is { } dt ? dt.ToLocalTime().ToString("yyyy-MM-dd") : "-";
        ModDetailSourceUrl = !string.IsNullOrWhiteSpace(catalog?.SourceUrl) ? catalog.SourceUrl : installed?.SourceUrl ?? string.Empty;
        ModDetailProjectUrl = catalog?.ProjectUrl ?? string.Empty;

        ModDetailTags.Clear();
        if (catalog is not null)
        {
            foreach (var tag in catalog.Tags)
                ModDetailTags.Add(tag);
        }

        RaiseModDetailActionProperties();
    }

    private void SyncModDetailInstalledState()
    {
        if (!HasSelectedModDetail)
            return;

        if (_detailCatalogMod is not null)
            _detailInstalledMod = FindInstalledMatch(_detailCatalogMod);
        else if (_detailInstalledMod is not null)
            _detailInstalledMod = _allInstalledMods.FirstOrDefault(m => m.Id.Equals(_detailInstalledMod.Id, StringComparison.OrdinalIgnoreCase));

        if (_detailCatalogMod is null && _detailInstalledMod is null)
            HasSelectedModDetail = false;
        else
            RaiseModDetailActionProperties();
    }

    private void RaiseModDetailActionProperties()
    {
        RaisePropertyChanged(nameof(HasModDetailTags));
        RaisePropertyChanged(nameof(ModDetailCanInstall));
        RaisePropertyChanged(nameof(ModDetailIsInstalled));
        RaisePropertyChanged(nameof(ModDetailCanUpdate));
        RaisePropertyChanged(nameof(HasModDetailUpdate));
        RaisePropertyChanged(nameof(ModDetailUpdateVersion));
        RaisePropertyChanged(nameof(ModDetailToggleLabel));
        RaisePropertyChanged(nameof(PlayMapButtonText));
    }

    private Task InstallCatalogModAsync(ModCatalogItem? item) =>
        item is null ? Task.CompletedTask : BeginModInstallOrUpdateAsync(item, isUpdate: false);

    private Task UpdateInstalledModAsync(InstalledModView? mod)
    {
        if (mod is null) return Task.CompletedTask;
        if (mod.CatalogEntry is null)
        {
            SetError(CoreStrings.T($"No catalog update info found for '{mod.DisplayName}'.", $"'{mod.DisplayName}' 모드의 카탈로그 업데이트 정보를 찾을 수 없습니다."));
            return Task.CompletedTask;
        }

        return BeginModInstallOrUpdateAsync(mod.CatalogEntry, isUpdate: true);
    }

    private async Task BeginModInstallOrUpdateAsync(ModCatalogItem item, bool isUpdate)
    {
        ClearError();
        if (IsGameRunning)
        {
            SetError(CoreStrings.T("Cannot install or update mods while the game is running.", "게임이 실행 중일 때는 모드를 설치하거나 업데이트할 수 없습니다."));
            return;
        }

        string? selectedDownloadUrl = null;
        if (Core.Services.ModService.TryBuildGitHubReleaseApiUrl(item.DownloadUrl) is not null)
        {
            var checkProgress = CreateProgressReporter();
            checkProgress.Report(new DownloadProgress(
                item.Name,
                0,
                null,
                CoreStrings.T("Checking release ZIP assets...", "릴리스 ZIP 파일 목록 확인 중...")));
            IReadOnlyList<ModReleaseAsset> assets;
            try
            {
                assets = await _modService.GetReleaseZipAssetsAsync(item.DownloadUrl);
            }
            finally
            {
                IsProgressVisible = false;
            }

            if (assets.Count > 1)
            {
                ModReleaseAssets.Clear();
                foreach (var asset in assets)
                    ModReleaseAssets.Add(asset);

                _pendingModAssetItem = item;
                _pendingModAssetIsUpdate = isUpdate;
                ModAssetModalTitle = Loc.Format("ModAssetModalTitleFormat", item.Name);
                ModAssetModalSubtitle = Loc.Get("ModAssetModalSubtitle");
                ModAssetModalConfirmText = isUpdate ? Loc.Get("BtnUpdate") : Loc.Get("BtnInstall");
                SelectedModReleaseAsset = assets.FirstOrDefault(a => a.IsRecommended) ?? assets[0];
                IsModAssetModalOpen = true;
                return;
            }

            if (assets.Count == 1)
                selectedDownloadUrl = assets[0].DownloadUrl;
        }

        await ExecuteCatalogModOperationAsync(item, isUpdate, selectedDownloadUrl);
    }

    private async Task ConfirmModAssetModalAsync()
    {
        var item = _pendingModAssetItem;
        var isUpdate = _pendingModAssetIsUpdate;
        var chosen = SelectedModReleaseAsset;
        CancelModAssetModal();

        if (item is null || chosen is null)
            return;

        await ExecuteCatalogModOperationAsync(item, isUpdate, chosen.DownloadUrl);
    }

    private void CancelModAssetModal()
    {
        _pendingModAssetItem = null;
        _pendingModAssetIsUpdate = false;
        IsModAssetModalOpen = false;
    }

    private async Task ExecuteCatalogModOperationAsync(ModCatalogItem item, bool isUpdate, string? downloadUrlOverride)
    {
        ClearError();
        var progress = CreateProgressReporter();
        try
        {
            var res = isUpdate
                ? await _modService.UpdateModAsync(GetActiveGamePath(), item, IsGameRunning, progress, downloadUrlOverride: downloadUrlOverride)
                : await _modService.InstallModAsync(GetActiveGamePath(), item, IsGameRunning, progress, downloadUrlOverride: downloadUrlOverride);

            if (!res.Success || res.Data is null)
            {
                SetError(res.Message, res.ErrorDetail);
                return;
            }

            if (!isUpdate && !string.IsNullOrWhiteSpace(_settings.ActiveInstanceId))
            {
                foreach (var installed in res.Data)
                    _instanceService.SyncModIntoInstance(_settings.ActiveInstanceId, installed, enabled: true);
            }

            RefreshInstalledModsList();
            if (!isUpdate)
                RefreshInstances();
            NotifyStatus(res.Message);
        }
        finally
        {
            IsProgressVisible = false;
        }
    }

    private async Task ImportExternalModZipAsync()
    {
        ClearError();
        var dialog = new OpenFileDialog
        {
            Title = CoreStrings.T("Select UMM Mod ZIP File", "설치할 UMM 모드 ZIP 파일 선택"),
            Filter = CoreStrings.T("ZIP Files (*.zip)|*.zip", "ZIP 파일 (*.zip)|*.zip")
        };

        if (dialog.ShowDialog() != true)
            return;

        var progress = CreateProgressReporter();
        try
        {
            var res = await _modService.InstallFromZipAsync(GetActiveGamePath(), dialog.FileName, IsGameRunning, progress);
            if (!res.Success || res.Data is null)
            {
                SetError(res.Message, res.ErrorDetail);
                return;
            }

            if (!string.IsNullOrWhiteSpace(_settings.ActiveInstanceId))
            {
                foreach (var installed in res.Data)
                    _instanceService.SyncModIntoInstance(_settings.ActiveInstanceId, installed, enabled: true);
            }

            RefreshInstalledModsList();
            RefreshInstances();
            NotifyStatus(res.Message);
        }
        finally
        {
            IsProgressVisible = false;
        }
    }

    private void ToggleInstalledMod(InstalledModView? mod)
    {
        if (mod is null) return;
        ClearError();
        var newState = !mod.IsEnabled;
        var res = _modService.SetModEnabled(GetActiveGamePath(), mod.Id, newState, IsGameRunning);
        if (!res.Success)
        {
            SetError(res.Message, res.ErrorDetail);
            return;
        }

        if (!string.IsNullOrWhiteSpace(_settings.ActiveInstanceId))
        {
            var inst = _instanceService.LoadInstanceConfig(_settings.ActiveInstanceId);
            if (inst is not null)
            {
                var entry = inst.Mods.FirstOrDefault(m => m.ModId.Equals(mod.Id, StringComparison.OrdinalIgnoreCase));
                if (entry is not null)
                {
                    entry.Enabled = newState;
                    _instanceService.SaveInstanceConfig(inst);
                }
                else if (newState)
                {
                    inst.Mods.Add(new InstanceModEntry
                    {
                        ModId = mod.Id,
                        FolderName = mod.FolderName,
                        Enabled = true
                    });
                    _instanceService.SaveInstanceConfig(inst);
                    RefreshInstances();
                }
            }
        }

        RefreshInstalledModsList();
        NotifyStatus(res.Message);
    }

    private void DeleteInstalledMod(InstalledModView? mod)
    {
        if (mod is null) return;
        OpenConfirmModal(
            Loc.Get("ConfirmDeleteModTitle"),
            Loc.Format("ConfirmDeleteModBody", mod.DisplayName),
            Loc.Get("BtnDelete"),
            () =>
            {
                ClearError();
                var res = _modService.DeleteMod(GetActiveGamePath(), mod.Id, IsGameRunning);
                if (!res.Success)
                {
                    SetError(res.Message, res.ErrorDetail);
                    return;
                }

                _instanceService.RemoveModFromAllInstances(mod.Id);
                RefreshInstalledModsList();
                RefreshInstances();
                NotifyStatus(res.Message);
            });
    }

}
