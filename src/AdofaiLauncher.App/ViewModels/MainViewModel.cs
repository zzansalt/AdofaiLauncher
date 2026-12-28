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
    private string? _installedUmmVersion;
    private string? _latestUmmVersion;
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

    private bool _isModAssetModalOpen;
    private string _modAssetModalTitle = string.Empty;
    private string _modAssetModalSubtitle = string.Empty;
    private string _modAssetModalConfirmText = string.Empty;
    private ModReleaseAsset? _selectedModReleaseAsset;
    private ModCatalogItem? _pendingModAssetItem;
    private bool _pendingModAssetIsUpdate;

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
        ConfirmModAssetModalCommand = new AsyncRelayCommand(ConfirmModAssetModalAsync, () => CanConfirmModAssetModal);
        CancelModAssetModalCommand = new RelayCommand(CancelModAssetModal);
        OpenReleaseNotesModalCommand = new RelayCommand(OpenCurrentReleaseNotesModal);
        CloseReleaseModalCommand = new RelayCommand(() => IsReleaseModalOpen = false);
        ApplyUpdateFromModalCommand = new AsyncRelayCommand(ApplyUpdateFromModalAsync);

        _gameProcessService.RunningStateChanged += running =>
            RunOnUi(() =>
            {
                IsGameRunning = running;
                if (!running && !_initializing)
                {
                    RefreshLoaderStatus();
                    RefreshInstalledModsList();
                }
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
    public ObservableCollection<ModReleaseAsset> ModReleaseAssets { get; } = [];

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
                RaiseUmmUpdateProperties();
            }
        }
    }

    public bool IsUmmInstalled => ModLoaderState == ModLoaderState.Installed;
    public bool IsUmmNotInstalled => ModLoaderState != ModLoaderState.Installed;
    public bool HasUmmUpdate => IsUmmInstalled && VersionComparer.IsNewerVersion(_installedUmmVersion, _latestUmmVersion);
    public bool IsUmmInstalledWithoutUpdate => IsUmmInstalled && !HasUmmUpdate;
    public string UmmUpdateBadgeText => HasUmmUpdate ? Loc.Format("UmmUpdateBadgeFormat", _latestUmmVersion ?? string.Empty) : string.Empty;

    private void RaiseUmmUpdateProperties()
    {
        RaisePropertyChanged(nameof(HasUmmUpdate));
        RaisePropertyChanged(nameof(IsUmmInstalledWithoutUpdate));
        RaisePropertyChanged(nameof(UmmUpdateBadgeText));
    }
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
    public bool HasModDetailUpdate => _detailInstalledMod?.HasUpdate == true;
    public string? ModDetailUpdateVersion => _detailInstalledMod?.AvailableUpdateVersion;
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
    public AsyncRelayCommand ConfirmModAssetModalCommand { get; }
    public RelayCommand CancelModAssetModalCommand { get; }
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

    public bool IsModAssetModalOpen { get => _isModAssetModalOpen; set => SetProperty(ref _isModAssetModalOpen, value); }
    public string ModAssetModalTitle { get => _modAssetModalTitle; set => SetProperty(ref _modAssetModalTitle, value); }
    public string ModAssetModalSubtitle { get => _modAssetModalSubtitle; set => SetProperty(ref _modAssetModalSubtitle, value); }
    public string ModAssetModalConfirmText { get => _modAssetModalConfirmText; set => SetProperty(ref _modAssetModalConfirmText, value); }
    public ModReleaseAsset? SelectedModReleaseAsset
    {
        get => _selectedModReleaseAsset;
        set
        {
            if (SetProperty(ref _selectedModReleaseAsset, value))
            {
                RaisePropertyChanged(nameof(CanConfirmModAssetModal));
                ConfirmModAssetModalCommand.RaiseCanExecuteChanged();
            }
        }
    }
    public bool CanConfirmModAssetModal => SelectedModReleaseAsset is not null;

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
        RaiseUmmUpdateProperties();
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
