using AdofaiLauncher.Core.Localization;
using AdofaiLauncher.Core.Models;
using AdofaiLauncher.Core.Storage;

namespace AdofaiLauncher.Core.Services;

public sealed class LauncherSettingsService
{
    private readonly LauncherPaths _paths;
    private readonly FileLogger _logger;

    public LauncherSettingsService(LauncherPaths paths, FileLogger logger)
    {
        _paths = paths;
        _logger = logger;
    }

    public LauncherSettings Load()
    {
        _paths.EnsureBaseDirectories();
        var settings = JsonStore.LoadOrDefault(
            _paths.SettingsFile,
            SchemaVersions.CurrentSettings,
            s => s.SchemaVersion,
            () => new LauncherSettings());

        settings.Dev ??= new DevEnvironmentConfig();
        if (string.IsNullOrWhiteSpace(settings.Language))
            settings.Language = "en";
        if (string.IsNullOrWhiteSpace(settings.UpdateRepositoryUrl))
            settings.UpdateRepositoryUrl = LauncherSettings.DefaultUpdateRepositoryUrl;
        return settings;
    }

    public void Save(LauncherSettings settings)
    {
        settings.SchemaVersion = SchemaVersions.CurrentSettings;
        settings.Dev ??= new DevEnvironmentConfig();
        JsonStore.SaveAtomic(_paths.SettingsFile, settings);
        _logger.Info("Settings", CoreStrings.T("Launcher settings saved.", "런처 설정을 저장했습니다."));
    }

    public LauncherSettings Reset(string? preserveLastSeenAppVersion = null)
    {
        var defaults = new LauncherSettings
        {
            LastSeenAppVersion = preserveLastSeenAppVersion ?? string.Empty
        };
        Save(defaults);
        _logger.Info("Settings", CoreStrings.T("Launcher settings reset to defaults.", "런처 설정을 기본값으로 초기화했습니다."));
        return defaults;
    }
}
