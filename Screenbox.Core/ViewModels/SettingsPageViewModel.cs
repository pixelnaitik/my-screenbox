using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using CommunityToolkit.WinUI;
using Microsoft.Extensions.Logging;
using Screenbox.Core.Contexts;
using Screenbox.Core.Coordinators;
using Screenbox.Core.Enums;
using Screenbox.Core.Helpers;
using Screenbox.Core.Messages;
using Screenbox.Core.Models;
using Screenbox.Core.Services;
using Windows.Devices.Enumeration;
using Windows.Storage;
using Windows.System;
using Windows.UI.Xaml;

namespace Screenbox.Core.ViewModels;

public sealed partial class SettingsPageViewModel : ObservableRecipient
{
    public PlayerSettingsContext PlayerSettings { get; }
    public LibrarySettingsContext LibrarySettings { get; }
    public PlaybackSettingsContext PlaybackSettings { get; }
    public GeneralSettingsContext GeneralSettings { get; }

    [ObservableProperty] public partial string Language { get; set; }
    [ObservableProperty] public partial bool ShowRecent { get; set; }
    [ObservableProperty] public partial bool SearchRemovableStorage { get; set; }
    [ObservableProperty] public partial bool AdvancedMode { get; set; }
    [ObservableProperty] public partial int VideoUpscaling { get; set; }
    [ObservableProperty] public partial string GlobalArguments { get; set; } = string.Empty;
    [ObservableProperty] public partial bool IsRelaunchRequired { get; set; }
    [ObservableProperty] public partial StorageFolder? FrameCaptureFolder { get; set; }

    [ObservableProperty] public partial IReadOnlyList<StorageFolder> MusicLocations { get; set; } = [];

    [ObservableProperty] public partial IReadOnlyList<StorageFolder> VideoLocations { get; set; } = [];

    [ObservableProperty] public partial IReadOnlyList<StorageFolder> RemovableStorageFolders { get; set; } = [];

    [ObservableProperty] public partial PlaybackSpeedPresetError SpeedPresetError { get; set; }

    [ObservableProperty] public partial string PlaybackSpeedSummary { get; set; } = string.Empty;

    public ObservableCollection<PlaybackSpeedPresetItem> PlaybackSpeedPresets { get; } = new();

    public IReadOnlyList<PlayerAutoResizeOption> PlayerAutoResizeOptions { get; } = Enum.GetValues<PlayerAutoResizeOption>();

    public IReadOnlyList<int> VolumeBoostOptions { get; } = _volumeOptions;

    public IReadOnlyList<int> PlayerSeekStepOptions { get; } = new[] { 5, 10, 15, 20, 30 };

    public IReadOnlyList<int> PlayerControlsHideDelayOptions { get; } = new[] { 1, 2, 3, 4, 5 };

    public IReadOnlyList<PlaybackActionKind> GestureOptions { get; } = Enum.GetValues<PlaybackActionKind>();

    private static readonly int[] _volumeOptions = [100, 125, 150, 200];

    private readonly IFilesService _filesService;
    private readonly LibraryContext _libraryContext;
    private readonly ILibraryCoordinator _libraryCoordinator;
    private readonly IRecentMediaCoordinator _recentMediaCoordinator;
    private readonly DispatcherQueue _dispatcherQueue;
    private readonly DispatcherQueueTimer _storageDeviceRefreshTimer;
    private readonly DeviceWatcher? _portableStorageDeviceWatcher;
    private readonly IPlaybackProgressTracker _playbackProgressTracker;
    private readonly ILogger<SettingsPageViewModel> _logger;
    private static InitialValues? _initialValues;
    private StorageLibrary? _videosLibrary;
    private StorageLibrary? _musicLibrary;

    private record InitialValues(string GlobalArguments, bool AdvancedMode, int VideoUpscaling, string Language)
    {
        public string GlobalArguments { get; } = GlobalArguments;
        public bool AdvancedMode { get; } = AdvancedMode;
        public int VideoUpscaling { get; } = VideoUpscaling;
        public string Language { get; } = Language;
    }

    public SettingsPageViewModel(
        PlayerSettingsContext playerSettings,
        LibrarySettingsContext librarySettings,
        PlaybackSettingsContext playbackSettings,
        GeneralSettingsContext generalSettings,
        IFilesService filesService,
        LibraryContext libraryContext,
        ILibraryCoordinator libraryCoordinator,
        IRecentMediaCoordinator recentMediaCoordinator,
        IPlaybackProgressTracker playbackProgressTracker,
        ILogger<SettingsPageViewModel> logger)
    {
        PlayerSettings = playerSettings;
        LibrarySettings = librarySettings;
        PlaybackSettings = playbackSettings;
        GeneralSettings = generalSettings;
        _filesService = filesService;
        _libraryContext = libraryContext;
        _libraryCoordinator = libraryCoordinator;
        _recentMediaCoordinator = recentMediaCoordinator;
        _playbackProgressTracker = playbackProgressTracker;
        _logger = logger;
        _dispatcherQueue = DispatcherQueue.GetForCurrentThread();
        _storageDeviceRefreshTimer = _dispatcherQueue.CreateTimer();

        if (SystemInformation.IsXbox)
        {
            _portableStorageDeviceWatcher = DeviceInformation.CreateWatcher(DeviceClass.PortableStorageDevice);
            _portableStorageDeviceWatcher.Updated += OnPortableStorageDeviceChanged;
            _portableStorageDeviceWatcher.Removed += OnPortableStorageDeviceChanged;
            _portableStorageDeviceWatcher.Start();
        }

        // Load values
        Language = GeneralSettings.Language;
        ShowRecent = GeneralSettings.ShowRecent;
        SearchRemovableStorage = LibrarySettings.SearchRemovableStorage;
        AdvancedMode = PlayerSettings.AdvancedMode;
        VideoUpscaling = (int)PlayerSettings.VideoUpscale;
        GlobalArguments = PlayerSettings.GlobalArguments;
        LoadPlaybackSpeedPresets();

        // Setting initial values for relaunch check
        _initialValues ??= new InitialValues(GlobalArguments, AdvancedMode, VideoUpscaling, Language);
        CheckForRelaunch();
    }

    partial void OnLanguageChanged(string value)
    {
        GeneralSettings.Language = value;
        CheckForRelaunch();
    }

    partial void OnShowRecentChanged(bool value)
    {
        GeneralSettings.ShowRecent = value;
    }

    partial void OnSearchRemovableStorageChanged(bool value)
    {
        LibrarySettings.SearchRemovableStorage = value;
        if (SystemInformation.IsXbox && RemovableStorageFolders.Count > 0)
        {
            _dispatcherQueue.TryEnqueue(async () => await RefreshLibrariesAsync());
        }
    }

    partial void OnAdvancedModeChanged(bool value)
    {
        PlayerSettings.AdvancedMode = value;
        CheckForRelaunch();
    }

    partial void OnVideoUpscalingChanged(int value)
    {
        PlayerSettings.VideoUpscale = (VideoUpscaleOption)value;
        CheckForRelaunch();
    }

    partial void OnGlobalArgumentsChanged(string value)
    {
        string sanitized = VlcArgumentHelper.SanitizeArguments(value);
        if (sanitized != value)
        {
            GlobalArguments = sanitized;
            return;
        }

        PlayerSettings.GlobalArguments = sanitized;
        CheckForRelaunch();
    }

    [RelayCommand]
    private async Task RefreshLibrariesAsync()
    {
        await Task.WhenAll(RefreshMusicLibrary(), RefreshVideosLibrary());
    }

    [RelayCommand]
    private async Task AddVideosFolderAsync()
    {
        if (_videosLibrary == null) return;
        await _videosLibrary.RequestAddFolderAsync();
    }

    [RelayCommand]
    private async Task RemoveVideosFolderAsync(StorageFolder folder)
    {
        if (_videosLibrary == null) return;
        try
        {
            await _videosLibrary.RequestRemoveFolderAsync(folder);
        }
        catch (Exception)
        {
            // System.Exception: The remote procedure call was cancelled.
            // pass
        }
    }

    [RelayCommand]
    private async Task AddMusicFolderAsync()
    {
        if (_musicLibrary == null) return;
        await _musicLibrary.RequestAddFolderAsync();
    }

    [RelayCommand]
    private async Task RemoveMusicFolderAsync(StorageFolder folder)
    {
        if (_musicLibrary == null) return;
        try
        {
            await _musicLibrary.RequestRemoveFolderAsync(folder);
        }
        catch (Exception)
        {
            // System.Exception: The remote procedure call was cancelled.
            // pass
        }
    }

    [RelayCommand]
    private async Task ChangeFrameCaptureLocationAsync()
    {
        StorageFolder? folder = await _filesService.PickFolderAsync();
        if (folder is null) return;

        PlayerSettings.FrameCaptureFolderToken =
            _filesService.SetFrameCaptureFolder(folder, PlayerSettings.FrameCaptureFolderToken);
        FrameCaptureFolder = folder;
    }

    [RelayCommand]
    private async Task OpenFrameCaptureFolderAsync()
    {
        try
        {
            await LoadFrameCaptureFolderAsync();
            if (FrameCaptureFolder is not null)
            {
                await _filesService.OpenFolderAsync(FrameCaptureFolder);
            }
        }
        catch (Exception e)
        {
            _logger.LogError(e, "Failed to open the frame capture folder.");
        }
    }

    [RelayCommand]
    private async Task ClearRecentHistory()
    {
        await _recentMediaCoordinator.ClearAsync();
    }

    [RelayCommand]
    private async Task ClearPlaybackPositionHistoryAsync()
    {
        try
        {
            _playbackProgressTracker.ClearAll();
            await _playbackProgressTracker.SaveToDiskAsync();
        }
        catch (Exception)
        {
            // pass
        }
    }

    /// <summary>
    /// Validates and adds a new playback speed preset, preserving existing order.
    /// </summary>
    /// <returns><see langword="true"/> if the preset was added; otherwise, <see langword="false"/>.</returns>
    public bool AddPlaybackSpeedPreset(double value)
    {
        if (!PlaybackSpeedHelper.IsValid(value))
        {
            SpeedPresetError = PlaybackSpeedPresetError.InvalidRange;
            return false;
        }

        double normalized = Math.Round(value, 2, MidpointRounding.AwayFromZero);
        if (!PlaybackSpeedHelper.IsValid(normalized))
        {
            SpeedPresetError = PlaybackSpeedPresetError.InvalidRange;
            return false;
        }

        if (PlaybackSpeedPresets.Any(item => PlaybackSpeedHelper.AreClose(item.Value, normalized)))
        {
            SpeedPresetError = PlaybackSpeedPresetError.Duplicate;
            return false;
        }

        PlaybackSpeedPresets.Add(new PlaybackSpeedPresetItem(normalized));
        SpeedPresetError = PlaybackSpeedPresetError.None;
        PersistPlaybackSpeedPresets();
        return true;
    }

    /// <summary>
    /// Removes the specified preset unless it is the default 1× speed.
    /// </summary>
    [RelayCommand]
    public void RemovePlaybackSpeedPreset(PlaybackSpeedPresetItem? item)
    {
        if (item is null)
        {
            return;
        }

        if (item.IsDefault)
        {
            SpeedPresetError = PlaybackSpeedPresetError.CannotRemoveDefault;
            return;
        }

        if (PlaybackSpeedPresets.Remove(item))
        {
            SpeedPresetError = PlaybackSpeedPresetError.None;
            PersistPlaybackSpeedPresets();
        }
    }

    /// <summary>
    /// Updates an existing preset value after validating range, duplicate prevention,
    /// and preservation of the default 1× speed.
    /// </summary>
    /// <returns><see langword="true"/> if the update succeeded; otherwise, <see langword="false"/>.</returns>
    public bool UpdatePlaybackSpeedPreset(PlaybackSpeedPresetItem? item, double newValue)
    {
        if (item is null)
        {
            return false;
        }

        if (item.IsDefault)
        {
            SpeedPresetError = PlaybackSpeedPresetError.CannotEditDefault;
            return false;
        }

        if (!PlaybackSpeedHelper.IsValid(newValue))
        {
            SpeedPresetError = PlaybackSpeedPresetError.InvalidRange;
            return false;
        }

        double normalized = Math.Round(newValue, 2, MidpointRounding.AwayFromZero);
        if (!PlaybackSpeedHelper.IsValid(normalized))
        {
            SpeedPresetError = PlaybackSpeedPresetError.InvalidRange;
            return false;
        }

        if (PlaybackSpeedPresets.Any(existing => !ReferenceEquals(existing, item) && PlaybackSpeedHelper.AreClose(existing.Value, normalized)))
        {
            SpeedPresetError = PlaybackSpeedPresetError.Duplicate;
            return false;
        }

        if (PlaybackSpeedHelper.AreClose(item.Value, normalized))
        {
            SpeedPresetError = PlaybackSpeedPresetError.None;
            return true;
        }

        item.Value = normalized;
        SpeedPresetError = PlaybackSpeedPresetError.None;
        PersistPlaybackSpeedPresets();
        return true;
    }

    /// <summary>
    /// Moves a preset one slot earlier in the list and persists the new order.
    /// </summary>
    [RelayCommand]
    public void MovePlaybackSpeedPresetUp(PlaybackSpeedPresetItem? item)
    {
        if (item is null)
        {
            return;
        }

        int index = PlaybackSpeedPresets.IndexOf(item);
        if (index <= 0)
        {
            return;
        }

        PlaybackSpeedPresets.Move(index, index - 1);
        SpeedPresetError = PlaybackSpeedPresetError.None;
        PersistPlaybackSpeedPresets();
    }

    /// <summary>
    /// Moves a preset one slot later in the list and persists the new order.
    /// </summary>
    [RelayCommand]
    public void MovePlaybackSpeedPresetDown(PlaybackSpeedPresetItem? item)
    {
        if (item is null)
        {
            return;
        }

        int index = PlaybackSpeedPresets.IndexOf(item);
        if (index < 0 || index >= PlaybackSpeedPresets.Count - 1)
        {
            return;
        }

        PlaybackSpeedPresets.Move(index, index + 1);
        SpeedPresetError = PlaybackSpeedPresetError.None;
        PersistPlaybackSpeedPresets();
    }

    /// <summary>
    /// Persists the current preset order after a drag-and-drop reorder operation.
    /// </summary>
    public void CommitSpeedPresetOrder()
    {
        SpeedPresetError = PlaybackSpeedPresetError.None;
        PersistPlaybackSpeedPresets();
    }

    /// <summary>
    /// Restores the default ascending playback speed presets and persists them.
    /// </summary>
    [RelayCommand]
    public void RestoreDefaultSpeedPresets()
    {
        SpeedPresetError = PlaybackSpeedPresetError.None;
        ApplyPresetsToCollection(PlaybackSpeedHelper.DefaultPresets);
        PlaybackSettings.SetPlaybackSpeedPresets(PlaybackSpeedHelper.DefaultPresets);
        UpdatePlaybackSpeedSummary();
    }

    /// <summary>
    /// Sorts the current playback speed presets in ascending order and persists them.
    /// </summary>
    [RelayCommand]
    public void SortSpeedPresetsAscending()
    {
        SpeedPresetError = PlaybackSpeedPresetError.None;
        double[] sorted = PlaybackSpeedPresets.Select(static p => p.Value).OrderBy(static v => v).ToArray();
        ApplyPresetsToCollection(sorted);
        PlaybackSettings.SetPlaybackSpeedPresets(sorted);
        UpdatePlaybackSpeedSummary();
    }

    private void LoadPlaybackSpeedPresets()
    {
        ApplyPresetsToCollection(PlaybackSettings.GetPlaybackSpeedPresets());
        UpdatePlaybackSpeedSummary();
    }

    private void ApplyPresetsToCollection(IReadOnlyList<double> presets)
    {
        PlaybackSpeedPresets.Clear();
        foreach (double value in presets)
        {
            PlaybackSpeedPresets.Add(new PlaybackSpeedPresetItem(value));
        }

        UpdatePresetMoveFlags();
    }

    private void PersistPlaybackSpeedPresets()
    {
        IReadOnlyList<double> sanitized = PlaybackSpeedHelper.SanitizePresets(PlaybackSpeedPresets.Select(p => p.Value));
        // Keep the UI list aligned with the sanitized order/default invariant if anything drifted.
        if (sanitized.Count != PlaybackSpeedPresets.Count ||
            sanitized.Where((v, i) => !PlaybackSpeedHelper.AreClose(v, PlaybackSpeedPresets[i].Value)).Any())
        {
            ApplyPresetsToCollection(sanitized);
        }
        else
        {
            UpdatePresetMoveFlags();
        }

        PlaybackSettings.SetPlaybackSpeedPresets(sanitized);
        UpdatePlaybackSpeedSummary();
    }

    private void UpdatePresetMoveFlags()
    {
        int count = PlaybackSpeedPresets.Count;
        for (int i = 0; i < count; i++)
        {
            PlaybackSpeedPresetItem item = PlaybackSpeedPresets[i];
            item.CanMoveUp = i > 0;
            item.CanMoveDown = i < count - 1;
        }
    }

    private void UpdatePlaybackSpeedSummary()
    {
        PlaybackSpeedSummary = string.Join(", ", PlaybackSpeedPresets.Select(p => p.Label));
    }

    public void OnNavigatedFrom()
    {
        if (SystemInformation.IsXbox)
            _portableStorageDeviceWatcher?.Stop();
    }

    public async Task LoadLibraryLocations()
    {
        if (_videosLibrary == null)
        {
            _videosLibrary = _libraryContext.VideosStorageLibrary;
            if (_videosLibrary != null)
            {
                _videosLibrary.DefinitionChanged += LibraryOnDefinitionChanged;
            }
        }

        if (_musicLibrary == null)
        {
            _musicLibrary = _libraryContext.MusicStorageLibrary;
            if (_musicLibrary != null)
            {
                _musicLibrary.DefinitionChanged += LibraryOnDefinitionChanged;
            }
        }

        UpdateLibraryLocations();
        await UpdateRemovableStorageFoldersAsync();
    }

    public async Task LoadFrameCaptureFolderAsync()
    {
        try
        {
            FrameCaptureFolder = await _filesService.GetFrameCaptureFolderAsync(PlayerSettings.FrameCaptureFolderToken);
        }
        catch (Exception e)
        {
            _logger.LogError(e, "Failed to load the frame capture folder.");
        }
    }

    private void LibraryOnDefinitionChanged(StorageLibrary sender, object args)
    {
        _dispatcherQueue.TryEnqueue(UpdateLibraryLocations);
    }

    private void OnPortableStorageDeviceChanged(DeviceWatcher sender, DeviceInformationUpdate args)
    {
        async void RefreshAction() => await UpdateRemovableStorageFoldersAsync();
        _storageDeviceRefreshTimer.Debounce(RefreshAction, TimeSpan.FromMilliseconds(500));
    }

    private void UpdateLibraryLocations()
    {
        if (_videosLibrary != null)
        {
            VideoLocations = _videosLibrary.Folders.ToArray();
        }

        if (_musicLibrary != null)
        {
            MusicLocations = _musicLibrary.Folders.ToArray();
        }
    }

    private async Task UpdateRemovableStorageFoldersAsync()
    {
        if (SystemInformation.IsXbox)
        {
            if (SystemInformation.IsKnownFolderRequestAccessSupported)
            {
                var accessStatus = await KnownFolders.RequestAccessAsync(KnownFolderId.RemovableDevices);
                if (accessStatus != KnownFoldersAccessStatus.Allowed)
                {
                    RemovableStorageFolders = [];
                    return;
                }
            }

            RemovableStorageFolders = (await KnownFolders.RemovableDevices.GetFoldersAsync()).ToArray();
        }
    }

    private async Task RefreshMusicLibrary()
    {
        try
        {
            await _libraryCoordinator.FetchMusicAsync(false);
        }
        catch (UnauthorizedAccessException)
        {
            Messenger.Send(new NotificationMessage(NotificationLevel.Error, NotificationKind.MusicLibraryAccessDenied));
        }
        catch (Exception e)
        {
            Messenger.Send(new NotificationMessage(NotificationLevel.Error, NotificationKind.None, message: e.Message));
            _logger.LogError(e, "Failed to refresh the music library from settings.");
        }
    }

    private async Task RefreshVideosLibrary()
    {
        try
        {
            await _libraryCoordinator.FetchVideosAsync(false);
        }
        catch (UnauthorizedAccessException)
        {
            Messenger.Send(new NotificationMessage(NotificationLevel.Error, NotificationKind.VideosLibraryAccessDenied));
        }
        catch (Exception e)
        {
            Messenger.Send(new NotificationMessage(NotificationLevel.Error, NotificationKind.None, message: e.Message));
            _logger.LogError(e, "Failed to refresh the videos library from settings.");
        }
    }

    private void CheckForRelaunch()
    {
        if (_initialValues == null) return;

        // Check if upscaling mode has been changed
        bool upscalingChanged = _initialValues.VideoUpscaling != VideoUpscaling;

        // Check if app language has been changed
        bool languageChanged = _initialValues.Language != Language;

        // Check if global arguments have been changed
        bool argsChanged = _initialValues.GlobalArguments != GlobalArguments;

        // Check if advanced mode has been changed
        bool modeChanged = _initialValues.AdvancedMode != AdvancedMode;

        // Check if there are any global arguments set
        bool hasArgs = GlobalArguments.Length > 0;

        // Check if advanced mode is on, and if global arguments are set
        bool whenOn = modeChanged && AdvancedMode && hasArgs;

        // Check if advanced mode is off, and if global arguments are set or have been removed
        bool whenOff = modeChanged && !AdvancedMode && ((!hasArgs && argsChanged) || hasArgs);

        // Require relaunch when advanced mode is on and global arguments have been changed
        bool whenOnAndChanged = AdvancedMode && argsChanged;

        // Combine everything
        IsRelaunchRequired = upscalingChanged || languageChanged || whenOn || whenOff || whenOnAndChanged;
    }
}
