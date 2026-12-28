using System.IO;
using AdofaiLauncher.App.Infrastructure;
using AdofaiLauncher.Core.Localization;
using AdofaiLauncher.Core.Models;
using AdofaiLauncher.Core.Services;
using Microsoft.Win32;

namespace AdofaiLauncher.App.ViewModels;

public sealed partial class MainViewModel
{
    private void RefreshGameVersions(string? preferVersionId = null)
    {
        var keepId = preferVersionId ?? SelectedInstanceGameVersion?.Id ?? SelectedInstance?.GameVersionId ?? GameVersionIds.DefaultPublic;
        var versions = _gameVersionService.GetAvailableVersions(GamePath);

        AvailableGameVersions.Clear();
        foreach (var v in versions)
        {
            AvailableGameVersions.Add(new GameVersionItemVm
            {
                Id = v.Id,
                DisplayName = v.DisplayName,
                BranchName = v.BranchName,
                IsDefaultPublic = v.IsDefaultPublic,
                IsPrivateBranch = v.IsPrivateBranch,
                IsLocalCustom = v.IsLocalCustom,
                InstallPath = v.InstallPath,
                BuildId = v.BuildId,
                Description = v.Description
            });
        }

        SelectedInstanceGameVersion = AvailableGameVersions.FirstOrDefault(v => v.Id.Equals(keepId, StringComparison.OrdinalIgnoreCase))
            ?? AvailableGameVersions.FirstOrDefault();

        if (SteamBranchOptions.Count == 0)
        {
            foreach (var b in _gameVersionService.GetDefaultBranches())
                SteamBranchOptions.Add(b);
            SelectedSteamBranch = SteamBranchOptions.FirstOrDefault();
        }
    }

    private void BrowseVersionsDirectory()
    {
        var dialog = new OpenFolderDialog
        {
            Title = CoreStrings.T("Select Game Versions Download Folder", "게임 버전 다운로드 폴더 선택")
        };

        if (dialog.ShowDialog() == true)
        {
            VersionsDownloadDirectory = dialog.FolderName;
            _settings.VersionsDirectory = dialog.FolderName;
            _settingsService.Save(_settings);
            NotifyStatus(CoreStrings.T("Updated game versions download folder.", "게임 버전 다운로드 폴더를 변경했습니다."));
        }
    }

    private void ResetVersionsDirectory()
    {
        _settings.VersionsDirectory = string.Empty;
        _settingsService.Save(_settings);
        VersionsDownloadDirectory = _paths.VersionsDirectory;
        NotifyStatus(CoreStrings.T("Restored default game versions folder.", "게임 버전 다운로드 폴더를 기본 경로로 되돌렸습니다."));
    }

    private void OpenVersionManagerModal()
    {
        ClearError();
        RefreshGameVersions();
        if (string.IsNullOrWhiteSpace(SteamUsername))
        {
            var detected = _gameVersionService.DetectSteamAccountName(GamePath);
            if (!string.IsNullOrWhiteSpace(detected))
                SteamUsername = detected;
        }
        IsVersionManagerModalOpen = true;
    }

    private async Task FetchSteamBranchesAsync()
    {
        if (IsDownloadingGameVersion)
            return;

        ClearError();
        IsDownloadingGameVersion = true;
        var progress = CreateProgressReporter();
        try
        {
            var res = await _gameVersionService.QueryPublicBranchesAsync(progress);
            if (!res.Success || res.Data is null)
            {
                SetError(res.Message, res.ErrorDetail);
                return;
            }

            var selectableBranches = res.Data
                .Where(b => !b.PasswordRequired || !string.IsNullOrWhiteSpace(b.PresetBetaPassword))
                .ToList();
            if (selectableBranches.Count == 0)
                selectableBranches = res.Data.ToList();

            var currentBranch = SelectedSteamBranch?.Name;
            SteamBranchOptions.Clear();
            foreach (var b in selectableBranches)
                SteamBranchOptions.Add(b);

            SelectedSteamBranch = SteamBranchOptions.FirstOrDefault(b => b.Name.Equals(currentBranch, StringComparison.OrdinalIgnoreCase))
                ?? SteamBranchOptions.FirstOrDefault();
            NotifyStatus(res.Message);
        }
        finally
        {
            IsProgressVisible = false;
            IsDownloadingGameVersion = false;
        }
    }

    public void SendSteamCmdInput(string text, bool isSecret)
    {
        var sink = _steamCmdInputSink;
        if (sink is null)
            return;

        sink(text);
        if (isSecret)
        {
            AppendSteamCmdOutput("********\n");
            IsSteamCmdPasswordMode = false;
        }
    }

    private void SendSteamCmdPlainInput()
    {
        var text = SteamCmdInputText;
        SteamCmdInputText = string.Empty;
        SendSteamCmdInput(text, isSecret: false);
    }

    private void CancelSteamVersionDownload()
    {
        try { _steamCmdCts?.Cancel(); } catch { }
    }

    private void AppendSteamCmdOutput(string chunk)
    {
        if (string.IsNullOrEmpty(chunk))
            return;

        var combined = _steamCmdConsoleOutput + chunk;
        if (combined.Length > 24000)
            combined = combined[^20000..];
        SteamCmdConsoleOutput = combined;

        if (ConPtyProcess.LooksLikePasswordPrompt(combined))
            IsSteamCmdPasswordMode = true;
    }

    private async Task DownloadSteamVersionAsync()
    {
        if (IsDownloadingGameVersion)
            return;

        ClearError();
        var selectedPresetPassword = !IsPrivateSteamBranch ? SelectedSteamBranch?.PresetBetaPassword : null;
        var effectivePrivate = IsPrivateSteamBranch || !string.IsNullOrWhiteSpace(selectedPresetPassword);
        var branch = IsPrivateSteamBranch
            ? (string.IsNullOrWhiteSpace(PrivateBranchName) ? null : PrivateBranchName.Trim())
            : (SelectedSteamBranch?.Name ?? "public");
        var betaCode = IsPrivateSteamBranch ? PrivateBetaCode.Trim() : selectedPresetPassword;

        IsDownloadingGameVersion = true;
        SteamCmdConsoleOutput = CoreStrings.T("Starting SteamCMD...\n", "SteamCMD 시작 중...\n");
        SteamCmdInputText = string.Empty;
        IsSteamCmdPasswordMode = false;
        _steamCmdCts?.Dispose();
        _steamCmdCts = new CancellationTokenSource();

        var progress = CreateProgressReporter();
        try
        {
            var customVersionsRoot = string.IsNullOrWhiteSpace(VersionsDownloadDirectory)
                ? _settings.VersionsDirectory
                : VersionsDownloadDirectory.Trim();

            if (!string.Equals(customVersionsRoot, _paths.VersionsDirectory, StringComparison.OrdinalIgnoreCase))
            {
                _settings.VersionsDirectory = customVersionsRoot;
                _settingsService.Save(_settings);
            }

            var res = await _gameVersionService.DownloadSteamBranchAsync(
                branch,
                SteamUsername,
                betaCode,
                effectivePrivate,
                SteamVersionDisplayName,
                progress,
                _steamCmdCts.Token,
                customVersionsRoot: customVersionsRoot,
                onConsoleOutput: chunk => RunOnUi(() => AppendSteamCmdOutput(chunk)),
                onInputSinkReady: sink => RunOnUi(() =>
                {
                    _steamCmdInputSink = sink;
                    IsSteamCmdInputActive = sink is not null;
                }));

            if (!res.Success || res.Data is null)
            {
                SetError(res.Message, res.ErrorDetail);
                return;
            }

            PrivateBetaCode = string.Empty;
            SteamVersionDisplayName = string.Empty;
            RefreshGameVersions(res.Data.Id);
            RefreshInstances();
            NotifyStatus(res.Message);
        }
        finally
        {
            _steamCmdInputSink = null;
            IsSteamCmdInputActive = false;
            IsSteamCmdPasswordMode = false;
            IsProgressVisible = false;
            IsDownloadingGameVersion = false;
            _steamCmdCts?.Dispose();
            _steamCmdCts = null;
        }
    }

    private void BrowseLocalVersionFolder()
    {
        var dialog = new OpenFolderDialog
        {
            Title = CoreStrings.T("Select ADOFAI Game Version Folder", "불러올 얼불춤 게임 버전 폴더 선택")
        };

        if (dialog.ShowDialog() == true)
        {
            LocalVersionFolderPath = dialog.FolderName;
            if (string.IsNullOrWhiteSpace(LocalVersionName))
                LocalVersionName = Path.GetFileName(dialog.FolderName.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        }
    }

    private void RegisterLocalVersion()
    {
        ClearError();
        var res = _gameVersionService.RegisterLocalVersion(
            LocalVersionFolderPath,
            LocalVersionName,
            branchName: LocalVersionIsPrivate ? "private-local" : "local",
            isPrivate: LocalVersionIsPrivate);

        if (!res.Success || res.Data is null)
        {
            SetError(res.Message, res.ErrorDetail);
            return;
        }

        LocalVersionFolderPath = string.Empty;
        LocalVersionName = string.Empty;
        LocalVersionIsPrivate = false;
        RefreshGameVersions(res.Data.Id);
        RefreshInstances();
        NotifyStatus(res.Message);
    }

    private void DeleteGameVersion(GameVersionItemVm? version)
    {
        if (version is null || version.IsDefaultPublic)
            return;

        var title = Loc.Get("ConfirmDeleteVersionTitle");
        var body = version.IsLocalCustom
            ? Loc.Format("ConfirmUnlinkVersionBody", version.DisplayName)
            : Loc.Format("ConfirmDeleteVersionBody", version.DisplayName);

        OpenConfirmModal(
            title,
            body,
            Loc.Get("BtnDelete"),
            () =>
            {
                ClearError();
                var res = _gameVersionService.DeleteVersion(version.Id, IsGameRunning, VersionsDownloadDirectory);
                if (!res.Success)
                {
                    SetError(res.Message, res.ErrorDetail);
                    return;
                }

                _instanceService.ResetVersionOnInstances(version.Id);
                RefreshGameVersions(GameVersionIds.DefaultPublic);
                RefreshInstances();
                RefreshLoaderStatus();
                RefreshInstalledModsList();
                NotifyStatus(res.Message);
            });
    }

    private void RefreshInstances()
    {
        var previousSelectedId = SelectedInstance?.Id ?? _settings.ActiveInstanceId;
        var versionNames = AvailableGameVersions
            .GroupBy(v => v.Id, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First().DisplayName, StringComparer.OrdinalIgnoreCase);
        var defaultLabel = versionNames.GetValueOrDefault(GameVersionIds.DefaultPublic)
            ?? CoreStrings.T("Default (Public)", "기본 공개 버전 (public)");

        _allInstances = _instanceService.GetAllInstances().ToList();
        foreach (var inst in _allInstances)
        {
            var vid = string.IsNullOrWhiteSpace(inst.GameVersionId) ? GameVersionIds.DefaultPublic : inst.GameVersionId;
            inst.GameVersionDisplay = versionNames.GetValueOrDefault(vid) ?? defaultLabel;
        }

        RecentInstances.Clear();
        foreach (var inst in _allInstances.Take(3))
            RecentInstances.Add(inst);

        FilterInstances(previousSelectedId);
        RaisePropertyChanged(nameof(ActiveInstanceName));
        RaisePropertyChanged(nameof(ActiveInstanceDisplay));
    }

    private void FilterInstances(string? preferId = null)
    {
        var keepId = preferId ?? SelectedInstance?.Id;
        Instances.Clear();

        IEnumerable<InstanceConfig> items = _allInstances;
        if (!string.IsNullOrWhiteSpace(InstanceSearchQuery))
        {
            var q = InstanceSearchQuery.Trim();
            items = items.Where(i => i.Name.Contains(q, StringComparison.OrdinalIgnoreCase));
        }

        foreach (var inst in items)
            Instances.Add(inst);

        SelectedInstance = Instances.FirstOrDefault(i => i.Id.Equals(keepId, StringComparison.OrdinalIgnoreCase))
            ?? Instances.FirstOrDefault();
    }

    private void PopulateInstanceEditor(InstanceConfig? instance)
    {
        SelectedInstanceMods.Clear();
        if (instance is null)
        {
            EditInstanceName = string.Empty;
            EditInstanceLaunchArgs = string.Empty;
            EditInstanceNotes = string.Empty;
            return;
        }

        EditInstanceName = instance.Name;
        var versionId = string.IsNullOrWhiteSpace(instance.GameVersionId) ? GameVersionIds.DefaultPublic : instance.GameVersionId;
        SelectedInstanceGameVersion = AvailableGameVersions.FirstOrDefault(v => v.Id.Equals(versionId, StringComparison.OrdinalIgnoreCase))
            ?? AvailableGameVersions.FirstOrDefault();
        EditInstanceEnableUmm = instance.EnableUmm;
        EditInstanceLaunchArgs = instance.LaunchArguments;
        EditInstanceNotes = instance.Notes;

        var trackedMods = _modService.LoadMetadata().Mods;
        var entryById = instance.Mods
            .GroupBy(m => m.ModId, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        foreach (var mod in trackedMods)
        {
            var included = entryById.TryGetValue(mod.Id, out var entry);
            SelectedInstanceMods.Add(new InstanceModItemVm
            {
                ModId = mod.Id,
                FolderName = mod.FolderName,
                DisplayName = $"{mod.DisplayName} (v{mod.Version})",
                IsIncluded = included,
                IsEnabled = entry?.Enabled ?? true
            });
        }
    }

    private void CreateTempInstance()
    {
        ClearError();
        var existingNames = _allInstances.Select(i => i.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var num = 1;
        string candidate;
        do
        {
            var n = num++;
            candidate = CoreStrings.T($"New Instance {n}", $"새 인스턴스 {n}");
        } while (existingNames.Contains(candidate));

        var res = _instanceService.CreateInstance(candidate);
        if (!res.Success || res.Data is null)
        {
            SetError(res.Message, res.ErrorDetail);
            return;
        }

        InstanceSearchQuery = string.Empty;
        RefreshInstances();
        SelectedInstance = Instances.FirstOrDefault(i => i.Id == res.Data.Id);
        NotifyStatus(CoreStrings.T(
            $"Created '{candidate}' — rename or edit it on the right.",
            $"'{candidate}' 생성됨 — 오른쪽 구성에서 이름을 변경할 수 있습니다"));
    }

    private void CloneSelectedInstance()
    {
        if (SelectedInstance is null)
        {
            SetError(CoreStrings.T("Select an instance to clone first.", "복제할 인스턴스를 먼저 선택해 주세요."));
            return;
        }

        ClearError();
        var existingNames = _allInstances.Select(i => i.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var baseName = CoreStrings.T($"{SelectedInstance.Name} Copy", $"{SelectedInstance.Name} 복제본");
        var targetName = baseName;
        var num = 2;
        while (existingNames.Contains(targetName))
            targetName = $"{baseName} {num++}";

        var res = _instanceService.CloneInstance(SelectedInstance.Id, targetName);
        if (!res.Success || res.Data is null)
        {
            SetError(res.Message, res.ErrorDetail);
            return;
        }

        RefreshInstances();
        SelectedInstance = Instances.FirstOrDefault(i => i.Id == res.Data.Id);
        NotifyStatus(res.Message);
    }

    private void DeleteSelectedInstance()
    {
        if (SelectedInstance is null)
            return;

        var target = SelectedInstance;
        OpenConfirmModal(
            Loc.Get("ConfirmDeleteInstanceTitle"),
            Loc.Format("ConfirmDeleteInstanceBody", target.Name),
            Loc.Get("BtnDelete"),
            () =>
            {
                ClearError();
                var deletedId = target.Id;
                var res = _instanceService.DeleteInstance(deletedId, _settings.ActiveInstanceId, IsGameRunning);
                if (!res.Success)
                {
                    SetError(res.Message, res.ErrorDetail);
                    return;
                }

                if (string.Equals(_settings.ActiveInstanceId, deletedId, StringComparison.OrdinalIgnoreCase))
                {
                    var remaining = _instanceService.GetAllInstances();
                    _settings.ActiveInstanceId = remaining.FirstOrDefault()?.Id;
                    _settingsService.Save(_settings);
                }

                RefreshInstances();
                NotifyStatus(res.Message);
            });
    }

    private void SaveSelectedInstanceConfig()
    {
        if (SelectedInstance is null) return;
        ClearError();

        var isEditingActive = string.Equals(_settings.ActiveInstanceId, SelectedInstance.Id, StringComparison.OrdinalIgnoreCase);
        var previousActivePath = isEditingActive ? GetActiveGamePath() : null;

        var updated = new InstanceConfig
        {
            Id = SelectedInstance.Id,
            Name = EditInstanceName.Trim(),
            GameVersionId = SelectedInstanceGameVersion?.Id ?? GameVersionIds.DefaultPublic,
            EnableUmm = EditInstanceEnableUmm,
            LaunchArguments = EditInstanceLaunchArgs.Trim(),
            Notes = EditInstanceNotes.Trim(),
            Mods = SelectedInstanceMods
                .Where(m => m.IsIncluded)
                .Select(m => new InstanceModEntry
                {
                    ModId = m.ModId,
                    FolderName = m.FolderName,
                    Enabled = m.IsEnabled
                })
                .ToList()
        };

        var res = _instanceService.SaveInstanceConfig(updated);
        if (!res.Success)
        {
            SetError(res.Message, res.ErrorDetail);
            return;
        }

        RefreshInstances();
        if (isEditingActive)
        {
            if (!IsGameRunning)
            {
                var resolvedTarget = _gameVersionService.ResolveInstanceGamePath(updated, GamePath);
                if (resolvedTarget.Success && !string.IsNullOrWhiteSpace(resolvedTarget.Data))
                {
                    var syncRes = _instanceService.SwitchInstance(updated.Id, updated.Id, resolvedTarget.Data, isGameRunning: false, currentActiveGamePath: previousActivePath);
                    if (!syncRes.Success)
                    {
                        SetError(syncRes.Message, syncRes.ErrorDetail);
                        return;
                    }
                }
            }
            RefreshLoaderStatus();
            RefreshInstalledModsList();
        }
        NotifyStatus(res.Message);
    }

    private void SwitchToSelectedInstance() => ActivateInstance(SelectedInstance, launch: false);

    private void LaunchSelectedInstance() => ActivateInstance(SelectedInstance, launch: true);

    private void QuickLaunchInstance(InstanceConfig? target) => ActivateInstance(target, launch: true);

    private void ActivateInstance(InstanceConfig? target, bool launch)
    {
        if (target is null) return;
        ClearError();

        var resolvedTarget = _gameVersionService.ResolveInstanceGamePath(target, GamePath);
        if (!resolvedTarget.Success || string.IsNullOrWhiteSpace(resolvedTarget.Data))
        {
            SetError(resolvedTarget.Message, resolvedTarget.ErrorDetail);
            return;
        }

        var currentActivePath = GetActiveGamePath();
        var res = launch
            ? _instanceService.LaunchInstance(target.Id, _settings.ActiveInstanceId, resolvedTarget.Data, currentActivePath)
            : _instanceService.SwitchInstance(target.Id, _settings.ActiveInstanceId, resolvedTarget.Data, IsGameRunning, currentActivePath);

        if (!res.Success)
        {
            SetError(res.Message, res.ErrorDetail);
            return;
        }

        _settings.ActiveInstanceId = target.Id;
        _settingsService.Save(_settings);
        RaisePropertyChanged(nameof(ActiveInstanceName));
        RaisePropertyChanged(nameof(ActiveInstanceDisplay));
        RefreshLoaderStatus();
        RefreshInstalledModsList();
        var switchNotice = target.EnableUmm && target.Mods.Count > 0 && !IsUmmInstalled
            ? CoreStrings.T($"{res.Message} (Install UMM in Mods tab to load mods on this version.)", $"{res.Message} (이 버전에 모드를 적용하려면 모드 관리 탭에서 UMM을 설치해 주세요.)")
            : res.Message;
        NotifyStatus(switchNotice);
    }

}
