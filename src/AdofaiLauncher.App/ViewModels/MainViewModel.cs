using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using AdofaiLauncher.App.Infrastructure;
using AdofaiLauncher.App.Services;
using AdofaiLauncher.Core.Localization;
using AdofaiLauncher.Core.Models;
using AdofaiLauncher.Core.Providers;
using AdofaiLauncher.Core.Services;
using AdofaiLauncher.Core.Storage;
using Microsoft.Win32;
using Velopack;

namespace AdofaiLauncher.App.ViewModels;

public sealed record ActivityLogItem(string Time, string Category, string Message);
public sealed record SortOptionItem(string Value, string Label)
{
    public override string ToString() => Label;
}
public sealed record LanguageOption(string Code, string Label)
{
    public override string ToString() => Label;
}

public sealed class InstanceModItemVm : ObservableObject
{
    private bool _isIncluded;
    private bool _isEnabled;

    public string ModId { get; init; } = string.Empty;
    public string FolderName { get; init; } = string.Empty;
    public string DisplayName { get; init; } = string.Empty;

    public bool IsIncluded
    {
        get => _isIncluded;
        set => SetProperty(ref _isIncluded, value);
    }

    public bool IsEnabled
    {
        get => _isEnabled;
        set => SetProperty(ref _isEnabled, value);
    }
}

public sealed partial class MainViewModel : ObservableObject
{
    private const int TufPageSize = 20;

    private readonly LauncherPaths _paths;
    private readonly FileLogger _logger;
    private readonly LauncherSettingsService _settingsService;
    private readonly GamePathService _gamePathService;
    private readonly GameProcessService _gameProcessService;
    private readonly ModLoaderService _modLoaderService;
    private readonly IModCatalogProvider _modCatalogProvider;
    private readonly ModService _modService;
    private readonly ITufMapProvider _tufMapProvider;
    private readonly MapService _mapService;
    private readonly InstanceService _instanceService;
    private readonly BackupService _backupService;
    private readonly UpdateService _updateService;
    private readonly Action<bool> _applyTheme;
    private readonly Action<string> _applyLanguage;

    private LauncherSettings _settings;
    private UpdateInfo? _pendingUpdateInfo;

    private int _selectedNavIndex;
    private bool _isDarkTheme;
    private LanguageOption _selectedLanguage;
    private bool _initializing = true;

    private string _gamePath = string.Empty;
    private bool _isGamePathValid;
    private string _gamePathStatus = string.Empty;
    private bool _isGameRunning;
    private string _modLoaderStatusText = string.Empty;
    private ModLoaderState _modLoaderState;
    private bool _isBridgeModInstalled;

    private string _statusMessage = string.Empty;
    private string _errorMessage = string.Empty;
    private bool _isProgressVisible;
    private bool _isProgressIndeterminate;
    private double _progressPercent;
    private string _progressLabel = string.Empty;

    private string _modSearchQuery = string.Empty;
    private string _tufSearchQuery = string.Empty;
    private double _tufMinDifficultyLevel = 1;
    private double _tufMaxDifficultyLevel = 60;
    private SortOptionItem _selectedTufSort;
    private int _tufCurrentPage = 1;
    private int _tufTotalCount;
    private bool _hasNextTufPage;
    private string _installedMapSearchQuery = string.Empty;
    private bool _favoritesOnly;
    private bool _isTufTabSelected = true;
    private bool _hasAutoLoadedTuf;
    private TufMapItem? _selectedTufMap;
    private InstalledMapRecord? _selectedInstalledMap;
    private CancellationTokenSource? _detailCts;
    private bool _hasSelectedMapDetail;
    private bool _isMapDetailLoading;
    private bool _isDetailLocalOnly;
    private string _detailTitle = string.Empty;
    private string _detailArtist = string.Empty;
    private string _detailAuthor = string.Empty;
    private string _detailDifficulty = string.Empty;
    private string _detailVideoUrl = string.Empty;
    private string? _detailVideoThumbnailUrl;
    private string _detailSourceUrl = string.Empty;
    private string _detailWorkshopUrl = string.Empty;
    private string _detailBpmDisplay = "-";
    private string _detailTilesDisplay = "-";
    private string _detailLengthDisplay = "-";
    private string _detailClearsDisplay = "-";
    private int _detailDownloads;
    private int _detailLikes;
    private TufMapItem? _detailTufItem;
    private InstalledMapRecord? _detailInstalledMap;

    private bool _isConfirmModalOpen;
    private string _confirmModalTitle = string.Empty;
    private string _confirmModalMessage = string.Empty;
    private string _confirmModalConfirmText = string.Empty;
    private Action? _pendingConfirmAction;

    private InstanceConfig? _selectedInstance;
    private string _instanceSearchQuery = string.Empty;
    private string _editInstanceName = string.Empty;
    private string _editInstanceLaunchArgs = string.Empty;
    private string _editInstanceNotes = string.Empty;

    private string _modCatalogUrl = string.Empty;
    private string _tufApiBaseUrl = string.Empty;
    private string _updateRepoUrl = LauncherSettings.DefaultUpdateRepositoryUrl;
    private string _mapLaunchArgsTemplate = string.Empty;
    private string _updateStatusText = string.Empty;
    private bool _canApplyUpdate;

    private List<ModCatalogItem> _allCatalogMods = [];
    private List<InstanceConfig> _allInstances = [];

    public MainViewModel(
        LauncherPaths paths,
        FileLogger logger,
        LauncherSettingsService settingsService,
        GamePathService gamePathService,
        GameProcessService gameProcessService,
        ModLoaderService modLoaderService,
        IModCatalogProvider modCatalogProvider,
        ModService modService,
        ITufMapProvider tufMapProvider,
        MapService mapService,
        InstanceService instanceService,
        DevEnvironmentService _,
        BackupService backupService,
        UpdateService updateService,
        Action<bool> applyTheme,
        Action<string> applyLanguage)
    {
        _paths = paths;
        _logger = logger;
        _settingsService = settingsService;
        _gamePathService = gamePathService;
        _gameProcessService = gameProcessService;
        _modLoaderService = modLoaderService;
        _modCatalogProvider = modCatalogProvider;
        _modService = modService;
        _tufMapProvider = tufMapProvider;
        _mapService = mapService;
        _instanceService = instanceService;
        _backupService = backupService;
        _updateService = updateService;
        _applyTheme = applyTheme;
        _applyLanguage = applyLanguage;

        _settings = _settingsService.Load();
        _selectedLanguage = LanguageOptions.FirstOrDefault(l => l.Code.Equals(_settings.Language, StringComparison.OrdinalIgnoreCase))
            ?? LanguageOptions[0];
        RebuildSortOptions();
        _selectedTufSort = SortOptions[0];

        NavigateCommand = new RelayCommand(p =>
        {
            if (p is string s && int.TryParse(s, out var idx))
                SelectedNavIndex = idx;
            else if (p is int i)
                SelectedNavIndex = i;
        });
        ToggleThemeCommand = new RelayCommand(ToggleTheme);

        AutoDetectGamePathCommand = new RelayCommand(AutoDetectGamePath);
        BrowseGamePathCommand = new RelayCommand(BrowseGamePath);
        SaveGamePathCommand = new RelayCommand(ApplyAndSaveGamePath);
        LaunchGameCommand = new RelayCommand(LaunchGame);
        StopGameCommand = new AsyncRelayCommand(StopGameAsync);

        RefreshLoaderAndModsCommand = new AsyncRelayCommand(RefreshModsAndCatalogAsync);
        InstallUmmCommand = new AsyncRelayCommand(() => InstallOrUpdateUmmAsync(isUpdate: false));
        UpdateUmmCommand = new AsyncRelayCommand(() => InstallOrUpdateUmmAsync(isUpdate: true));
        UninstallUmmCommand = new RelayCommand(UninstallUmm);
        InstallCatalogModCommand = new AsyncRelayCommand(p => InstallCatalogModAsync(p as ModCatalogItem));
        ImportExternalModZipCommand = new AsyncRelayCommand(ImportExternalModZipAsync);
        InstallBridgeModCommand = new RelayCommand(InstallBridgeMod);
        UpdateInstalledModCommand = new AsyncRelayCommand(p => UpdateInstalledModAsync(p as InstalledModView));
        ToggleInstalledModCommand = new RelayCommand(p => ToggleInstalledMod(p as InstalledModView));
        DeleteInstalledModCommand = new RelayCommand(p => DeleteInstalledMod(p as InstalledModView));

        SearchTufMapsCommand = new AsyncRelayCommand(() => FetchTufMapsPageAsync(1));
        PrevTufPageCommand = new AsyncRelayCommand(() => FetchTufMapsPageAsync(Math.Max(1, TufCurrentPage - 1)));
        NextTufPageCommand = new AsyncRelayCommand(() => FetchTufMapsPageAsync(TufCurrentPage + 1));
        InstallTufMapCommand = new AsyncRelayCommand(p => InstallTufMapAsync(p as TufMapItem));
        ImportExternalMapZipCommand = new RelayCommand(ImportExternalMapZip);
        RefreshInstalledMapsCommand = new RelayCommand(RefreshInstalledMaps);
        ToggleMapFavoriteCommand = new RelayCommand(p => ToggleMapFavorite(p as InstalledMapRecord));
        LaunchMapCommand = new RelayCommand(p => LaunchMap(p as InstalledMapRecord));
        DeleteMapCommand = new RelayCommand(p => DeleteMap(p as InstalledMapRecord));
        OpenUrlCommand = new RelayCommand(p => OpenExternalUrl(p as string));
        InstallSelectedDetailMapCommand = new AsyncRelayCommand(InstallSelectedDetailMapAsync);
        PlaySelectedDetailMapCommand = new RelayCommand(PlaySelectedDetailMap);
        OpenSelectedMapFolderCommand = new RelayCommand(OpenSelectedMapFolder);

        CreateInstanceCommand = new RelayCommand(CreateTempInstance);
        CloneInstanceCommand = new RelayCommand(CloneSelectedInstance);
        DeleteInstanceCommand = new RelayCommand(DeleteSelectedInstance);
        SaveInstanceConfigCommand = new RelayCommand(SaveSelectedInstanceConfig);
        SwitchInstanceCommand = new RelayCommand(SwitchToSelectedInstance);
        LaunchInstanceCommand = new RelayCommand(LaunchSelectedInstance);
        QuickLaunchInstanceCommand = new RelayCommand(p => QuickLaunchInstance(p as InstanceConfig));

        SaveLauncherSettingsCommand = new RelayCommand(SaveLauncherSettings);
        ExportBackupCommand = new AsyncRelayCommand(ExportBackupAsync);
        RestoreBackupCommand = new AsyncRelayCommand(RestoreBackupAsync);
        CheckUpdatesCommand = new AsyncRelayCommand(CheckUpdatesAsync);
        ApplyUpdateCommand = new AsyncRelayCommand(ApplyUpdateAsync);
        OpenLogsFolderCommand = new RelayCommand(OpenLogsFolder);
        RefreshLogsCommand = new RelayCommand(RefreshLogs);
        DismissErrorCommand = new RelayCommand(() => ErrorMessage = string.Empty);
        ConfirmModalAcceptCommand = new RelayCommand(AcceptConfirmModal);
        ConfirmModalCancelCommand = new RelayCommand(CancelConfirmModal);

        _gameProcessService.RunningStateChanged += running =>
            RunOnUi(() =>
            {
                IsGameRunning = running;
                NotifyStatus(running ? Loc.Get("GameStatusRunning") : Loc.Get("GameStatusIdle"));
            });

        _logger.LogWritten += line =>
            RunOnUi(() =>
            {
                LogLines.Add(line);
                while (LogLines.Count > 300)
                    LogLines.RemoveAt(0);
                RefreshRecentActivityLogs();
            });

        InitializeState();
    }

    public event Action<string>? StatusToastRequested;
    public event Action<string>? ErrorBannerRequested;

    public ObservableCollection<InstalledModView> InstalledMods { get; } = [];
    public ObservableCollection<ModCatalogItem> CatalogMods { get; } = [];
    public ObservableCollection<TufMapItem> TufSearchResults { get; } = [];
    public ObservableCollection<InstalledMapRecord> InstalledMaps { get; } = [];
    public ObservableCollection<InstalledMapRecord> RecentMaps { get; } = [];
    public ObservableCollection<string> DetailTags { get; } = [];
    public ObservableCollection<TufLeaderboardEntry> DetailLeaderboard { get; } = [];
    public ObservableCollection<InstanceConfig> Instances { get; } = [];
    public ObservableCollection<InstanceConfig> RecentInstances { get; } = [];
    public ObservableCollection<InstanceModItemVm> SelectedInstanceMods { get; } = [];
    public ObservableCollection<string> LogLines { get; } = [];
    public ObservableCollection<ActivityLogItem> RecentActivityLogs { get; } = [];

    public ObservableCollection<SortOptionItem> SortOptions { get; } = [];

    public IReadOnlyList<LanguageOption> LanguageOptions { get; } =
    [
        new("en", "English"),
        new("ko", "한국어")
    ];

    public LanguageOption SelectedLanguage
    {
        get => _selectedLanguage;
        set
        {
            if (value is null || !SetProperty(ref _selectedLanguage, value))
                return;

            if (_initializing)
                return;

            _applyLanguage(value.Code);
            _settings.Language = value.Code;
            _settingsService.Save(_settings);
            RefreshLocalizedBindings();
            NotifyStatus(Loc.Get("ToastLanguageChanged"));
        }
    }

    public string AppVersion => _updateService.GetCurrentVersion();
    public string DataRootPath => _paths.DataRoot;

    public int SelectedNavIndex
    {
        get => _selectedNavIndex;
        set
        {
            if (SetProperty(ref _selectedNavIndex, value))
            {
                RaisePropertyChanged(nameof(IsHomeSelected));
                RaisePropertyChanged(nameof(IsModsSelected));
                RaisePropertyChanged(nameof(IsMapsSelected));
                RaisePropertyChanged(nameof(IsInstancesSelected));
                RaisePropertyChanged(nameof(IsPlaySelected));
                RaisePropertyChanged(nameof(IsSettingsSelected));
                if (value == 2 && !_hasAutoLoadedTuf && TufSearchResults.Count == 0)
                {
                    _hasAutoLoadedTuf = true;
                    _ = FetchTufMapsPageAsync(1);
                }
            }
        }
    }

    public bool IsHomeSelected { get => SelectedNavIndex == 0; set { if (value) SelectedNavIndex = 0; } }
    public bool IsModsSelected { get => SelectedNavIndex == 1; set { if (value) SelectedNavIndex = 1; } }
    public bool IsMapsSelected { get => SelectedNavIndex == 2; set { if (value) SelectedNavIndex = 2; } }
    public bool IsInstancesSelected { get => SelectedNavIndex == 3; set { if (value) SelectedNavIndex = 3; } }
    public bool IsPlaySelected { get => SelectedNavIndex == 4; set { if (value) SelectedNavIndex = 4; } }
    public bool IsSettingsSelected { get => SelectedNavIndex == 5; set { if (value) SelectedNavIndex = 5; } }

    public bool IsDarkTheme
    {
        get => _isDarkTheme;
        set
        {
            if (SetProperty(ref _isDarkTheme, value))
            {
                RaisePropertyChanged(nameof(ThemeToggleLabel));
                RaisePropertyChanged(nameof(ThemeSwitchButtonText));
            }
        }
    }

    public string ThemeToggleLabel => IsDarkTheme ? Loc.Get("ThemeLight") : Loc.Get("ThemeDark");
    public string ThemeSwitchButtonText => Loc.Format("ThemeSwitchFormat", ThemeToggleLabel);
    public string CurrentVersionDisplay => Loc.Format("CurrentVersionFormat", AppVersion);
    public string DataPathDisplay => Loc.Format("DataPathFormat", DataRootPath);
    public string ActiveInstanceDisplay => Loc.Format("ActiveInstanceFormat", ActiveInstanceName);

    public string GamePath { get => _gamePath; set => SetProperty(ref _gamePath, value); }
    public bool IsGamePathValid { get => _isGamePathValid; set => SetProperty(ref _isGamePathValid, value); }
    public string GamePathStatus { get => _gamePathStatus; set => SetProperty(ref _gamePathStatus, value); }

    public bool IsGameRunning
    {
        get => _isGameRunning;
        set
        {
            if (SetProperty(ref _isGameRunning, value))
                RaisePropertyChanged(nameof(GameStatusDetailText));
        }
    }

    public string GameStatusDetailText => IsGameRunning ? Loc.Get("GameStatusRunning") : Loc.Get("GameStatusIdle");

    public string ModLoaderStatusText { get => _modLoaderStatusText; set => SetProperty(ref _modLoaderStatusText, value); }

    public ModLoaderState ModLoaderState
    {
        get => _modLoaderState;
        set
        {
            if (SetProperty(ref _modLoaderState, value))
            {
                RaisePropertyChanged(nameof(IsUmmInstalled));
                RaisePropertyChanged(nameof(IsUmmNotInstalled));
            }
        }
    }

    public bool IsUmmInstalled => ModLoaderState == ModLoaderState.Installed;
    public bool IsUmmNotInstalled => ModLoaderState != ModLoaderState.Installed;
    public bool IsBridgeModInstalled
    {
        get => _isBridgeModInstalled;
        set
        {
            if (SetProperty(ref _isBridgeModInstalled, value))
                RaisePropertyChanged(nameof(BridgeModButtonText));
        }
    }

    public string BridgeModButtonText => IsBridgeModInstalled ? Loc.Get("BtnReinstallBridge") : Loc.Get("BtnInstallBridge");

    public string StatusMessage { get => _statusMessage; set => SetProperty(ref _statusMessage, value); }
    public string ErrorMessage
    {
        get => _errorMessage;
        set
        {
            if (SetProperty(ref _errorMessage, value))
                RaisePropertyChanged(nameof(HasError));
        }
    }
    public bool HasError => !string.IsNullOrWhiteSpace(ErrorMessage);

    public bool IsProgressVisible { get => _isProgressVisible; set => SetProperty(ref _isProgressVisible, value); }
    public bool IsProgressIndeterminate { get => _isProgressIndeterminate; set => SetProperty(ref _isProgressIndeterminate, value); }
    public double ProgressPercent { get => _progressPercent; set => SetProperty(ref _progressPercent, value); }
    public string ProgressLabel { get => _progressLabel; set => SetProperty(ref _progressLabel, value); }

    public string ModSearchQuery
    {
        get => _modSearchQuery;
        set
        {
            if (SetProperty(ref _modSearchQuery, value))
                FilterCatalogMods();
        }
    }

    public string TufSearchQuery { get => _tufSearchQuery; set => SetProperty(ref _tufSearchQuery, value); }

    // 1..20 = P1..P20, 21..40 = G1..G20, 41..60 = U1..U20
    public double TufMinDifficultyLevel
    {
        get => _tufMinDifficultyLevel;
        set
        {
            var clamped = Math.Clamp(Math.Round(value), 1, 60);
            if (SetProperty(ref _tufMinDifficultyLevel, clamped))
            {
                if (_tufMaxDifficultyLevel < clamped)
                    TufMaxDifficultyLevel = clamped;
                RaisePropertyChanged(nameof(TufMinDifficultyLabel));
                RaisePropertyChanged(nameof(IsFullDifficultyRange));
            }
        }
    }

    public double TufMaxDifficultyLevel
    {
        get => _tufMaxDifficultyLevel;
        set
        {
            var clamped = Math.Clamp(Math.Round(value), 1, 60);
            if (SetProperty(ref _tufMaxDifficultyLevel, clamped))
            {
                if (_tufMinDifficultyLevel > clamped)
                    TufMinDifficultyLevel = clamped;
                RaisePropertyChanged(nameof(TufMaxDifficultyLabel));
                RaisePropertyChanged(nameof(IsFullDifficultyRange));
            }
        }
    }

    public string TufMinDifficultyLabel => FormatDifficultyLevel((int)Math.Round(TufMinDifficultyLevel));
    public string TufMaxDifficultyLabel => FormatDifficultyLevel((int)Math.Round(TufMaxDifficultyLevel));
    public bool IsFullDifficultyRange => (int)Math.Round(TufMinDifficultyLevel) <= 1 && (int)Math.Round(TufMaxDifficultyLevel) >= 60;

    public SortOptionItem SelectedTufSort
    {
        get => _selectedTufSort;
        set
        {
            if (value is not null)
                SetProperty(ref _selectedTufSort, value);
            else if (SortOptions.Count > 0)
                SetProperty(ref _selectedTufSort, SortOptions[0]);
        }
    }

    public int TufCurrentPage
    {
        get => _tufCurrentPage;
        set
        {
            if (SetProperty(ref _tufCurrentPage, value))
            {
                RaisePropertyChanged(nameof(HasPrevTufPage));
                RaisePropertyChanged(nameof(TufPageLabel));
                RaisePropertyChanged(nameof(ShowTufPagination));
            }
        }
    }

    public int TufTotalCount
    {
        get => _tufTotalCount;
        set
        {
            if (SetProperty(ref _tufTotalCount, value))
                RaisePropertyChanged(nameof(TufPageLabel));
        }
    }

    public bool HasPrevTufPage => TufCurrentPage > 1;
    public bool HasNextTufPage
    {
        get => _hasNextTufPage;
        set => SetProperty(ref _hasNextTufPage, value);
    }

    public string TufPageLabel => TufTotalCount > 0
        ? Loc.Format("PageFormat", TufCurrentPage, Math.Max(1, (int)Math.Ceiling((double)TufTotalCount / TufPageSize)), TufTotalCount)
        : Loc.Format("PageSimpleFormat", TufCurrentPage);
    public bool ShowTufPagination => TufSearchResults.Count > 0 || TufCurrentPage > 1;

    public string InstalledMapSearchQuery
    {
        get => _installedMapSearchQuery;
        set
        {
            if (SetProperty(ref _installedMapSearchQuery, value))
                RefreshInstalledMaps();
        }
    }

    public bool FavoritesOnly
    {
        get => _favoritesOnly;
        set
        {
            if (SetProperty(ref _favoritesOnly, value))
                RefreshInstalledMaps();
        }
    }

    public bool HasNoRecentMaps => RecentMaps.Count == 0;
    public bool HasNoTufResults => TufSearchResults.Count == 0;
    public bool HasNoInstalledMaps => InstalledMaps.Count == 0;

    public string InstanceSearchQuery
    {
        get => _instanceSearchQuery;
        set
        {
            if (SetProperty(ref _instanceSearchQuery, value))
                FilterInstances();
        }
    }

    public InstanceConfig? SelectedInstance
    {
        get => _selectedInstance;
        set
        {
            if (SetProperty(ref _selectedInstance, value))
                PopulateInstanceEditor(value);
        }
    }

    public string ActiveInstanceName =>
        _allInstances.FirstOrDefault(i => i.Id.Equals(_settings.ActiveInstanceId, StringComparison.OrdinalIgnoreCase))?.Name
        ?? CoreStrings.T("None", "선택 없음");

    public string EditInstanceName { get => _editInstanceName; set => SetProperty(ref _editInstanceName, value); }
    public string EditInstanceLaunchArgs { get => _editInstanceLaunchArgs; set => SetProperty(ref _editInstanceLaunchArgs, value); }
    public string EditInstanceNotes { get => _editInstanceNotes; set => SetProperty(ref _editInstanceNotes, value); }

    public string ModCatalogUrl { get => _modCatalogUrl; set => SetProperty(ref _modCatalogUrl, value); }
    public string TufApiBaseUrl { get => _tufApiBaseUrl; set => SetProperty(ref _tufApiBaseUrl, value); }
    public string UpdateRepoUrl { get => _updateRepoUrl; set => SetProperty(ref _updateRepoUrl, value); }
    public string MapLaunchArgsTemplate { get => _mapLaunchArgsTemplate; set => SetProperty(ref _mapLaunchArgsTemplate, value); }
    public string UpdateStatusText { get => _updateStatusText; set => SetProperty(ref _updateStatusText, value); }
    public bool CanApplyUpdate { get => _canApplyUpdate; set => SetProperty(ref _canApplyUpdate, value); }

    public RelayCommand NavigateCommand { get; }
    public RelayCommand ToggleThemeCommand { get; }

    public RelayCommand AutoDetectGamePathCommand { get; }
    public RelayCommand BrowseGamePathCommand { get; }
    public RelayCommand SaveGamePathCommand { get; }
    public RelayCommand LaunchGameCommand { get; }
    public AsyncRelayCommand StopGameCommand { get; }

    public AsyncRelayCommand RefreshLoaderAndModsCommand { get; }
    public AsyncRelayCommand InstallUmmCommand { get; }
    public AsyncRelayCommand UpdateUmmCommand { get; }
    public RelayCommand UninstallUmmCommand { get; }
    public AsyncRelayCommand InstallCatalogModCommand { get; }
    public AsyncRelayCommand ImportExternalModZipCommand { get; }
    public RelayCommand InstallBridgeModCommand { get; }
    public AsyncRelayCommand UpdateInstalledModCommand { get; }
    public RelayCommand ToggleInstalledModCommand { get; }
    public RelayCommand DeleteInstalledModCommand { get; }

    public AsyncRelayCommand SearchTufMapsCommand { get; }
    public AsyncRelayCommand PrevTufPageCommand { get; }
    public AsyncRelayCommand NextTufPageCommand { get; }
    public AsyncRelayCommand InstallTufMapCommand { get; }
    public RelayCommand ImportExternalMapZipCommand { get; }
    public RelayCommand RefreshInstalledMapsCommand { get; }
    public RelayCommand ToggleMapFavoriteCommand { get; }
    public RelayCommand LaunchMapCommand { get; }
    public RelayCommand DeleteMapCommand { get; }
    public RelayCommand OpenUrlCommand { get; }
    public AsyncRelayCommand InstallSelectedDetailMapCommand { get; }
    public RelayCommand PlaySelectedDetailMapCommand { get; }
    public RelayCommand OpenSelectedMapFolderCommand { get; }

    public bool IsTufTabSelected
    {
        get => _isTufTabSelected;
        set
        {
            if (SetProperty(ref _isTufTabSelected, value))
                RaisePropertyChanged(nameof(IsInstalledMapsTabSelected));
        }
    }

    public bool IsInstalledMapsTabSelected
    {
        get => !_isTufTabSelected;
        set => IsTufTabSelected = !value;
    }

    public string InstalledMapsTabLabel => Loc.Format("TabInstalledMapsFormat", _mapService.GetInstalledMaps().Count);

    public TufMapItem? SelectedTufMap
    {
        get => _selectedTufMap;
        set
        {
            if (SetProperty(ref _selectedTufMap, value) && value is not null)
                _ = LoadTufMapDetailAsync(value);
        }
    }

    public InstalledMapRecord? SelectedInstalledMap
    {
        get => _selectedInstalledMap;
        set
        {
            if (SetProperty(ref _selectedInstalledMap, value) && value is not null)
                _ = LoadInstalledMapDetailAsync(value);
        }
    }

    public bool HasSelectedMapDetail { get => _hasSelectedMapDetail; set => SetProperty(ref _hasSelectedMapDetail, value); }
    public bool IsMapDetailLoading
    {
        get => _isMapDetailLoading;
        set
        {
            if (SetProperty(ref _isMapDetailLoading, value))
                RaisePropertyChanged(nameof(ShowDetailLeaderboardEmpty));
        }
    }

    public bool IsDetailLocalOnly
    {
        get => _isDetailLocalOnly;
        set
        {
            if (SetProperty(ref _isDetailLocalOnly, value))
                RaisePropertyChanged(nameof(ShowDetailLeaderboardEmpty));
        }
    }

    public string DetailTitle { get => _detailTitle; set => SetProperty(ref _detailTitle, value); }
    public string DetailArtist { get => _detailArtist; set => SetProperty(ref _detailArtist, value); }
    public string DetailAuthor { get => _detailAuthor; set => SetProperty(ref _detailAuthor, value); }
    public string DetailDifficulty
    {
        get => _detailDifficulty;
        set
        {
            if (SetProperty(ref _detailDifficulty, value))
                RaisePropertyChanged(nameof(HasDetailDifficulty));
        }
    }

    public bool HasDetailDifficulty => !string.IsNullOrWhiteSpace(DetailDifficulty) && DetailDifficulty != "-";
    public string DetailVideoUrl
    {
        get => _detailVideoUrl;
        set
        {
            if (SetProperty(ref _detailVideoUrl, value))
                RaisePropertyChanged(nameof(HasDetailVideo));
        }
    }

    public bool HasDetailVideo => !string.IsNullOrWhiteSpace(DetailVideoUrl);
    public string? DetailVideoThumbnailUrl
    {
        get => _detailVideoThumbnailUrl;
        set
        {
            var normalized = string.IsNullOrWhiteSpace(value) ? null : value;
            if (SetProperty(ref _detailVideoThumbnailUrl, normalized))
                RaisePropertyChanged(nameof(HasDetailVideoThumbnail));
        }
    }

    public bool HasDetailVideoThumbnail => !string.IsNullOrWhiteSpace(DetailVideoThumbnailUrl);
    public string DetailSourceUrl
    {
        get => _detailSourceUrl;
        set
        {
            if (SetProperty(ref _detailSourceUrl, value))
                RaisePropertyChanged(nameof(HasDetailSourceUrl));
        }
    }

    public bool HasDetailSourceUrl => !string.IsNullOrWhiteSpace(DetailSourceUrl) && DetailSourceUrl.StartsWith("http", StringComparison.OrdinalIgnoreCase);
    public string DetailWorkshopUrl
    {
        get => _detailWorkshopUrl;
        set
        {
            if (SetProperty(ref _detailWorkshopUrl, value))
                RaisePropertyChanged(nameof(HasDetailWorkshopUrl));
        }
    }

    public bool HasDetailWorkshopUrl => !string.IsNullOrWhiteSpace(DetailWorkshopUrl);
    public string DetailBpmDisplay { get => _detailBpmDisplay; set => SetProperty(ref _detailBpmDisplay, value); }
    public string DetailTilesDisplay { get => _detailTilesDisplay; set => SetProperty(ref _detailTilesDisplay, value); }
    public string DetailLengthDisplay { get => _detailLengthDisplay; set => SetProperty(ref _detailLengthDisplay, value); }
    public string DetailClearsDisplay { get => _detailClearsDisplay; set => SetProperty(ref _detailClearsDisplay, value); }
    public int DetailDownloads { get => _detailDownloads; set => SetProperty(ref _detailDownloads, value); }
    public int DetailLikes { get => _detailLikes; set => SetProperty(ref _detailLikes, value); }

    public bool HasDetailTags => DetailTags.Count > 0;
    public bool HasDetailLeaderboard => DetailLeaderboard.Count > 0;
    public bool ShowDetailLeaderboardEmpty => HasSelectedMapDetail && !IsMapDetailLoading && !IsDetailLocalOnly && DetailLeaderboard.Count == 0;
    public bool DetailCanInstall => _detailTufItem is not null && _detailInstalledMap is null;
    public bool DetailCanPlay => _detailInstalledMap is not null;

    public RelayCommand CreateInstanceCommand { get; }
    public RelayCommand CloneInstanceCommand { get; }
    public RelayCommand DeleteInstanceCommand { get; }
    public RelayCommand SaveInstanceConfigCommand { get; }
    public RelayCommand SwitchInstanceCommand { get; }
    public RelayCommand LaunchInstanceCommand { get; }
    public RelayCommand QuickLaunchInstanceCommand { get; }

    public RelayCommand SaveLauncherSettingsCommand { get; }
    public AsyncRelayCommand ExportBackupCommand { get; }
    public AsyncRelayCommand RestoreBackupCommand { get; }
    public AsyncRelayCommand CheckUpdatesCommand { get; }
    public AsyncRelayCommand ApplyUpdateCommand { get; }
    public RelayCommand OpenLogsFolderCommand { get; }
    public RelayCommand RefreshLogsCommand { get; }
    public RelayCommand DismissErrorCommand { get; }
    public RelayCommand ConfirmModalAcceptCommand { get; }
    public RelayCommand ConfirmModalCancelCommand { get; }

    public bool IsConfirmModalOpen { get => _isConfirmModalOpen; set => SetProperty(ref _isConfirmModalOpen, value); }
    public string ConfirmModalTitle { get => _confirmModalTitle; set => SetProperty(ref _confirmModalTitle, value); }
    public string ConfirmModalMessage { get => _confirmModalMessage; set => SetProperty(ref _confirmModalMessage, value); }
    public string ConfirmModalConfirmText { get => _confirmModalConfirmText; set => SetProperty(ref _confirmModalConfirmText, value); }

    private void InitializeState()
    {
        LoadFromSettings(_settings);

        var defaultInstance = _instanceService.EnsureDefaultInstance();
        if (string.IsNullOrWhiteSpace(_settings.ActiveInstanceId))
        {
            _settings.ActiveInstanceId = defaultInstance.Id;
            _settingsService.Save(_settings);
        }

        if (string.IsNullOrWhiteSpace(_gamePath))
        {
            var auto = _gamePathService.AutoDetectGamePath();
            if (auto.IsValid)
            {
                GamePath = auto.NormalizedPath;
                _settings.GamePath = auto.NormalizedPath;
                _settingsService.Save(_settings);
            }
        }

        IsGameRunning = _gameProcessService.IsGameRunning;
        ValidateCurrentGamePath();
        RefreshLoaderStatus();
        RefreshInstalledMaps();
        RefreshInstances();
        RefreshLogs();
        UpdateStatusText = CurrentVersionDisplay;
        _initializing = false;

        _ = RefreshModsAndCatalogAsync();
        _ = CheckUpdatesOnStartupAsync();
    }

    private void RebuildSortOptions()
    {
        var currentVal = _selectedTufSort?.Value ?? "LIKES_DESC";
        SortOptions.Clear();
        SortOptions.Add(new SortOptionItem("LIKES_DESC", Loc.Get("SortLikes")));
        SortOptions.Add(new SortOptionItem("RECENT_DESC", Loc.Get("SortNewest")));
        SortOptions.Add(new SortOptionItem("CLEARS_DESC", Loc.Get("SortClears")));
        SortOptions.Add(new SortOptionItem("DIFF_DESC", Loc.Get("SortDiffDesc")));
        SortOptions.Add(new SortOptionItem("DIFF_ASC", Loc.Get("SortDiffAsc")));
        SelectedTufSort = SortOptions.FirstOrDefault(s => s.Value == currentVal) ?? SortOptions[0];
    }

    private void RefreshLocalizedBindings()
    {
        RebuildSortOptions();
        ValidateCurrentGamePath();
        RefreshLoaderStatus();
        RaisePropertyChanged(nameof(ThemeToggleLabel));
        RaisePropertyChanged(nameof(ThemeSwitchButtonText));
        RaisePropertyChanged(nameof(GameStatusDetailText));
        RaisePropertyChanged(nameof(ActiveInstanceName));
        RaisePropertyChanged(nameof(ActiveInstanceDisplay));
        RaisePropertyChanged(nameof(CurrentVersionDisplay));
        RaisePropertyChanged(nameof(DataPathDisplay));
        RaisePropertyChanged(nameof(BridgeModButtonText));
        RaisePropertyChanged(nameof(TufPageLabel));
        RaisePropertyChanged(nameof(InstalledMapsTabLabel));
        if (!CanApplyUpdate)
            UpdateStatusText = CurrentVersionDisplay;
    }

    private async Task CheckUpdatesOnStartupAsync()
    {
        if (string.IsNullOrWhiteSpace(UpdateRepoUrl))
            return;

        var res = await _updateService.CheckForUpdatesAsync(UpdateRepoUrl);
        if (!res.Success || res.Data is not { IsUpdateAvailable: true, UpdateInfo: not null })
            return;

        RunOnUi(() =>
        {
            UpdateStatusText = res.Data.Message;
            _pendingUpdateInfo = res.Data.UpdateInfo;
            CanApplyUpdate = true;

            var choice = MessageBox.Show(
                Loc.Format("UpdatePopupBody", res.Data.TargetVersion ?? string.Empty),
                Loc.Get("UpdatePopupTitle"),
                MessageBoxButton.YesNo,
                MessageBoxImage.Information);

            if (choice == MessageBoxResult.Yes)
                _ = ApplyUpdateAsync();
        });
    }

    private void LoadFromSettings(LauncherSettings settings)
    {
        GamePath = settings.GamePath;
        ModCatalogUrl = settings.ModCatalogUrl;
        TufApiBaseUrl = settings.TufApiBaseUrl;
        UpdateRepoUrl = settings.UpdateRepositoryUrl;
        MapLaunchArgsTemplate = settings.MapLaunchArgumentsTemplate;
        IsDarkTheme = settings.IsDarkTheme;
        SelectedLanguage = LanguageOptions.FirstOrDefault(l => l.Code.Equals(settings.Language, StringComparison.OrdinalIgnoreCase))
            ?? LanguageOptions[0];
    }

    private void ToggleTheme()
    {
        IsDarkTheme = !IsDarkTheme;
        _applyTheme(IsDarkTheme);
        _settings.IsDarkTheme = IsDarkTheme;
        _settingsService.Save(_settings);
    }

    private void ValidateCurrentGamePath()
    {
        var result = _gamePathService.ValidateGamePath(GamePath);
        IsGamePathValid = result.IsValid;
        GamePathStatus = result.Message;
    }

    private void AutoDetectGamePath()
    {
        ClearError();
        var result = _gamePathService.AutoDetectGamePath();
        if (!result.IsValid)
        {
            SetError(result.Message);
            ValidateCurrentGamePath();
            return;
        }

        GamePath = result.NormalizedPath;
        _settings.GamePath = result.NormalizedPath;
        _settingsService.Save(_settings);
        ValidateCurrentGamePath();
        RefreshLoaderStatus();
        RefreshInstalledModsList();
        NotifyStatus(CoreStrings.T($"Auto-detected game path: {result.NormalizedPath}", $"게임 경로 자동 탐색 완료: {result.NormalizedPath}"));
    }

    private void BrowseGamePath()
    {
        var dialog = new OpenFolderDialog
        {
            Title = CoreStrings.T("Select A Dance of Fire and Ice Installation Folder", "얼음과 불의 춤(A Dance of Fire and Ice) 설치 폴더 선택")
        };

        if (dialog.ShowDialog() == true)
        {
            GamePath = dialog.FolderName;
            ApplyAndSaveGamePath();
        }
    }

    private void ApplyAndSaveGamePath()
    {
        ClearError();
        var result = _gamePathService.ValidateGamePath(GamePath);
        IsGamePathValid = result.IsValid;
        GamePathStatus = result.Message;

        if (!result.IsValid)
        {
            SetError(result.Message);
            return;
        }

        GamePath = result.NormalizedPath;
        _settings.GamePath = result.NormalizedPath;
        _settingsService.Save(_settings);
        RefreshLoaderStatus();
        RefreshInstalledModsList();
        NotifyStatus(CoreStrings.T("Saved game path.", "게임 경로를 저장했습니다"));
    }

    private void LaunchGame()
    {
        ClearError();
        var res = !string.IsNullOrWhiteSpace(_settings.ActiveInstanceId)
            ? _instanceService.LaunchInstance(_settings.ActiveInstanceId, _settings.ActiveInstanceId, GamePath)
            : _gameProcessService.LaunchGame(GamePath);

        if (!res.Success)
        {
            SetError(res.Message, res.ErrorDetail);
            return;
        }

        NotifyStatus(res.Message);
    }

    private async Task StopGameAsync()
    {
        ClearError();
        var res = await _gameProcessService.StopGameAsync();
        if (!res.Success) SetError(res.Message, res.ErrorDetail);
        else NotifyStatus(res.Message);
    }

    private void RefreshLoaderStatus()
    {
        var status = _modLoaderService.GetStatus(GamePath);
        ModLoaderState = status.State;
        ModLoaderStatusText = status.Message;
        IsBridgeModInstalled = _modService.IsBridgeModInstalled(GamePath);
    }

    private void InstallBridgeMod()
    {
        ClearError();
        var bridgeDir = Path.Combine(AppContext.BaseDirectory, "Resources", "BridgeMod");
        var res = _modService.InstallBridgeMod(GamePath, bridgeDir, IsGameRunning);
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
            var res = await _modLoaderService.InstallOrUpdateAsync(GamePath, isUpdate, IsGameRunning, null, progress);
            RefreshLoaderStatus();
            if (!res.Success)
            {
                SetError(res.Message, res.ErrorDetail);
                return;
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
                var res = _modLoaderService.Uninstall(GamePath, IsGameRunning);
                RefreshLoaderStatus();
                if (!res.Success) SetError(res.Message, res.ErrorDetail);
                else NotifyStatus(res.Message);
            });
    }

    private async Task RefreshModsAndCatalogAsync()
    {
        RefreshLoaderStatus();
        var catRes = await _modCatalogProvider.FetchCatalogAsync(ModCatalogUrl);
        if (catRes.Success && catRes.Data is not null)
        {
            _allCatalogMods = catRes.Data.ToList();
            FilterCatalogMods();
        }
        else
        {
            SetError(catRes.Message, catRes.ErrorDetail);
        }

        RefreshInstalledModsList();
        PopulateInstanceEditor(SelectedInstance);
    }

    private void FilterCatalogMods()
    {
        CatalogMods.Clear();
        IEnumerable<ModCatalogItem> items = _allCatalogMods;
        if (!string.IsNullOrWhiteSpace(ModSearchQuery))
        {
            var q = ModSearchQuery.Trim();
            items = items.Where(m =>
                m.Name.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                m.Author.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                m.Description.Contains(q, StringComparison.OrdinalIgnoreCase));
        }

        foreach (var item in items)
            CatalogMods.Add(item);
    }

    private void RefreshInstalledModsList()
    {
        InstalledMods.Clear();
        if (!IsGamePathValid)
            return;

        var res = _modService.GetInstalledMods(GamePath, _allCatalogMods);
        if (!res.Success || res.Data is null)
            return;

        foreach (var mod in res.Data)
            InstalledMods.Add(mod);
    }

    private async Task InstallCatalogModAsync(ModCatalogItem? item)
    {
        if (item is null) return;
        ClearError();
        var progress = CreateProgressReporter();
        try
        {
            var res = await _modService.InstallModAsync(GamePath, item, IsGameRunning, progress);
            if (!res.Success || res.Data is null)
            {
                SetError(res.Message, res.ErrorDetail);
                return;
            }

            if (!string.IsNullOrWhiteSpace(_settings.ActiveInstanceId))
                _instanceService.SyncModIntoInstance(_settings.ActiveInstanceId, res.Data, enabled: true);

            RefreshInstalledModsList();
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
            var res = await _modService.InstallFromZipAsync(GamePath, dialog.FileName, IsGameRunning, progress);
            if (!res.Success || res.Data is null)
            {
                SetError(res.Message, res.ErrorDetail);
                return;
            }

            if (!string.IsNullOrWhiteSpace(_settings.ActiveInstanceId))
                _instanceService.SyncModIntoInstance(_settings.ActiveInstanceId, res.Data, enabled: true);

            RefreshInstalledModsList();
            RefreshInstances();
            NotifyStatus(res.Message);
        }
        finally
        {
            IsProgressVisible = false;
        }
    }

    private async Task UpdateInstalledModAsync(InstalledModView? mod)
    {
        if (mod is null) return;
        if (mod.CatalogEntry is null)
        {
            SetError(CoreStrings.T($"No catalog update info found for '{mod.DisplayName}'.", $"'{mod.DisplayName}' 모드의 카탈로그 업데이트 정보를 찾을 수 없습니다."));
            return;
        }

        ClearError();
        var progress = CreateProgressReporter();
        try
        {
            var res = await _modService.UpdateModAsync(GamePath, mod.CatalogEntry, IsGameRunning, progress);
            if (!res.Success)
            {
                SetError(res.Message, res.ErrorDetail);
                return;
            }

            RefreshInstalledModsList();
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
        var res = _modService.SetModEnabled(GamePath, mod.Id, newState, IsGameRunning);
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
                var res = _modService.DeleteMod(GamePath, mod.Id, IsGameRunning);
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
            Title = CoreStrings.T("Select External ADOFAI Map ZIP File", "외부 얼불춤 맵 ZIP 파일 선택"),
            Filter = CoreStrings.T("ZIP Files (*.zip)|*.zip", "ZIP 파일 (*.zip)|*.zip")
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

    private void PlaySelectedDetailMap()
    {
        if (_detailInstalledMap is not null)
            LaunchMap(_detailInstalledMap);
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

    private void LaunchMap(InstalledMapRecord? map)
    {
        if (map is null) return;
        ClearError();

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

        // Auto-refresh bundled bridge DLL when game is stopped so bridge updates apply without manual reinstall.
        IsBridgeModInstalled = _modService.IsBridgeModInstalled(GamePath);
        if (IsBridgeModInstalled && !IsGameRunning)
        {
            var bridgeDir = Path.Combine(AppContext.BaseDirectory, "Resources", "BridgeMod");
            _ = _modService.InstallBridgeMod(GamePath, bridgeDir, isGameRunning: false);
        }
        else if (IsUmmInstalled && !IsBridgeModInstalled && !IsGameRunning)
        {
            var installChoice = MessageBox.Show(
                Loc.Get("ConfirmBridgeBody"),
                Loc.Get("ConfirmBridgeTitle"),
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);

            if (installChoice == MessageBoxResult.Yes)
                InstallBridgeMod();
        }

        var res = _mapService.LaunchMap(map.Id, GamePath, MapLaunchArgsTemplate, chosenRelativePath, IsBridgeModInstalled);
        if (!res.Success || res.Data is null)
        {
            SetError(res.Message, res.ErrorDetail);
            return;
        }

        try { Clipboard.SetText(res.Data); } catch { }
        NotifyStatus(res.Message);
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

    private void RefreshInstances()
    {
        var previousSelectedId = SelectedInstance?.Id ?? _settings.ActiveInstanceId;
        _allInstances = _instanceService.GetAllInstances().ToList();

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
        EditInstanceLaunchArgs = instance.LaunchArguments;
        EditInstanceNotes = instance.Notes;

        var trackedMods = _modService.LoadMetadata().Mods;
        var entryById = instance.Mods.ToDictionary(m => m.ModId, StringComparer.OrdinalIgnoreCase);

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

        var updated = new InstanceConfig
        {
            Id = SelectedInstance.Id,
            Name = EditInstanceName.Trim(),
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
        NotifyStatus(res.Message);
    }

    private void SwitchToSelectedInstance()
    {
        if (SelectedInstance is null) return;
        ClearError();

        var res = _instanceService.SwitchInstance(SelectedInstance.Id, _settings.ActiveInstanceId, GamePath, IsGameRunning);
        if (!res.Success)
        {
            SetError(res.Message, res.ErrorDetail);
            return;
        }

        _settings.ActiveInstanceId = SelectedInstance.Id;
        _settingsService.Save(_settings);
        RaisePropertyChanged(nameof(ActiveInstanceName));
        RaisePropertyChanged(nameof(ActiveInstanceDisplay));
        RefreshInstalledModsList();
        NotifyStatus(res.Message);
    }

    private void LaunchSelectedInstance()
    {
        if (SelectedInstance is null) return;
        QuickLaunchInstance(SelectedInstance);
    }

    private void QuickLaunchInstance(InstanceConfig? target)
    {
        if (target is null) return;
        ClearError();

        var res = _instanceService.LaunchInstance(target.Id, _settings.ActiveInstanceId, GamePath);
        if (!res.Success)
        {
            SetError(res.Message, res.ErrorDetail);
            return;
        }

        _settings.ActiveInstanceId = target.Id;
        _settingsService.Save(_settings);
        RaisePropertyChanged(nameof(ActiveInstanceName));
        RaisePropertyChanged(nameof(ActiveInstanceDisplay));
        RefreshInstalledModsList();
        NotifyStatus(res.Message);
    }

    private void SaveLauncherSettings()
    {
        ClearError();
        _settings.ModCatalogUrl = ModCatalogUrl.Trim();
        _settings.TufApiBaseUrl = TufApiBaseUrl.Trim();
        _settings.UpdateRepositoryUrl = UpdateRepoUrl.Trim();
        _settings.MapLaunchArgumentsTemplate = MapLaunchArgsTemplate.Trim();
        _settings.IsDarkTheme = IsDarkTheme;
        _settings.Language = SelectedLanguage.Code;
        _settingsService.Save(_settings);
        NotifyStatus(Loc.Get("ToastSettingsSaved"));
    }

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

    private void RefreshLogs()
    {
        LogLines.Clear();
        foreach (var line in _logger.ReadRecentLines(200))
            LogLines.Add(line);
        RefreshRecentActivityLogs();
    }

    private void RefreshRecentActivityLogs()
    {
        RecentActivityLogs.Clear();
        foreach (var raw in LogLines.Reverse().Take(5))
            RecentActivityLogs.Add(ParseLogLine(raw));
    }

    private static ActivityLogItem ParseLogLine(string raw)
    {
        var match = LogLineRegex().Match(raw);
        if (!match.Success)
            return new ActivityLogItem(string.Empty, string.Empty, raw.Trim());

        var time = match.Groups["time"].Value;
        var category = match.Groups["cat"].Value;
        var msg = match.Groups["msg"].Value.Trim();
        return new ActivityLogItem(time, category, msg);
    }

    private static string FormatDifficultyLevel(int level) => level switch
    {
        <= 0 => CoreStrings.T("All", "전체"),
        <= 20 => $"P{level}",
        <= 40 => $"G{level - 20}",
        _ => $"U{level - 40}"
    };

    private void OpenConfirmModal(string title, string message, string confirmButtonText, Action onConfirm)
    {
        ConfirmModalTitle = title;
        ConfirmModalMessage = message;
        ConfirmModalConfirmText = confirmButtonText;
        _pendingConfirmAction = onConfirm;
        IsConfirmModalOpen = true;
    }

    private void AcceptConfirmModal()
    {
        var action = _pendingConfirmAction;
        _pendingConfirmAction = null;
        IsConfirmModalOpen = false;
        action?.Invoke();
    }

    private void CancelConfirmModal()
    {
        _pendingConfirmAction = null;
        IsConfirmModalOpen = false;
    }

    [GeneratedRegex(@"^\[[\d-]+\s+(?<time>\d{2}:\d{2}):\d{2}\.\d+\]\s+\[\w+\]\s+\[(?<cat>[^\]]+)\]\s+(?<msg>.+)$")]
    private static partial Regex LogLineRegex();

    private void OpenLogsFolder()
    {
        Directory.CreateDirectory(_paths.LogsDirectory);
        Process.Start(new ProcessStartInfo
        {
            FileName = _paths.LogsDirectory,
            UseShellExecute = true
        });
    }

    private IProgress<DownloadProgress> CreateProgressReporter()
    {
        IsProgressVisible = true;
        IsProgressIndeterminate = true;
        ProgressPercent = 0;
        ProgressLabel = CoreStrings.T("Preparing...", "작업 준비 중...");

        return new Progress<DownloadProgress>(p =>
        {
            IsProgressVisible = true;
            IsProgressIndeterminate = p.IsIndeterminate;
            ProgressPercent = p.Percentage;
            ProgressLabel = p.IsIndeterminate
                ? $"{p.OperationName} - {p.StatusMessage}"
                : $"{p.OperationName} - {p.StatusMessage} ({p.Percentage:0}%)";
        });
    }

    private void NotifyStatus(string message)
    {
        StatusMessage = message;
        if (!string.IsNullOrWhiteSpace(message))
            StatusToastRequested?.Invoke(message);
    }

    private void ClearError() => ErrorMessage = string.Empty;

    private void SetError(string message, string? detail = null)
    {
        var full = string.IsNullOrWhiteSpace(detail) ? message : $"{message} ({detail})";
        ErrorMessage = full;
        ErrorBannerRequested?.Invoke(full);
    }

    private static void RunOnUi(Action action)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess())
            action();
        else
            dispatcher.BeginInvoke(action);
    }
}
