using System.IO;
using System.Net.Http;
using System.Windows;
using AdofaiLauncher.App.Services;
using AdofaiLauncher.App.ViewModels;
using AdofaiLauncher.Core.Localization;
using AdofaiLauncher.Core.Providers;
using AdofaiLauncher.Core.Services;
using AdofaiLauncher.Core.Storage;
using Microsoft.Win32;

namespace AdofaiLauncher.App;

public partial class App : Application
{
    private readonly HttpClient _httpClient = new() { Timeout = TimeSpan.FromSeconds(30) };
    private GameProcessService? _gameProcessService;

    public void ApplyTheme(bool isDark)
    {
        var uri = new Uri(isDark ? "Themes/DarkTheme.xaml" : "Themes/LightTheme.xaml", UriKind.Relative);
        var dict = new ResourceDictionary { Source = uri };
        var merged = Resources.MergedDictionaries;
        if (merged.Count > 0)
            merged[0] = dict;
        else
            merged.Add(dict);
    }

    public void ApplyLanguage(string languageCode)
    {
        var isKorean = string.Equals(languageCode, "ko", StringComparison.OrdinalIgnoreCase);
        CoreStrings.CurrentLanguage = isKorean ? "ko" : "en";
        var uri = new Uri(isKorean ? "Localization/Strings.ko.xaml" : "Localization/Strings.en.xaml", UriKind.Relative);
        var dict = new ResourceDictionary { Source = uri };
        var merged = Resources.MergedDictionaries;
        if (merged.Count > 1)
            merged[1] = dict;
        else
            merged.Add(dict);
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        var paths = new LauncherPaths();
        paths.EnsureBaseDirectories();

        var logger = new FileLogger(paths);
        DispatcherUnhandledException += (_, args) =>
        {
            logger.Error("App", $"Unhandled UI exception: {args.Exception}");
        };
        var settingsService = new LauncherSettingsService(paths, logger);
        var initialSettings = settingsService.Load();
        ApplyTheme(initialSettings.IsDarkTheme);
        ApplyLanguage(initialSettings.Language);
        logger.Info("App", CoreStrings.T("AdofaiLauncher started.", "AdofaiLauncher 시작됨"));

        var gamePathService = new GamePathService(logger, ReadSteamInstallPathFromRegistry);
        var gameProcessService = new GameProcessService(gamePathService, logger);
        _gameProcessService = gameProcessService;
        var modLoaderService = new ModLoaderService(gamePathService, paths, _httpClient, logger);
        var bundledCatalog = Path.Combine(AppContext.BaseDirectory, "Resources", "default-mod-catalog.json");
        IModCatalogProvider modCatalogProvider = new JsonModCatalogProvider(_httpClient, bundledCatalog);
        var modService = new ModService(gamePathService, paths, _httpClient, logger);
        ITufMapProvider tufMapProvider = new TufApiMapProvider(_httpClient);
        var mapService = new MapService(paths, gameProcessService, _httpClient, logger);
        var instanceService = new InstanceService(paths, gamePathService, gameProcessService, modService, logger, modLoaderService);
        var branchPresetsPath = Path.Combine(AppContext.BaseDirectory, "Resources", "steam-branch-presets.json");
        var gameVersionService = new GameVersionService(paths, gamePathService, _httpClient, logger, branchPresetsPath);
        var backupService = new BackupService(paths, logger);
        var updateService = new UpdateService(logger);
        IGitHubReleaseProvider releaseProvider = new GitHubReleaseProvider(_httpClient);

        var viewModel = new MainViewModel(
            paths,
            logger,
            settingsService,
            gamePathService,
            gameProcessService,
            modLoaderService,
            modCatalogProvider,
            modService,
            tufMapProvider,
            mapService,
            instanceService,
            gameVersionService,
            backupService,
            updateService,
            releaseProvider,
            ApplyTheme,
            ApplyLanguage);

        var window = new MainWindow { DataContext = viewModel };
        MainWindow = window;
        window.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _gameProcessService?.Dispose();
        _httpClient.Dispose();
        base.OnExit(e);
    }

    private static string? ReadSteamInstallPathFromRegistry()
    {
        try
        {
            var hkcu = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null) as string;
            if (!string.IsNullOrWhiteSpace(hkcu))
                return hkcu;

            return Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath", null) as string;
        }
        catch
        {
            return null;
        }
    }
}
