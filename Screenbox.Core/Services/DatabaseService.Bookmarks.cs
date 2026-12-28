using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using Screenbox.Core.Models;

namespace Screenbox.Core.Services;

public sealed partial class DatabaseService
{
    /// <inheritdoc />
    public async Task<HashSet<string>> GetBookmarkedLocationsAsync()
    {
        await EnsureInitializedAsync().ConfigureAwait(false);
        using SqliteConnection connection = CreateConnection();
        using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT DISTINCT location FROM media_bookmarks;";
        using SqliteDataReader reader = cmd.ExecuteReader();
        var locations = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (reader.Read()) locations.Add(reader.GetString(0));
        return locations;
    }

    /// <inheritdoc />
    public async Task<List<MediaBookmark>> GetBookmarksAsync(string location)
    {
        await EnsureInitializedAsync().ConfigureAwait(false);
        List<MediaBookmark> results = new();
        if (string.IsNullOrWhiteSpace(location))
        {
            return results;
        }

        using SqliteConnection connection = CreateConnection();
        using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT id, location, position_ticks, label, created_at
            FROM media_bookmarks
            WHERE location = $location
            ORDER BY position_ticks ASC;
            """;
        cmd.Parameters.AddWithValue("$location", location);

        using SqliteDataReader reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            long id = reader.GetInt64(0);
            string loc = reader.GetString(1);
            TimeSpan position = TimeSpan.FromTicks(reader.GetInt64(2));
            string label = reader.GetString(3);
            DateTimeOffset createdAt = DateTimeOffset.FromUnixTimeSeconds(reader.GetInt64(4));
            results.Add(new MediaBookmark(id, loc, position, label, createdAt));
        }

        return results;
    }

    /// <inheritdoc />
    public async Task<MediaBookmark> AddBookmarkAsync(string location, TimeSpan position, string label)
    {
        await EnsureInitializedAsync().ConfigureAwait(false);
        DateTimeOffset now = DateTimeOffset.UtcNow;
        long createdUnix = now.ToUnixTimeSeconds();
        TimeSpan safePosition = position < TimeSpan.Zero ? TimeSpan.Zero : position;

        using SqliteConnection connection = CreateConnection();
        using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = """
            INSERT INTO media_bookmarks (location, position_ticks, label, created_at)
            VALUES ($location, $position_ticks, $label, $created_at);
            SELECT last_insert_rowid();
            """;
        cmd.Parameters.AddWithValue("$location", location);
        cmd.Parameters.AddWithValue("$position_ticks", safePosition.Ticks);
        cmd.Parameters.AddWithValue("$label", label);
        cmd.Parameters.AddWithValue("$created_at", createdUnix);

        long id = Convert.ToInt64(cmd.ExecuteScalar());
        return new MediaBookmark(id, location, safePosition, label, now);
    }

    /// <inheritdoc />
    public async Task RenameBookmarkAsync(long id, string label)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(label);
        await EnsureInitializedAsync().ConfigureAwait(false);
        using SqliteConnection connection = CreateConnection();
        using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = "UPDATE media_bookmarks SET label = $label WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", id);
        cmd.Parameters.AddWithValue("$label", label.Trim());
        cmd.ExecuteNonQuery();
    }

    /// <inheritdoc />
    public async Task DeleteBookmarkAsync(long id)
    {
        await EnsureInitializedAsync().ConfigureAwait(false);
        using SqliteConnection connection = CreateConnection();
        using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = "DELETE FROM media_bookmarks WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", id);
        cmd.ExecuteNonQuery();
    }
}
