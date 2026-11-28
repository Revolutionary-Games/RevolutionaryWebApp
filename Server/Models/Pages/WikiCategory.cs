namespace RevolutionaryWebApp.Server.Models.Pages;

using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;
using Shared;
using Shared.Models.Pages;
using Shared.Notifications;
using Utilities;

[Index(nameof(Permalink), IsUnique = true)]
[Index(nameof(ThriveopediaSection), IsUnique = true)]
public class WikiCategory : UpdateableModel, IUpdateNotifications
{
    [MaxLength(AppInfo.MaxPageTitleLength)]
    public string Name { get; set; } = string.Empty;

    [MaxLength(AppInfo.MaxPagePermalinkLength)]
    public string Permalink { get; set; } = string.Empty;

    public long? ParentId { get; set; }
    public WikiCategory? Parent { get; set; }

    [MaxLength(16000)]
    public string? Introduction { get; set; }

    public ThriveopediaSection? ThriveopediaSection { get; set; }
    public ThriveopediaStages ThriveopediaStages { get; set; }

    public WikiCategoryDTO GetDTO()
    {
        return new WikiCategoryDTO
        {
            Id = Id,
            UpdatedAt = UpdatedAt,
            CreatedAt = CreatedAt,
            Name = Name,
            Permalink = Permalink,
            ParentId = ParentId,
            Introduction = Introduction,
            ThriveopediaSection = ThriveopediaSection,
            ThriveopediaStages = ThriveopediaStages,
        };
    }

    public IEnumerable<Tuple<SerializedNotification, string>> GetNotifications(EntityState entityState)
    {
        yield return new Tuple<SerializedNotification, string>(new WikiCategoryListUpdated
        {
            Item = GetDTO(),
            Type = entityState.ToChangeType(),
        }, NotificationGroups.WikiCategoriesUpdated);
    }
}
