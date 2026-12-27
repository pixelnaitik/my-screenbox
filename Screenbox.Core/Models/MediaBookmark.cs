using System;

namespace Screenbox.Core.Models;

/// <summary>
/// Represents a durable user-created timestamp bookmark for a media item.
/// </summary>
public sealed record MediaBookmark(
    long Id,
    string Location,
    TimeSpan Position,
    string Label,
    DateTimeOffset CreatedAt);
