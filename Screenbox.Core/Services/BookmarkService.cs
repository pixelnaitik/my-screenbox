using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Screenbox.Core.Models;

namespace Screenbox.Core.Services;

/// <summary>
/// Stateless bookmark service delegating persistence to <see cref="IDatabaseService"/>.
/// </summary>
public sealed class BookmarkService : IBookmarkService
{
    private readonly IDatabaseService _databaseService;

    public BookmarkService(IDatabaseService databaseService)
    {
        _databaseService = databaseService;
    }

    public async Task<IReadOnlyList<MediaBookmark>> GetBookmarksAsync(string location)
    {
        return await _databaseService.GetBookmarksAsync(location).ConfigureAwait(false);
    }

    public Task<MediaBookmark> AddBookmarkAsync(string location, TimeSpan position, string label)
    {
        return _databaseService.AddBookmarkAsync(location, position, label);
    }

    public Task RenameBookmarkAsync(long id, string label) => _databaseService.RenameBookmarkAsync(id, label);

    public Task DeleteBookmarkAsync(long id)
    {
        return _databaseService.DeleteBookmarkAsync(id);
    }
}
