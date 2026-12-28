using AdofaiLauncher.App.Infrastructure;
using AdofaiLauncher.Core.Localization;
using AdofaiLauncher.Core.Models;
using Microsoft.Win32;

namespace AdofaiLauncher.App.ViewModels;

public sealed partial class MainViewModel
{
    private async Task CheckUpdatesAndReleaseNotesOnStartupAsync(bool justUpdated)
    {
        var updateRes = await _updateService.CheckForUpdatesAsync(UpdateRepoUrl);
        var hasUpdate = updateRes.Success && updateRes.Data is { IsUpdateAvailable: true, UpdateInfo: not null };

        if (hasUpdate && updateRes.Data is not null)
        {
            var targetVer = updateRes.Data.TargetVersion;
            var notesRes = await _releaseProvider.FetchReleaseNotesAsync(UpdateRepoUrl, targetVer);

            RunOnUi(() =>
            {
                UpdateStatusText = updateRes.Data.Message;
                _pendingUpdateInfo = updateRes.Data.UpdateInfo;
                CanApplyUpdate = true;

                var notes = notesRes.Success && notesRes.Data is not null
                    ? notesRes.Data
                    : BuildFallbackReleaseNotes(targetVer ?? string.Empty, updateRes.Data.Message);

                SetHomeReleaseNotes(notes, isNewUpdate: true);
                ShowReleaseModal(notes, isUpdateAvailable: true, currentVersion: updateRes.Data.CurrentVersion);
            });
            return;
        }

        // No newer installable update: load release notes for current version (or latest) for Home card & post-update popup.
        var currentNotesRes = await _releaseProvider.FetchReleaseNotesAsync(UpdateRepoUrl, AppVersion);
        if (!currentNotesRes.Success || currentNotesRes.Data is null)
            return;

        RunOnUi(() =>
        {
            SetHomeReleaseNotes(currentNotesRes.Data, isNewUpdate: false);
            if (justUpdated)
                ShowReleaseModal(currentNotesRes.Data, isUpdateAvailable: false, currentVersion: AppVersion);
        });
    }

    private void SetHomeReleaseNotes(GitHubReleaseNotes notes, bool isNewUpdate)
    {
        _latestReleaseNotes = notes;
        HomeReleaseSummaryLines.Clear();
        foreach (var line in notes.SummaryLines)
            HomeReleaseSummaryLines.Add(line);

        HomeReleaseHeaderText = isNewUpdate
            ? Loc.Format("HomeReleaseNewHeaderFormat", notes.Version)
            : Loc.Format("HomeReleaseNotesHeaderFormat", notes.Version);
        RaisePropertyChanged(nameof(HasHomeReleaseSummary));
    }

    private void RefreshHomeReleaseHeader()
    {
        if (_latestReleaseNotes is null)
            return;
        HomeReleaseHeaderText = CanApplyUpdate
            ? Loc.Format("HomeReleaseNewHeaderFormat", _latestReleaseNotes.Version)
            : Loc.Format("HomeReleaseNotesHeaderFormat", _latestReleaseNotes.Version);
    }

    private void OpenCurrentReleaseNotesModal()
    {
        if (_latestReleaseNotes is null)
            return;

        ShowReleaseModal(_latestReleaseNotes, isUpdateAvailable: CanApplyUpdate, currentVersion: AppVersion);
    }

    private void ShowReleaseModal(GitHubReleaseNotes notes, bool isUpdateAvailable, string currentVersion)
    {
        IsReleaseModalUpdateAvailable = isUpdateAvailable;
        ReleaseModalBadgeText = isUpdateAvailable ? Loc.Get("UpdateAvailableBadge") : Loc.Get("WhatsNewBadge");
        ReleaseModalVersionText = isUpdateAvailable && !string.IsNullOrWhiteSpace(notes.Version)
            ? $"v{currentVersion} → v{notes.Version}"
            : $"v{notes.Version}";
        ReleaseModalDateText = notes.PublishedAtUtc is { } dt ? dt.ToLocalTime().ToString("yyyy-MM-dd") : string.Empty;
        ReleaseModalTitle = notes.Title;
        ReleaseModalHtmlUrl = notes.HtmlUrl;

        ReleaseModalBlocks.Clear();
        foreach (var block in notes.Blocks)
            ReleaseModalBlocks.Add(block);

        RaisePropertyChanged(nameof(HasReleaseModalBlocks));
        RaisePropertyChanged(nameof(HasNoReleaseModalBlocks));
        IsReleaseModalOpen = true;
    }

    private async Task ApplyUpdateFromModalAsync()
    {
        IsReleaseModalOpen = false;
        await ApplyUpdateAsync();
    }

    private GitHubReleaseNotes BuildFallbackReleaseNotes(string targetVersion, string message) =>
        new()
        {
            TagName = $"v{targetVersion}",
            Version = targetVersion,
            Title = $"AdofaiLauncher v{targetVersion}",
            HtmlUrl = $"{(string.IsNullOrWhiteSpace(UpdateRepoUrl) ? LauncherSettings.DefaultUpdateRepositoryUrl : UpdateRepoUrl.Trim()).TrimEnd('/')}/releases/tag/v{targetVersion}",
            Blocks = [new ReleaseNoteBlock(ReleaseNoteBlockKind.Text, message)],
            SummaryLines = [message]
        };


    private async Task ExportBackupAsync()
    {
        ClearError();
        var dialog = new SaveFileDialog
        {
            Title = CoreStrings.T("Choose Backup ZIP Save Location", "백업 ZIP 저장 위치 선택"),
            Filter = CoreStrings.T("ZIP Backup Files (*.zip)|*.zip", "ZIP 백업 파일 (*.zip)|*.zip"),
            FileName = $"AdofaiLauncher-backup-{DateTime.Now:yyyyMMdd-HHmm}.zip"
        };

        if (dialog.ShowDialog() != true)
            return;

        var progress = CreateProgressReporter();
        try
        {
            var res = await _backupService.ExportBackupAsync(dialog.FileName, AppVersion, progress);
            if (!res.Success) SetError(res.Message, res.ErrorDetail);
            else NotifyStatus(res.Message);
        }
        finally
        {
            IsProgressVisible = false;
        }
    }

    private async Task RestoreBackupAsync()
    {
        ClearError();
        var dialog = new OpenFileDialog
        {
            Title = CoreStrings.T("Select Backup ZIP File to Restore", "복원할 백업 ZIP 파일 선택"),
            Filter = CoreStrings.T("ZIP Backup Files (*.zip)|*.zip", "ZIP 백업 파일 (*.zip)|*.zip")
        };

        if (dialog.ShowDialog() != true)
            return;

        var progress = CreateProgressReporter();
        try
        {
            var res = await _backupService.RestoreBackupAsync(dialog.FileName, IsGameRunning, progress);
            if (!res.Success)
            {
                SetError(res.Message, res.ErrorDetail);
                return;
            }

            _settings = _settingsService.Load();
            _initializing = true;
            LoadFromSettings(_settings);
            _applyTheme(_settings.IsDarkTheme);
            _applyLanguage(_settings.Language);
            _initializing = false;
            RefreshLocalizedBindings();
            ValidateCurrentGamePath();
            RefreshGameVersions();
            RefreshLoaderStatus();
            RefreshInstalledModsList();
            RefreshInstalledMaps();
            RefreshInstances();
            NotifyStatus(res.Message);
        }
        finally
        {
            IsProgressVisible = false;
        }
    }

    private async Task CheckUpdatesAsync()
    {
        ClearError();
        SaveLauncherSettings();
        UpdateStatusText = CoreStrings.T("Checking for updates...", "업데이트 확인 중...");
        CanApplyUpdate = false;
        _pendingUpdateInfo = null;

        var res = await _updateService.CheckForUpdatesAsync(UpdateRepoUrl);
        if (!res.Success || res.Data is null)
        {
            UpdateStatusText = res.Message;
            SetError(res.Message, res.ErrorDetail);
            return;
        }

        UpdateStatusText = res.Data.Message;
        _pendingUpdateInfo = res.Data.UpdateInfo;
        CanApplyUpdate = res.Data.IsUpdateAvailable && _pendingUpdateInfo is not null;
        NotifyStatus(res.Data.Message);

        var targetVer = res.Data.IsUpdateAvailable ? res.Data.TargetVersion : AppVersion;
        var notesRes = await _releaseProvider.FetchReleaseNotesAsync(UpdateRepoUrl, targetVer);
        var notes = notesRes.Success && notesRes.Data is not null
            ? notesRes.Data
            : (res.Data.IsUpdateAvailable ? BuildFallbackReleaseNotes(targetVer ?? string.Empty, res.Data.Message) : null);

        if (notes is not null)
        {
            SetHomeReleaseNotes(notes, isNewUpdate: CanApplyUpdate);
            if (CanApplyUpdate)
                ShowReleaseModal(notes, isUpdateAvailable: true, currentVersion: res.Data.CurrentVersion);
        }
    }

    private async Task ApplyUpdateAsync()
    {
        if (_pendingUpdateInfo is null)
            return;

        ClearError();
        var progress = CreateProgressReporter();
        try
        {
            var res = await _updateService.DownloadAndApplyUpdateAsync(UpdateRepoUrl, _pendingUpdateInfo, progress);
            if (!res.Success)
                SetError(res.Message, res.ErrorDetail);
        }
        finally
        {
            IsProgressVisible = false;
        }
    }

}
