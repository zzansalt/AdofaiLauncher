using System.Reflection;
using AdofaiLauncher.Core.Localization;
using AdofaiLauncher.Core.Models;
using AdofaiLauncher.Core.Services;
using Velopack;
using Velopack.Sources;

namespace AdofaiLauncher.App.Services;

public sealed record UpdateCheckResult(
    bool IsUpdateAvailable,
    string CurrentVersion,
    string? TargetVersion,
    bool IsInstalledApp,
    UpdateInfo? UpdateInfo,
    string Message);

public sealed class UpdateService
{
    private readonly FileLogger _logger;

    public UpdateService(FileLogger logger)
    {
        _logger = logger;
    }

    public string GetCurrentVersion()
    {
        var version = Assembly.GetExecutingAssembly().GetName().Version;
        return version is null ? "1.0.0" : $"{version.Major}.{version.Minor}.{version.Build}";
    }

    public async Task<OperationResult<UpdateCheckResult>> CheckForUpdatesAsync(string repositoryUrl)
    {
        var currentVersion = GetCurrentVersion();
        var effectiveUrl = string.IsNullOrWhiteSpace(repositoryUrl)
            ? LauncherSettings.DefaultUpdateRepositoryUrl
            : repositoryUrl.Trim();

        try
        {
            var source = new GithubSource(effectiveUrl, null, false);
            var mgr = new UpdateManager(source);

            if (!mgr.IsInstalled)
            {
                var devMsg = CoreStrings.T(
                    "Auto-update is unavailable in portable/dev mode.",
                    "현재 설치 버전으로 실행되지 않아 자동 업데이트를 적용할 수 없습니다. (개발/포터블 모드)");
                _logger.Info("Update", devMsg);
                return OperationResult<UpdateCheckResult>.Ok(
                    new UpdateCheckResult(false, currentVersion, null, false, null, devMsg), devMsg);
            }

            var installedVer = mgr.CurrentVersion?.ToString() ?? currentVersion;
            var updateInfo = await mgr.CheckForUpdatesAsync();
            if (updateInfo is null)
            {
                var upToDate = CoreStrings.T($"You are using the latest version (v{installedVer}).", $"최신 버전을 사용 중입니다 (v{installedVer}).");
                _logger.Info("Update", upToDate);
                return OperationResult<UpdateCheckResult>.Ok(
                    new UpdateCheckResult(false, installedVer, null, true, null, upToDate), upToDate);
            }

            var targetVer = updateInfo.TargetFullRelease.Version.ToString();
            var availMsg = CoreStrings.T($"New version available: v{targetVer} (current v{installedVer}).", $"새 버전(v{targetVer})이 있습니다. (현재 v{installedVer})");
            _logger.Info("Update", availMsg);
            return OperationResult<UpdateCheckResult>.Ok(
                new UpdateCheckResult(true, installedVer, targetVer, true, updateInfo, availMsg), availMsg);
        }
        catch (Exception ex)
        {
            _logger.Error("Update", CoreStrings.T("Update check failed (existing user data preserved)", "업데이트 확인 실패 (기존 사용자 데이터는 유지됩니다)"), ex);
            return OperationResult<UpdateCheckResult>.Fail(
                CoreStrings.T("Update check failed. Your settings and data remain intact.", "업데이트 확인에 실패했습니다. 기존 설정과 데이터는 안전하게 유지됩니다."),
                ex.Message);
        }
    }

    public async Task<OperationResult> DownloadAndApplyUpdateAsync(
        string repositoryUrl,
        UpdateInfo updateInfo,
        IProgress<DownloadProgress>? progress = null)
    {
        var opName = CoreStrings.T("Launcher Auto-Update", "런처 자동 업데이트");
        try
        {
            var effectiveUrl = string.IsNullOrWhiteSpace(repositoryUrl)
                ? LauncherSettings.DefaultUpdateRepositoryUrl
                : repositoryUrl.Trim();
            var source = new GithubSource(effectiveUrl, null, false);
            var mgr = new UpdateManager(source);

            if (!mgr.IsInstalled)
                return OperationResult.Fail(CoreStrings.T("Auto-update can only be applied in an installed build.", "설치된 런처 환경에서만 업데이트를 적용할 수 있습니다."));

            progress?.Report(new DownloadProgress(opName, 0, 100, CoreStrings.T("Downloading update package...", "업데이트 패키지 다운로드 중...")));
            await mgr.DownloadUpdatesAsync(updateInfo, percent =>
            {
                progress?.Report(new DownloadProgress(opName, percent, 100, CoreStrings.T($"Downloading update... ({percent}%)", $"업데이트 다운로드 중... ({percent}%)")));
            });

            _logger.Info("Update", CoreStrings.T($"Update downloaded (v{updateInfo.TargetFullRelease.Version}). Restarting.", $"업데이트 다운로드 완료 (v{updateInfo.TargetFullRelease.Version}). 재시작합니다."));
            mgr.ApplyUpdatesAndRestart(updateInfo);
            return OperationResult.Ok(CoreStrings.T("Applying update and restarting launcher.", "업데이트를 적용하고 런처를 재시작합니다."));
        }
        catch (Exception ex)
        {
            _logger.Error("Update", CoreStrings.T("Update apply failed (existing user data preserved)", "업데이트 적용 실패 (기존 사용자 데이터는 유지됩니다)"), ex);
            progress?.Report(new DownloadProgress(opName, 0, null, CoreStrings.T($"Error: {ex.Message}", $"오류: {ex.Message}"), IsError: true));
            return OperationResult.Fail(CoreStrings.T("Failed to apply update. Your settings and instances remain intact.", "업데이트 적용에 실패했습니다. 기존 설정과 인스턴스 데이터는 그대로 유지됩니다."), ex.Message);
        }
    }
}
