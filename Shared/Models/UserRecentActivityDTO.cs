// <copyright file="UserRecentActivityDTO.cs" company="PlaceholderCompany">
// Copyright (c) PlaceholderCompany. All rights reserved.
// </copyright>

namespace RevolutionaryWebApp.Shared.Models;

using System;

public sealed class UserRecentActivityDTO
{
    public DateTime CreatedAt { get; set; }
    public string Description { get; set; } = string.Empty;
    public string Path { get; set; } = string.Empty;

    /// <summary>
    ///   True when <see cref="Path"/> is a server rendered page (not a route in the Blazor app), so navigating to it
    ///   needs a full page load
    /// </summary>
    public bool ServerRendered { get; set; }
}
