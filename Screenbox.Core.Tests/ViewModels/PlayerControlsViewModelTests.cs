using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Messaging;
using Screenbox.Core.Contexts;
using Screenbox.Core.Coordinators;
using Screenbox.Core.Enums;
using Screenbox.Core.MediaSources;
using Screenbox.Core.Messages;
using Screenbox.Core.Models;
using Screenbox.Core.Playback;
using Screenbox.Core.Services;
using Screenbox.Core.Tests.Helpers;
using Screenbox.Core.ViewModels;
using Windows.Foundation;
using Windows.Media.Playback;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.Storage.Search;

namespace Screenbox.Core.Tests.ViewModels;

[NotInParallel("PlaybackSpeedMessenger")]
public sealed class PlayerControlsViewModelTests
{
    private sealed class FakeWindowService : IWindowService
    {
        public WindowViewMode ViewMode { get; set; }
        public int ExitCompactCalls { get; private set; }
        public int EnterFullScreenCalls { get; private set; }
        public bool ExitCompactResult { get; set; } = true;

        public bool TryEnterFullScreen()
        {
            EnterFullScreenCalls++;
            ViewMode = WindowViewMode.FullScreen;
            return true;
        }

        public void ExitFullScreen() => ViewMode = WindowViewMode.Default;

        public Task<bool> TryExitCompactLayoutAsync()
        {
            ExitCompactCalls++;
            if (ExitCompactResult)
            {
                ViewMode = WindowViewMode.Default;
            }

            return Task.FromResult(ExitCompactResult);
        }

        public Task<bool> TryEnterCompactLayoutAsync(Size viewSize)
        {
            ViewMode = WindowViewMode.Compact;
            return Task.FromResult(true);
        }

        public Size GetMaxWindowSize() => new(1920, 1080);
        public double ResizeWindow(Size desiredSize, double scalar = 1) => scalar;
        public void HideCursor() { }
        public void ShowCursor() { }
    }

    private sealed class FakeFilesService : IFilesService
    {
        public int CopySnapshotCalls { get; private set; }

        public Task CopySnapshotToClipboardAsync(IMediaPlayer mediaPlayer)
        {
            CopySnapshotCalls++;
            return Task.CompletedTask;
        }

        public Task<StorageFileQueryResult?> GetNeighboringFilesQueryAsync(StorageFile file, QueryOptions? options = null) => throw new NotImplementedException();
        public Task<StorageFile?> GetNextFileAsync(IStorageFile currentFile, StorageFileQueryResult neighboringFilesQuery) => throw new NotImplementedException();
        public Task<StorageFile?> GetPreviousFileAsync(IStorageFile currentFile, StorageFileQueryResult neighboringFilesQuery) => throw new NotImplementedException();
        public StorageItemQueryResult GetSupportedItems(StorageFolder folder) => throw new NotImplementedException();
        public IAsyncOperation<uint> GetSupportedItemCountAsync(StorageFolder folder) => throw new NotImplementedException();
        public IAsyncOperation<StorageFile> PickFileAsync(params string[] formats) => throw new NotImplementedException();
        public IAsyncOperation<IReadOnlyList<StorageFile>> PickMultipleFilesAsync(params string[] formats) => throw new NotImplementedException();
        public IAsyncOperation<StorageFile> PickSaveFileAsync(string suggestedFileName, IDictionary<string, IList<string>> fileTypes, PickerLocationId startLocation = PickerLocationId.ComputerFolder) => throw new NotImplementedException();
        public IAsyncOperation<StorageFolder> PickFolderAsync() => throw new NotImplementedException();
        public Task OpenFileLocationAsync(string path) => Task.CompletedTask;
        public Task OpenFileLocationAsync(StorageFile file) => Task.CompletedTask;
        public Task OpenFolderAsync(StorageFolder folder) => Task.CompletedTask;
        public string? AddToRecent(IStorageItem item) => null;
        public IAsyncOperation<StorageFolder> GetFrameCaptureFolderAsync(string token) => throw new NotImplementedException();
        public string SetFrameCaptureFolder(StorageFolder folder, string? previousToken = null) => throw new NotImplementedException();
        public Task<StorageFile> SaveSnapshotAsync(IMediaPlayer mediaPlayer, string frameCaptureFolderToken) => throw new NotImplementedException();
        public Task<StorageFile?> TryGetFileFromPathAsync(string path) => Task.FromResult<StorageFile?>(null);
        public Task<StorageFolder?> TryGetFolderFromPathAsync(string path) => Task.FromResult<StorageFolder?>(null);
        public Task<StorageFile?> TryGetFileFromTokenAsync(string? token) => Task.FromResult<StorageFile?>(null);
        public Task<StorageFolder?> TryGetFolderFromTokenAsync(string? token) => Task.FromResult<StorageFolder?>(null);
        public Task<StorageFile?> ResolveFileAsync(IFileMediaSource fileSource) => Task.FromResult<StorageFile?>(null);
    }

    private sealed class StubCoordinator : IPlayQueueCoordinator
    {
        public bool CanNext() => false;
        public bool CanPrevious() => false;
        public Task NextAsync() => Task.CompletedTask;
        public Task PreviousAsync() => Task.CompletedTask;
        public void Clear() { }
        public Task PlayAsync(QueueItemViewModel item) => Task.CompletedTask;
        public void Enqueue(IReadOnlyList<QueueItemViewModel> items, int insertIndex = -1) { }
        public void Remove(QueueItemViewModel item) { }
        public void InsertNext(MediaViewModel item) { }
        public void ResetCurrentItem() { }
    }

    [Test]
    public async Task SkipAndTitleNameAndCopySnapshotAndCompactFullscreen_BehaveAsExpected()
    {
        var queue = new PlayQueueContext();
        var media = new MediaViewModel(new UriMediaSource(new Uri("https://example.com/clip.mp4"))) { Name = "Clip Title" };
        queue.CurrentItem = new QueueItemViewModel(media);

        var storage = new MemorySettingsStorage();
        var playerSettings = new PlayerSettingsContext(storage) { RewindStep = 15, FastForwardStep = 30 };
        var filesService = new FakeFilesService();
        var windowService = new FakeWindowService();
        var testPlayer = new TestMediaPlayer { PlaybackState = MediaPlaybackState.Paused };
        var playerContext = new PlayerContext { MediaPlayer = testPlayer };

        var vm = new PlayerControlsViewModel(queue, filesService, new StubCoordinator(), playerSettings, windowService, playerContext)
        {
            HasActiveItem = true,
            HasVideo = true,
            IsCompact = true,
        };

        List<TimeSpan> seekDeltas = [];
        PlaybackCommandKind? lastOsdKind = null;
        WeakReferenceMessenger.Default.Register<ChangeTimeRequestMessage>(this, (_, msg) =>
        {
            seekDeltas.Add(msg.Value);
            msg.Reply(new PositionChangedResult(
                TimeSpan.FromSeconds(10),
                TimeSpan.FromSeconds(10) + msg.Value,
                TimeSpan.FromSeconds(10),
                TimeSpan.FromMinutes(2)));
        });
        WeakReferenceMessenger.Default.Register<PlayerOsdUpdateMessage>(this, (_, msg) => lastOsdKind = msg.Kind);

        try
        {
            await Assert.That(vm.TitleName).IsEqualTo("Clip Title");
            await Assert.That(vm.RewindStep).IsEqualTo(15);
            await Assert.That(vm.FastForwardStep).IsEqualTo(30);

            vm.SkipBackwardCommand.Execute(null);
            vm.SkipForwardCommand.Execute(null);
            vm.SkipBackward5SecondsCommand.Execute(null);
            vm.SkipForward5SecondsCommand.Execute(null);

            await Assert.That(seekDeltas.Count).IsEqualTo(4);
            await Assert.That(seekDeltas[0]).IsEqualTo(TimeSpan.FromSeconds(-15));
            await Assert.That(seekDeltas[1]).IsEqualTo(TimeSpan.FromSeconds(30));
            await Assert.That(seekDeltas[2]).IsEqualTo(TimeSpan.FromSeconds(-5));
            await Assert.That(seekDeltas[3]).IsEqualTo(TimeSpan.FromSeconds(5));

            await vm.CopySnapshotCommand.ExecuteAsync(null);
            await Assert.That(filesService.CopySnapshotCalls).IsEqualTo(1);
            await Assert.That(lastOsdKind).IsEqualTo(PlaybackCommandKind.FrameCopied);

            await vm.ToggleFullscreenCommand.ExecuteAsync(null);
            await Assert.That(windowService.ExitCompactCalls).IsEqualTo(1);
            await Assert.That(windowService.EnterFullScreenCalls).IsEqualTo(1);
        }
        finally
        {
            WeakReferenceMessenger.Default.UnregisterAll(this);
            WeakReferenceMessenger.Default.UnregisterAll(vm);
        }
    }
}
