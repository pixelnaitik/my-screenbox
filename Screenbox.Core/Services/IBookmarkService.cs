using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Screenbox.Core.Models;

namespace Screenbox.Core.Services;

/// <summary>
/// Manages durable timestamped bookmarks for media items.
/// </summary>
public interface IBookmarkService
{
    Task<IReadOnlyList<MediaBookmark>> GetBookmarksAsync(string location);
    Task<MediaBookmark> AddBookmarkAsync(string location, TimeSpan position, string label);
    Task DeleteBookmarkAsync(long id);

    /// <summary>Updates only the label on a saved bookmark.</summary>
    Task RenameBookmarkAsync(long id, string label);
}
