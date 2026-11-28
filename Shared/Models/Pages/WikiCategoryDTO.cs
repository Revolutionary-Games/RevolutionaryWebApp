namespace RevolutionaryWebApp.Shared.Models.Pages;

using System.ComponentModel.DataAnnotations;
using DevCenterCommunication.Models;
using SharedBase.ModelVerifiers;

public class WikiCategoryDTO : ClientSideTimedModel
{
    [Required]
    [StringLength(AppInfo.MaxPageTitleLength, MinimumLength = 2)]
    [NoTrailingOrPrecedingSpace]
    public string Name { get; set; } = string.Empty;

    [MaxLength(AppInfo.MaxPagePermalinkLength)]
    public string? Permalink { get; set; }

    public long? ParentId { get; set; }

    [MaxLength(16000)]
    public string? Introduction { get; set; }

    public ThriveopediaSection? ThriveopediaSection { get; set; }

    public ThriveopediaStages ThriveopediaStages { get; set; }
}
