namespace RevolutionaryWebApp.Server.Models.Suggestions;

using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using Interfaces;
using Microsoft.EntityFrameworkCore;
using Shared;
using Shared.Models.Suggestions;

/// <summary>
///   A coloured tag that can be applied to suggestions for categorization and filtering
/// </summary>
[Index(nameof(Slug), IsUnique = true)]
[Index(nameof(Name), IsUnique = true)]
public class SuggestionTag : UpdateableModel, IDTOCreator<SuggestionTagDTO>
{
    [AllowSortingBy]
    [Required]
    [MaxLength(AppInfo.MaxSuggestionTagNameLength)]
    public string Name { get; set; } = string.Empty;

    [AllowSortingBy]
    [Required]
    [MaxLength(AppInfo.MaxSuggestionTagNameLength)]
    public string Slug { get; set; } = string.Empty;

    /// <summary>
    ///   Tag colour as a 6-digit hex string without the leading '#'
    /// </summary>
    [Required]
    [MaxLength(6)]
    public string Color { get; set; } = "808080";

    [AllowSortingBy]
    public int SortOrder { get; set; }

    /// <summary>
    ///   If true, normal users can select this tag when creating a suggestion. Developers can always set all tags.
    /// </summary>
    public bool UserSelectable { get; set; } = true;

    /// <summary>
    ///   Private tags are only visible to developers (for example internal triage categories)
    /// </summary>
    public bool IsPrivate { get; set; }

    public ICollection<Suggestion> Suggestions { get; set; } = new HashSet<Suggestion>();

    public SuggestionTagDTO GetDTO()
    {
        return new SuggestionTagDTO
        {
            Id = Id,
            Name = Name,
            Slug = Slug,
            Color = Color,
            SortOrder = SortOrder,
            UserSelectable = UserSelectable,
            IsPrivate = IsPrivate,
        };
    }
}
