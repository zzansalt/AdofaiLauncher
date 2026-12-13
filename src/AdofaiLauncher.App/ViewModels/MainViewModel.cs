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

public sealed class GameVersionItemVm
{
    public string Id { get; init; } = string.Empty;
    public string DisplayName { get; init; } = string.Empty;
    public string BranchName { get; init; } = string.Empty;
    public bool IsDefaultPublic { get; init; }
    public bool IsPrivateBranch { get; init; }
    public bool IsLocalCustom { get; init; }
    public bool CanDelete => !IsDefaultPublic;
    public string InstallPath { get; init; } = string.Empty;
    public string BuildId { get; init; } = string.Empty;
    public string Description { get; init; } = string.Empty;
    public bool HasDescription => !string.IsNullOrWhiteSpace(Description);
    public string MetaLine => string.IsNullOrWhiteSpace(BuildId)
        ? (string.IsNullOrWhiteSpace(Description) ? BranchName : $"{BranchName} · {Description}")
        : (string.IsNullOrWhiteSpace(Description) ? $"{BranchName} · #{BuildId}" : $"{BranchName} · #{BuildId} · {Description}");
    public string BadgeText => IsDefaultPublic
        ? CoreStrings.T("Default Public", "기본 공개")
        : IsPrivateBranch
            ? CoreStrings.T("Private", "비공개")
            : IsLocalCustom
                ? CoreStrings.T("Local", "로컬")
                : CoreStrings.T("Steam", "Steam");
    public string Label => string.IsNullOrWhiteSpace(BuildId)
        ? $"{DisplayName} [{BadgeText}]"
        : $"{DisplayName} [{BadgeText} · #{BuildId}]";
    public string PathSummary => string.IsNullOrWhiteSpace(InstallPath)
        ? CoreStrings.T("Uses configured Steam path", "설정된 기본 Steam 경로 사용")
        : InstallPath;

    public override string ToString() => Label;
}

public sealed partial class MainViewModel : ObservableObject
{
    private const int TufPageSize = 20;
    private const int ModPageSize = 15;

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
    private readonly GameVersionService _gameVersionService;
    private readonly BackupService _backupService;
    private readonly UpdateService _updateService;
    private readonly IGitHubReleaseProvider _releaseProvider;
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
    private bool _showInstallBridgeInErrorBanner;
    private bool _showInstallUmmInErrorBanner;
    private bool _isProgressVisible;
    private int _progressSessionId;
    private bool _isProgressIndeterminate;
    private double _progressPercent;
    private string _progressLabel = string.Empty;

    private string _modSearchQuery = string.Empty;
    private string _installedModSearchQuery = string.Empty;
    private bool _isModCatalogTabSelected = true;
    private SortOptionItem? _selectedModSort;
    private int _modCurrentPage = 1;
    private int _modTotalFilteredCount;
    private ModCatalogItem? _selectedCatalogMod;
    private InstalledModView? _selectedInstalledMod;
    private bool _hasSelectedModDetail;
    private string _modDetailName = string.Empty;
    private string _modDetailVersion = string.Empty;
    private string _modDetailAuthor = string.Empty;
    private string _modDetailSourceName = string.Empty;
    private string? _modDetailImageUrl;
    private string _modDetailDescription = string.Empty;
    private string _modDetailDownloadsDisplay = "-";
    private string _modDetailLikesDisplay = "-";
    private string _modDetailUpdatedDisplay = "-";
    private string _modDetailSourceUrl = string.Empty;
    private string _modDetailProjectUrl = string.Empty;
    private ModCatalogItem? _detailCatalogMod;
    private InstalledModView? _detailInstalledMod;
    private string _tufSearchQuery = string.Empty;
    private double _tufMinDifficultyLevel = 1;
    private double _tufMaxDifficultyLevel = 60;
    private SortOptionItem _selectedTufSort;
    private int _tufCurrentPage = 1;
    private int _tufTotalCount;
    private bool _hasNextTufPage;
    private string _installedMapSearchQuery = string.Empty;
    private bool _favoritesOnly;
    private bool _isLaunchingMap;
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

    private GitHubReleaseNotes? _latestReleaseNotes;
    private bool _isReleaseModalOpen;
    private bool _isReleaseModalUpdateAvailable;
    private string _releaseModalBadgeText = string.Empty;
    private string _releaseModalVersionText = string.Empty;
    private string _releaseModalDateText = string.Empty;
    private string _releaseModalTitle = string.Empty;
    private string _releaseModalHtmlUrl = string.Empty;
    private string _homeReleaseHeaderText = string.Empty;

    private InstanceConfig? _selectedInstance;
    private string _instanceSearchQuery = string.Empty;
    private string _editInstanceName = string.Empty;
    private GameVersionItemVm? _selectedInstanceGameVersion;
    private bool _editInstanceEnableUmm = true;
    private string _editInstanceLaunchArgs = string.Empty;
    private string _editInstanceNotes = string.Empty;

    private bool _isVersionManagerModalOpen;
    private SteamBranchInfo? _selectedSteamBranch;
    private bool _isPrivateSteamBranch;
    private string _privateBranchName = string.Empty;
    private string _privateBetaCode = string.Empty;
    private string _steamUsername = string.Empty;
    private string _steamVersionDisplayName = string.Empty;
    private string _versionsDownloadDirectory = string.Empty;
    private string _localVersionFolderPath = string.Empty;
    private string _localVersionName = string.Empty;
    private bool _localVersionIsPrivate;
    private bool _isDownloadingGameVersion;
    private string _steamCmdConsoleOutput = string.Empty;
    private string _steamCmdInputText = string.Empty;
    private bool _isSteamCmdInputActive;
    private bool _isSteamCmdPasswordMode;
    private Action<string>? _steamCmdInputSink;
    private CancellationTokenSource? _steamCmdCts;

    private string _modCatalogUrl = string.Empty;
    private string _tufApiBaseUrl = string.Empty;
    private string _updateRepoUrl = LauncherSettings.DefaultUpdateRepositoryUrl;
    private string _mapLaunchArgsTemplate = string.Empty;
    private string _updateStatusText = string.Empty;
    private bool _canApplyUpdate;

    private List<ModCatalogItem> _allCatalogMods = [];
    private List<InstalledModView> _allInstalledMods = [];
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
        GameVersionService gameVersionService,
        DevEnvironmentService _,
        BackupService backupService,
        UpdateService updateService,
        IGitHubReleaseProvider releaseProvider,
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
        _gameVersionService = gameVersionService;
        _backupService = backupService;
        _updateService = updateService;
        _releaseProvider = releaseProvider;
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
        PrevModPageCommand = new RelayCommand(() => { if (HasPrevModPage) { ModCurrentPage--; ApplyCatalogFilterAndPaging(resetPage: false); } });
        NextModPageCommand = new RelayCommand(() => { if (HasNextModPage) { ModCurrentPage++; ApplyCatalogFilterAndPaging(resetPage: false); } });
        InstallSelectedDetailModCommand = new AsyncRelayCommand(() => InstallCatalogModAsync(_detailCatalogMod));
        UpdateSelectedDetailModCommand = new AsyncRelayCommand(() => UpdateInstalledModAsync(_detailInstalledMod));
        ToggleSelectedDetailModCommand = new RelayCommand(() => ToggleInstalledMod(_detailInstalledMod));
        DeleteSelectedDetailModCommand = new RelayCommand(() => DeleteInstalledMod(_detailInstalledMod));

        SearchTufMapsCommand = new AsyncRelayCommand(() => FetchTufMapsPageAsync(1));
        PrevTufPageCommand = new AsyncRelayCommand(() => FetchTufMapsPageAsync(Math.Max(1, TufCurrentPage - 1)));
        NextTufPageCommand = new AsyncRelayCommand(() => FetchTufMapsPageAsync(TufCurrentPage + 1));
        InstallTufMapCommand = new AsyncRelayCommand(p => InstallTufMapAsync(p as TufMapItem));
        ImportExternalMapZipCommand = new RelayCommand(ImportExternalMapZip);
        RefreshInstalledMapsCommand = new RelayCommand(RefreshInstalledMaps);
        ToggleMapFavoriteCommand = new RelayCommand(p => ToggleMapFavorite(p as InstalledMapRecord));
        LaunchMapCommand = new AsyncRelayCommand(p => LaunchMapAsync(p as InstalledMapRecord));
        DeleteMapCommand = new RelayCommand(p => DeleteMap(p as InstalledMapRecord));
        OpenUrlCommand = new RelayCommand(p => OpenExternalUrl(p as string));
        InstallSelectedDetailMapCommand = new AsyncRelayCommand(InstallSelectedDetailMapAsync);
        PlaySelectedDetailMapCommand = new AsyncRelayCommand(PlaySelectedDetailMapAsync);
        OpenSelectedMapFolderCommand = new RelayCommand(OpenSelectedMapFolder);

        CreateInstanceCommand = new RelayCommand(CreateTempInstance);
        CloneInstanceCommand = new RelayCommand(CloneSelectedInstance);
        DeleteInstanceCommand = new RelayCommand(DeleteSelectedInstance);
        SaveInstanceConfigCommand = new RelayCommand(SaveSelectedInstanceConfig);
        SwitchInstanceCommand = new RelayCommand(SwitchToSelectedInstance);
        LaunchInstanceCommand = new RelayCommand(LaunchSelectedInstance);
        QuickLaunchInstanceCommand = new RelayCommand(p => QuickLaunchInstance(p as InstanceConfig));
        OpenVersionManagerModalCommand = new RelayCommand(OpenVersionManagerModal);
        CloseVersionManagerModalCommand = new RelayCommand(() => IsVersionManagerModalOpen = false);
        FetchSteamBranchesCommand = new AsyncRelayCommand(FetchSteamBranchesAsync);
        DownloadSteamVersionCommand = new AsyncRelayCommand(DownloadSteamVersionAsync);
        CancelSteamVersionDownloadCommand = new RelayCommand(CancelSteamVersionDownload);
        SendSteamCmdInputCommand = new RelayCommand(SendSteamCmdPlainInput);
        BrowseVersionsDirectoryCommand = new RelayCommand(BrowseVersionsDirectory);
        ResetVersionsDirectoryCommand = new RelayCommand(ResetVersionsDirectory);
        BrowseLocalVersionFolderCommand = new RelayCommand(BrowseLocalVersionFolder);
        RegisterLocalVersionCommand = new RelayCommand(RegisterLocalVersion);
        DeleteGameVersionCommand = new RelayCommand(p => DeleteGameVersion(p as GameVersionItemVm));

        SaveLauncherSettingsCommand = new RelayCommand(SaveLauncherSettings);
        ResetModsCommand = new RelayCommand(ResetMods);
        ResetMapsCommand = new RelayCommand(ResetMaps);
        ResetSettingsCommand = new RelayCommand(ResetSettings);
        ExportBackupCommand = new AsyncRelayCommand(ExportBackupAsync);
        RestoreBackupCommand = new AsyncRelayCommand(RestoreBackupAsync);
        CheckUpdatesCommand = new AsyncRelayCommand(CheckUpdatesAsync);
        ApplyUpdateCommand = new AsyncRelayCommand(ApplyUpdateAsync);
        OpenLogsFolderCommand = new RelayCommand(OpenLogsFolder);
        RefreshLogsCommand = new RelayCommand(RefreshLogs);
        DismissErrorCommand = new RelayCommand(ClearError);
        ConfirmModalAcceptCommand = new RelayCommand(AcceptConfirmModal);
        ConfirmModalCancelCommand = new RelayCommand(CancelConfirmModal);
        OpenReleaseNotesModalCommand = new RelayCommand(OpenCurrentReleaseNotesModal);
        CloseReleaseModalCommand = new RelayCommand(() => IsReleaseModalOpen = false);
        ApplyUpdateFromModalCommand = new AsyncRelayCommand(ApplyUpdateFromModalAsync);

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
    public ObservableCollection<SortOptionItem> ModSortOptions { get; } = [];
    public ObservableCollection<string> ModDetailTags { get; } = [];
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
    public ObservableCollection<string> HomeReleaseSummaryLines { get; } = [];
    public ObservableCollection<ReleaseNoteBlock> ReleaseModalBlocks { get; } = [];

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
            {
                RaisePropertyChanged(nameof(IsGameNotRunning));
                RaisePropertyChanged(nameof(GameStatusDetailText));
            }
        }
    }

    public bool IsGameNotRunning => !IsGameRunning;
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
    public bool ShowInstallBridgeInErrorBanner
    {
        get => _showInstallBridgeInErrorBanner;
        set => SetProperty(ref _showInstallBridgeInErrorBanner, value);
    }
    public bool ShowInstallUmmInErrorBanner
    {
        get => _showInstallUmmInErrorBanner;
        set => SetProperty(ref _showInstallUmmInErrorBanner, value);
    }
    public bool HasErrorBannerAction => ShowInstallBridgeInErrorBanner || ShowInstallUmmInErrorBanner;

    public bool IsProgressVisible
    {
        get => _isProgressVisible;
        set
        {
            if (!value)
                Interlocked.Increment(ref _progressSessionId);
            SetProperty(ref _isProgressVisible, value);
        }
    }
    public bool IsProgressIndeterminate { get => _isProgressIndeterminate; set => SetProperty(ref _isProgressIndeterminate, value); }
    public double ProgressPercent { get => _progressPercent; set => SetProperty(ref _progressPercent, value); }
    public string ProgressLabel { get => _progressLabel; set => SetProperty(ref _progressLabel, value); }

    public string ModSearchQuery
    {
        get => _modSearchQuery;
        set
        {
            if (SetProperty(ref _modSearchQuery, value))
                ApplyCatalogFilterAndPaging(resetPage: true);
        }
    }

    public string InstalledModSearchQuery
    {
        get => _installedModSearchQuery;
        set
        {
            if (SetProperty(ref _installedModSearchQuery, value))
                FilterInstalledMods();
        }
    }

    public bool IsModCatalogTabSelected
    {
        get => _isModCatalogTabSelected;
        set
        {
            if (SetProperty(ref _isModCatalogTabSelected, value))
                RaisePropertyChanged(nameof(IsInstalledModsTabSelected));
        }
    }

    public bool IsInstalledModsTabSelected
    {
        get => !_isModCatalogTabSelected;
        set => IsModCatalogTabSelected = !value;
    }

    public string ModCatalogTabLabel => Loc.Format("TabModCatalogFormat", _allCatalogMods.Count);
    public string InstalledModsTabLabel => Loc.Format("TabInstalledModsFormat", _allInstalledMods.Count);

    public SortOptionItem? SelectedModSort
    {
        get => _selectedModSort;
        set
        {
            if (value is not null)
            {
                if (SetProperty(ref _selectedModSort, value))
                    ApplyCatalogFilterAndPaging(resetPage: true);
            }
            else if (ModSortOptions.Count > 0)
            {
                SetProperty(ref _selectedModSort, ModSortOptions[0]);
            }
        }
    }

    public int ModCurrentPage
    {
        get => _modCurrentPage;
        set
        {
            if (SetProperty(ref _modCurrentPage, value))
            {
                RaisePropertyChanged(nameof(HasPrevModPage));
                RaisePropertyChanged(nameof(HasNextModPage));
                RaisePropertyChanged(nameof(ModPageLabel));
                RaisePropertyChanged(nameof(ShowModPagination));
            }
        }
    }

    public int ModTotalPages => Math.Max(1, (int)Math.Ceiling((double)_modTotalFilteredCount / ModPageSize));
    public bool HasPrevModPage => ModCurrentPage > 1;
    public bool HasNextModPage => ModCurrentPage < ModTotalPages;
    public bool ShowModPagination => _modTotalFilteredCount > ModPageSize;
    public bool HasNoCatalogMods => CatalogMods.Count == 0;
    public bool HasNoInstalledMods => InstalledMods.Count == 0;
    public string ModPageLabel => Loc.Format("PageFormat", ModCurrentPage, ModTotalPages, _modTotalFilteredCount);

    public ModCatalogItem? SelectedCatalogMod
    {
        get => _selectedCatalogMod;
        set
        {
            if (SetProperty(ref _selectedCatalogMod, value) && value is not null)
                ShowModDetail(value, FindInstalledMatch(value));
        }
    }

    public InstalledModView? SelectedInstalledMod
    {
        get => _selectedInstalledMod;
        set
        {
            if (SetProperty(ref _selectedInstalledMod, value) && value is not null)
                ShowModDetail(value.CatalogEntry ?? FindCatalogMatch(value), value);
        }
    }

    public bool HasSelectedModDetail { get => _hasSelectedModDetail; set => SetProperty(ref _hasSelectedModDetail, value); }
    public string ModDetailName { get => _modDetailName; set => SetProperty(ref _modDetailName, value); }
    public string ModDetailVersion { get => _modDetailVersion; set => SetProperty(ref _modDetailVersion, value); }
    public string ModDetailAuthor { get => _modDetailAuthor; set => SetProperty(ref _modDetailAuthor, value); }
    public string ModDetailSourceName { get => _modDetailSourceName; set => SetProperty(ref _modDetailSourceName, value); }
    public string? ModDetailImageUrl
    {
        get => _modDetailImageUrl;
        set
        {
            var normalized = string.IsNullOrWhiteSpace(value) ? null : value;
            if (SetProperty(ref _modDetailImageUrl, normalized))
                RaisePropertyChanged(nameof(HasModDetailImage));
        }
    }
    public bool HasModDetailImage => !string.IsNullOrWhiteSpace(ModDetailImageUrl);
    public string ModDetailDescription { get => _modDetailDescription; set => SetProperty(ref _modDetailDescription, value); }
    public string ModDetailDownloadsDisplay { get => _modDetailDownloadsDisplay; set => SetProperty(ref _modDetailDownloadsDisplay, value); }
    public string ModDetailLikesDisplay { get => _modDetailLikesDisplay; set => SetProperty(ref _modDetailLikesDisplay, value); }
    public string ModDetailUpdatedDisplay { get => _modDetailUpdatedDisplay; set => SetProperty(ref _modDetailUpdatedDisplay, value); }
    public string ModDetailSourceUrl
    {
        get => _modDetailSourceUrl;
        set { if (SetProperty(ref _modDetailSourceUrl, value)) RaisePropertyChanged(nameof(HasModDetailSourceUrl)); }
    }
    public bool HasModDetailSourceUrl => !string.IsNullOrWhiteSpace(ModDetailSourceUrl) && ModDetailSourceUrl.StartsWith("http", StringComparison.OrdinalIgnoreCase);
    public string ModDetailProjectUrl
    {
        get => _modDetailProjectUrl;
        set { if (SetProperty(ref _modDetailProjectUrl, value)) RaisePropertyChanged(nameof(HasModDetailProjectUrl)); }
    }
    public bool HasModDetailProjectUrl => !string.IsNullOrWhiteSpace(ModDetailProjectUrl) && ModDetailProjectUrl.StartsWith("http", StringComparison.OrdinalIgnoreCase);
    public bool HasModDetailTags => ModDetailTags.Count > 0;
    public bool ModDetailCanInstall => _detailCatalogMod is not null && _detailInstalledMod is null;
    public bool ModDetailIsInstalled => _detailInstalledMod is not null;
    public bool ModDetailCanUpdate => _detailInstalledMod?.CatalogEntry is not null;
    public string ModDetailToggleLabel => _detailInstalledMod?.IsEnabled == true ? Loc.Get("ModActiveLabel") : Loc.Get("ModDisabledLabel");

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

    public string ActiveInstanceName
    {
        get
        {
            var active = _allInstances.FirstOrDefault(i => i.Id.Equals(_settings.ActiveInstanceId, StringComparison.OrdinalIgnoreCase));
            if (active is null)
                return CoreStrings.T("None", "선택 없음");

            return string.IsNullOrWhiteSpace(active.GameVersionDisplay)
                ? active.Name
                : $"{active.Name} · {active.GameVersionDisplay}";
        }
    }

    public string EditInstanceName { get => _editInstanceName; set => SetProperty(ref _editInstanceName, value); }
    public GameVersionItemVm? SelectedInstanceGameVersion
    {
        get => _selectedInstanceGameVersion;
        set => SetProperty(ref _selectedInstanceGameVersion, value);
    }
    public bool EditInstanceEnableUmm { get => _editInstanceEnableUmm; set => SetProperty(ref _editInstanceEnableUmm, value); }
    public string EditInstanceLaunchArgs { get => _editInstanceLaunchArgs; set => SetProperty(ref _editInstanceLaunchArgs, value); }
    public string EditInstanceNotes { get => _editInstanceNotes; set => SetProperty(ref _editInstanceNotes, value); }

    public ObservableCollection<GameVersionItemVm> AvailableGameVersions { get; } = [];
    public ObservableCollection<SteamBranchInfo> SteamBranchOptions { get; } = [];

    public bool IsVersionManagerModalOpen { get => _isVersionManagerModalOpen; set => SetProperty(ref _isVersionManagerModalOpen, value); }
    public SteamBranchInfo? SelectedSteamBranch
    {
        get => _selectedSteamBranch;
        set => SetProperty(ref _selectedSteamBranch, value);
    }
    public bool IsPrivateSteamBranch
    {
        get => _isPrivateSteamBranch;
        set
        {
            if (SetProperty(ref _isPrivateSteamBranch, value))
                RaisePropertyChanged(nameof(IsPublicSteamBranch));
        }
    }
    public bool IsPublicSteamBranch => !IsPrivateSteamBranch;
    public string PrivateBranchName { get => _privateBranchName; set => SetProperty(ref _privateBranchName, value); }
    public string PrivateBetaCode { get => _privateBetaCode; set => SetProperty(ref _privateBetaCode, value); }
    public string SteamUsername { get => _steamUsername; set => SetProperty(ref _steamUsername, value); }
    public string SteamVersionDisplayName { get => _steamVersionDisplayName; set => SetProperty(ref _steamVersionDisplayName, value); }
    public string VersionsDownloadDirectory
    {
        get => _versionsDownloadDirectory;
        set => SetProperty(ref _versionsDownloadDirectory, value);
    }
    public string LocalVersionFolderPath { get => _localVersionFolderPath; set => SetProperty(ref _localVersionFolderPath, value); }
    public string LocalVersionName { get => _localVersionName; set => SetProperty(ref _localVersionName, value); }
    public bool LocalVersionIsPrivate { get => _localVersionIsPrivate; set => SetProperty(ref _localVersionIsPrivate, value); }
    public bool IsDownloadingGameVersion
    {
        get => _isDownloadingGameVersion;
        set
        {
            if (SetProperty(ref _isDownloadingGameVersion, value))
            {
                RaisePropertyChanged(nameof(CanDownloadGameVersion));
                RaisePropertyChanged(nameof(ShowSteamCmdConsole));
            }
        }
    }
    public bool CanDownloadGameVersion => !IsDownloadingGameVersion;
    public string SteamCmdConsoleOutput
    {
        get => _steamCmdConsoleOutput;
        set
        {
            if (SetProperty(ref _steamCmdConsoleOutput, value))
                RaisePropertyChanged(nameof(ShowSteamCmdConsole));
        }
    }
    public bool ShowSteamCmdConsole => IsDownloadingGameVersion || !string.IsNullOrWhiteSpace(SteamCmdConsoleOutput);
    public string SteamCmdInputText { get => _steamCmdInputText; set => SetProperty(ref _steamCmdInputText, value); }
    public bool IsSteamCmdInputActive { get => _isSteamCmdInputActive; set => SetProperty(ref _isSteamCmdInputActive, value); }
    public bool IsSteamCmdPasswordMode
    {
        get => _isSteamCmdPasswordMode;
        set
        {
            if (SetProperty(ref _isSteamCmdPasswordMode, value))
                RaisePropertyChanged(nameof(IsSteamCmdPlainMode));
        }
    }
    public bool IsSteamCmdPlainMode => !IsSteamCmdPasswordMode;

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
    public RelayCommand PrevModPageCommand { get; }
    public RelayCommand NextModPageCommand { get; }
    public AsyncRelayCommand InstallSelectedDetailModCommand { get; }
    public AsyncRelayCommand UpdateSelectedDetailModCommand { get; }
    public RelayCommand ToggleSelectedDetailModCommand { get; }
    public RelayCommand DeleteSelectedDetailModCommand { get; }

    public AsyncRelayCommand SearchTufMapsCommand { get; }
    public AsyncRelayCommand PrevTufPageCommand { get; }
    public AsyncRelayCommand NextTufPageCommand { get; }
    public AsyncRelayCommand InstallTufMapCommand { get; }
    public RelayCommand ImportExternalMapZipCommand { get; }
    public RelayCommand RefreshInstalledMapsCommand { get; }
    public RelayCommand ToggleMapFavoriteCommand { get; }
    public AsyncRelayCommand LaunchMapCommand { get; }
    public RelayCommand DeleteMapCommand { get; }
    public RelayCommand OpenUrlCommand { get; }
    public AsyncRelayCommand InstallSelectedDetailMapCommand { get; }
    public AsyncRelayCommand PlaySelectedDetailMapCommand { get; }
    public RelayCommand OpenSelectedMapFolderCommand { get; }

    public bool IsLaunchingMap
    {
        get => _isLaunchingMap;
        set
        {
            if (SetProperty(ref _isLaunchingMap, value))
            {
                RaisePropertyChanged(nameof(CanLaunchMap));
                RaisePropertyChanged(nameof(PlayMapButtonText));
            }
        }
    }

    public bool CanLaunchMap => !IsLaunchingMap;
    public string PlayMapButtonText => IsLaunchingMap ? Loc.Get("BtnOpeningMap") : Loc.Get("BtnPlay");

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
    public RelayCommand OpenVersionManagerModalCommand { get; }
    public RelayCommand CloseVersionManagerModalCommand { get; }
    public AsyncRelayCommand FetchSteamBranchesCommand { get; }
    public AsyncRelayCommand DownloadSteamVersionCommand { get; }
    public RelayCommand CancelSteamVersionDownloadCommand { get; }
    public RelayCommand SendSteamCmdInputCommand { get; }
    public RelayCommand BrowseVersionsDirectoryCommand { get; }
    public RelayCommand ResetVersionsDirectoryCommand { get; }
    public RelayCommand BrowseLocalVersionFolderCommand { get; }
    public RelayCommand RegisterLocalVersionCommand { get; }
    public RelayCommand DeleteGameVersionCommand { get; }

    public RelayCommand SaveLauncherSettingsCommand { get; }
    public RelayCommand ResetModsCommand { get; }
    public RelayCommand ResetMapsCommand { get; }
    public RelayCommand ResetSettingsCommand { get; }
    public AsyncRelayCommand ExportBackupCommand { get; }
    public AsyncRelayCommand RestoreBackupCommand { get; }
    public AsyncRelayCommand CheckUpdatesCommand { get; }
    public AsyncRelayCommand ApplyUpdateCommand { get; }
    public RelayCommand OpenLogsFolderCommand { get; }
    public RelayCommand RefreshLogsCommand { get; }
    public RelayCommand DismissErrorCommand { get; }
    public RelayCommand ConfirmModalAcceptCommand { get; }
    public RelayCommand ConfirmModalCancelCommand { get; }
    public RelayCommand OpenReleaseNotesModalCommand { get; }
    public RelayCommand CloseReleaseModalCommand { get; }
    public AsyncRelayCommand ApplyUpdateFromModalCommand { get; }

    public bool IsReleaseModalOpen { get => _isReleaseModalOpen; set => SetProperty(ref _isReleaseModalOpen, value); }
    public bool IsReleaseModalUpdateAvailable
    {
        get => _isReleaseModalUpdateAvailable;
        set
        {
            if (SetProperty(ref _isReleaseModalUpdateAvailable, value))
                RaisePropertyChanged(nameof(ReleaseModalCloseButtonText));
        }
    }
    public string ReleaseModalBadgeText { get => _releaseModalBadgeText; set => SetProperty(ref _releaseModalBadgeText, value); }
    public string ReleaseModalVersionText { get => _releaseModalVersionText; set => SetProperty(ref _releaseModalVersionText, value); }
    public string ReleaseModalDateText { get => _releaseModalDateText; set => SetProperty(ref _releaseModalDateText, value); }
    public string ReleaseModalTitle { get => _releaseModalTitle; set => SetProperty(ref _releaseModalTitle, value); }
    public string ReleaseModalHtmlUrl
    {
        get => _releaseModalHtmlUrl;
        set { if (SetProperty(ref _releaseModalHtmlUrl, value)) RaisePropertyChanged(nameof(HasReleaseModalHtmlUrl)); }
    }
    public bool HasReleaseModalHtmlUrl => !string.IsNullOrWhiteSpace(ReleaseModalHtmlUrl);
    public bool HasReleaseModalBlocks => ReleaseModalBlocks.Count > 0;
    public bool HasNoReleaseModalBlocks => ReleaseModalBlocks.Count == 0;
    public string ReleaseModalCloseButtonText => IsReleaseModalUpdateAvailable ? Loc.Get("BtnLater") : Loc.Get("BtnClose");

    public string HomeReleaseHeaderText { get => _homeReleaseHeaderText; set => SetProperty(ref _homeReleaseHeaderText, value); }
    public bool HasHomeReleaseSummary => HomeReleaseSummaryLines.Count > 0 || _latestReleaseNotes is not null;

    public bool IsConfirmModalOpen { get => _isConfirmModalOpen; set => SetProperty(ref _isConfirmModalOpen, value); }
    public string ConfirmModalTitle { get => _confirmModalTitle; set => SetProperty(ref _confirmModalTitle, value); }
    public string ConfirmModalMessage { get => _confirmModalMessage; set => SetProperty(ref _confirmModalMessage, value); }
    public string ConfirmModalConfirmText { get => _confirmModalConfirmText; set => SetProperty(ref _confirmModalConfirmText, value); }

    private void InitializeState()
    {
        var settingsExisted = File.Exists(_paths.SettingsFile);
        var justUpdated = settingsExisted &&
                          !string.Equals(_settings.LastSeenAppVersion, AppVersion, StringComparison.OrdinalIgnoreCase);

        LoadFromSettings(_settings);

        if (!string.Equals(_settings.LastSeenAppVersion, AppVersion, StringComparison.OrdinalIgnoreCase))
        {
            _settings.LastSeenAppVersion = AppVersion;
            _settingsService.Save(_settings);
        }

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
        RefreshGameVersions();
        RefreshLoaderStatus();
        RefreshInstalledMaps();
        RefreshInstances();
        RefreshLogs();
        UpdateStatusText = CurrentVersionDisplay;
        _initializing = false;

        _ = RefreshModsAndCatalogAsync();
        _ = CheckUpdatesAndReleaseNotesOnStartupAsync(justUpdated);
    }

    private void RebuildSortOptions()
    {
        var currentVal = _selectedTufSort?.Value ?? "LIKES_DESC";
        SortOptions.Clear();
        SortOptions.Add(new SortOptionItem("LIKES_DESC", Loc.Get("SortLikes")));
        SortOptions.Add(new SortOptionItem("DOWNLOADS_DESC", Loc.Get("SortDownloads")));
        SortOptions.Add(new SortOptionItem("RECENT_DESC", Loc.Get("SortNewest")));
        SortOptions.Add(new SortOptionItem("CLEARS_DESC", Loc.Get("SortClears")));
        SortOptions.Add(new SortOptionItem("DIFF_DESC", Loc.Get("SortDiffDesc")));
        SortOptions.Add(new SortOptionItem("DIFF_ASC", Loc.Get("SortDiffAsc")));
        SelectedTufSort = SortOptions.FirstOrDefault(s => s.Value == currentVal) ?? SortOptions[0];

        var currentModSort = _selectedModSort?.Value ?? "DOWNLOADS_DESC";
        ModSortOptions.Clear();
        ModSortOptions.Add(new SortOptionItem("DOWNLOADS_DESC", Loc.Get("ModSortDownloads")));
        ModSortOptions.Add(new SortOptionItem("LIKES_DESC", Loc.Get("ModSortLikes")));
        ModSortOptions.Add(new SortOptionItem("NEWEST_DESC", Loc.Get("ModSortNewest")));
        ModSortOptions.Add(new SortOptionItem("NAME_ASC", Loc.Get("ModSortName")));
        SelectedModSort = ModSortOptions.FirstOrDefault(s => s.Value == currentModSort) ?? ModSortOptions[0];
    }

    private void RefreshLocalizedBindings()
    {
        RebuildSortOptions();
        ValidateCurrentGamePath();
        RefreshGameVersions();
        RefreshInstances();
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
        RaisePropertyChanged(nameof(ModCatalogTabLabel));
        RaisePropertyChanged(nameof(InstalledModsTabLabel));
        RaisePropertyChanged(nameof(ModPageLabel));
        RaisePropertyChanged(nameof(ModDetailToggleLabel));
        RaisePropertyChanged(nameof(PlayMapButtonText));
        RaisePropertyChanged(nameof(ReleaseModalCloseButtonText));
        RefreshHomeReleaseHeader();
        if (!CanApplyUpdate)
            UpdateStatusText = CurrentVersionDisplay;
    }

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

    private void LoadFromSettings(LauncherSettings settings)
    {
        GamePath = settings.GamePath;
        ModCatalogUrl = settings.ModCatalogUrl;
        TufApiBaseUrl = settings.TufApiBaseUrl;
        UpdateRepoUrl = settings.UpdateRepositoryUrl;
        MapLaunchArgsTemplate = settings.MapLaunchArgumentsTemplate;
        VersionsDownloadDirectory = _gameVersionService.ResolveVersionsRootDirectory(settings.VersionsDirectory);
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

    private string GetActiveGamePath()
    {
        if (string.IsNullOrWhiteSpace(_settings.ActiveInstanceId))
            return GamePath;

        var active = _instanceService.LoadInstanceConfig(_settings.ActiveInstanceId);
        var resolved = _gameVersionService.ResolveInstanceGamePath(active, GamePath);
        return resolved.Success && !string.IsNullOrWhiteSpace(resolved.Data) ? resolved.Data : GamePath;
    }

    private void LaunchGame()
    {
        ClearError();
        if (!string.IsNullOrWhiteSpace(_settings.ActiveInstanceId))
        {
            var active = _instanceService.LoadInstanceConfig(_settings.ActiveInstanceId);
            var resolved = _gameVersionService.ResolveInstanceGamePath(active, GamePath);
            if (!resolved.Success || string.IsNullOrWhiteSpace(resolved.Data))
            {
                SetError(resolved.Message, resolved.ErrorDetail);
                return;
            }

            var res = _instanceService.LaunchInstance(_settings.ActiveInstanceId, _settings.ActiveInstanceId, resolved.Data, resolved.Data);
            if (!res.Success) SetError(res.Message, res.ErrorDetail);
            else NotifyStatus(res.Message);
            return;
        }

        var fallbackRes = _gameProcessService.LaunchGame(GamePath);
        if (!fallbackRes.Success) SetError(fallbackRes.Message, fallbackRes.ErrorDetail);
        else NotifyStatus(fallbackRes.Message);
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
        var activePath = GetActiveGamePath();
        var status = _modLoaderService.GetStatus(activePath);
        ModLoaderState = status.State;
        ModLoaderStatusText = status.Message;
        IsBridgeModInstalled = _modService.IsBridgeModInstalled(activePath);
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
        RaisePropertyChanged(nameof(ModDetailToggleLabel));
        RaisePropertyChanged(nameof(PlayMapButtonText));
    }

    private async Task InstallCatalogModAsync(ModCatalogItem? item)
    {
        if (item is null) return;
        ClearError();
        var progress = CreateProgressReporter();
        try
        {
            var res = await _modService.InstallModAsync(GetActiveGamePath(), item, IsGameRunning, progress);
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
            var res = await _modService.UpdateModAsync(GetActiveGamePath(), mod.CatalogEntry, IsGameRunning, progress);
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
        var versionNames = AvailableGameVersions.ToDictionary(v => v.Id, v => v.DisplayName, StringComparer.OrdinalIgnoreCase);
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
        if (string.Equals(_settings.ActiveInstanceId, updated.Id, StringComparison.OrdinalIgnoreCase))
        {
            if (!IsGameRunning)
                _ = _modLoaderService.ApplyInstanceUmmState(GetActiveGamePath(), updated.EnableUmm, isGameRunning: false);
            RefreshLoaderStatus();
            RefreshInstalledModsList();
        }
        NotifyStatus(res.Message);
    }

    private void SwitchToSelectedInstance()
    {
        if (SelectedInstance is null) return;
        ClearError();

        var resolvedTarget = _gameVersionService.ResolveInstanceGamePath(SelectedInstance, GamePath);
        if (!resolvedTarget.Success || string.IsNullOrWhiteSpace(resolvedTarget.Data))
        {
            SetError(resolvedTarget.Message, resolvedTarget.ErrorDetail);
            return;
        }

        var currentActivePath = GetActiveGamePath();
        var res = _instanceService.SwitchInstance(SelectedInstance.Id, _settings.ActiveInstanceId, resolvedTarget.Data, IsGameRunning, currentActivePath);
        if (!res.Success)
        {
            SetError(res.Message, res.ErrorDetail);
            return;
        }

        _settings.ActiveInstanceId = SelectedInstance.Id;
        _settingsService.Save(_settings);
        RaisePropertyChanged(nameof(ActiveInstanceName));
        RaisePropertyChanged(nameof(ActiveInstanceDisplay));
        RefreshLoaderStatus();
        RefreshInstalledModsList();
        var switchNotice = SelectedInstance.EnableUmm && SelectedInstance.Mods.Count > 0 && !IsUmmInstalled
            ? CoreStrings.T($"{res.Message} (Install UMM in Mods tab to load mods on this version.)", $"{res.Message} (이 버전에 모드를 적용하려면 모드 관리 탭에서 UMM을 설치해 주세요.)")
            : res.Message;
        NotifyStatus(switchNotice);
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

        var resolvedTarget = _gameVersionService.ResolveInstanceGamePath(target, GamePath);
        if (!resolvedTarget.Success || string.IsNullOrWhiteSpace(resolvedTarget.Data))
        {
            SetError(resolvedTarget.Message, resolvedTarget.ErrorDetail);
            return;
        }

        var currentActivePath = GetActiveGamePath();
        var res = _instanceService.LaunchInstance(target.Id, _settings.ActiveInstanceId, resolvedTarget.Data, currentActivePath);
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

    private void ResetMods()
    {
        OpenConfirmModal(
            Loc.Get("ConfirmResetModsTitle"),
            Loc.Get("ConfirmResetModsBody"),
            Loc.Get("BtnReset"),
            () =>
            {
                ClearError();
                var res = _modService.ResetAllMods(GetActiveGamePath(), IsGameRunning);
                if (!res.Success)
                {
                    SetError(res.Message, res.ErrorDetail);
                    return;
                }

                _instanceService.ClearAllInstanceMods();
                if (_detailInstalledMod is not null)
                {
                    _detailInstalledMod = null;
                    if (_detailCatalogMod is null)
                        HasSelectedModDetail = false;
                }

                RefreshLoaderStatus();
                RefreshInstalledModsList();
                RefreshInstances();
                NotifyStatus(res.Message);
            });
    }

    private void ResetMaps()
    {
        OpenConfirmModal(
            Loc.Get("ConfirmResetMapsTitle"),
            Loc.Get("ConfirmResetMapsBody"),
            Loc.Get("BtnReset"),
            () =>
            {
                ClearError();
                var res = _mapService.ResetAllMaps();
                if (!res.Success)
                {
                    SetError(res.Message, res.ErrorDetail);
                    return;
                }

                if (_detailInstalledMap is not null)
                {
                    _detailInstalledMap = null;
                    HasSelectedMapDetail = false;
                }

                RefreshInstalledMaps();
                NotifyStatus(res.Message);
            });
    }

    private void ResetSettings()
    {
        OpenConfirmModal(
            Loc.Get("ConfirmResetSettingsTitle"),
            Loc.Get("ConfirmResetSettingsBody"),
            Loc.Get("BtnReset"),
            () =>
            {
                ClearError();
                var preservedActiveInstance = _settings.ActiveInstanceId;
                _settings = _settingsService.Reset(preserveLastSeenAppVersion: AppVersion);
                _settings.ActiveInstanceId = preservedActiveInstance;

                var detected = _gamePathService.AutoDetectGamePath();
                if (detected.IsValid)
                    _settings.GamePath = detected.NormalizedPath;

                _settingsService.Save(_settings);

                _initializing = true;
                LoadFromSettings(_settings);
                _applyTheme(_settings.IsDarkTheme);
                _applyLanguage(_settings.Language);
                _initializing = false;

                RefreshLocalizedBindings();
                ValidateCurrentGamePath();
                RefreshLoaderStatus();
                RefreshInstalledModsList();
                RefreshInstances();
                NotifyStatus(Loc.Get("ToastSettingsReset"));
            });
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

    public void DismissProgress() => IsProgressVisible = false;

    private IProgress<DownloadProgress> CreateProgressReporter()
    {
        var session = Interlocked.Increment(ref _progressSessionId);
        IsProgressVisible = true;
        IsProgressIndeterminate = true;
        ProgressPercent = 0;
        ProgressLabel = CoreStrings.T("Preparing...", "작업 준비 중...");

        return new Progress<DownloadProgress>(p =>
        {
            if (Volatile.Read(ref _progressSessionId) != session || p.IsError)
                return;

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

    private void ClearError()
    {
        ErrorMessage = string.Empty;
        ShowInstallBridgeInErrorBanner = false;
        ShowInstallUmmInErrorBanner = false;
    }

    private void SetError(string message, string? detail = null, bool showInstallBridgeAction = false, bool showInstallUmmAction = false)
    {
        var full = string.IsNullOrWhiteSpace(detail) ? message : $"{message} ({detail})";
        ShowInstallUmmInErrorBanner = showInstallUmmAction && !IsUmmInstalled;
        ShowInstallBridgeInErrorBanner = !ShowInstallUmmInErrorBanner && showInstallBridgeAction && !IsBridgeModInstalled;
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
