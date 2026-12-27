using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Screenbox.Core.Models;

namespace Screenbox.Core.Services;

/// <summary>
/// Tracks and persists the playback progress for each media item,
/// enabling resume-from-position functionality.
/// </summary>
public interface IPlaybackProgressTracker
{
    /// <summary>
    /// Gets a value indicating whether progress data has been loaded from disk.
    /// </summary>
    bool IsLoaded { get; }

    /// <summary>
    /// Gets the timestamp of the most recent progress update or clear operation.
    /// </summary>
    DateTimeOffset LastUpdated { get; }

    /// <summary>
    /// Records or updates the playback progress for the given media location.
    /// </summary>
    void UpdateProgress(string location, TimeSpan position);

    /// <summary>
    /// Returns the last recorded position for the given media location, or <see cref="TimeSpan.Zero"/> if none.
    /// </summary>
    TimeSpan GetPosition(string location);

    /// <summary>
    /// Returns a snapshot of all recorded playback progress entries with position greater than zero.
    /// </summary>
    IReadOnlyList<MediaPlaybackProgress> GetAllProgress();

    /// <summary>
    /// Removes the recorded position for the given media location.
    /// </summary>
    void RemovePosition(string location);

    /// <summary>Changes Home visibility without losing the saved position.</summary>
    void SetHidden(string location, bool hidden);

    /// <summary>
    /// Clears all recorded positions.
    /// </summary>
    void ClearAll();

    /// <summary>
    /// Persists the current position list to disk.
    /// </summary>
    Task SaveToDiskAsync();

    /// <summary>
    /// Loads the persisted position list from disk.
    /// </summary>
    Task LoadFromDiskAsync();
}
