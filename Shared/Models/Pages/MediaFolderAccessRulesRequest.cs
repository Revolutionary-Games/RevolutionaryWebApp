namespace RevolutionaryWebApp.Shared.Models.Pages;

using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;

/// <summary>
///   Replaces all access rules of a media folder
/// </summary>
public class MediaFolderAccessRulesRequest
{
    [Required]
    [MaxLength(AppInfo.MaxMediaFolderAccessRules)]
    public List<MediaFolderAccessRuleDTO> Rules { get; set; } = new();

    /// <summary>
    ///   Checks all the rules are valid
    /// </summary>
    /// <returns>The first validation error or null if all are fine</returns>
    public string? GetValidationError()
    {
        if (Rules.Count > AppInfo.MaxMediaFolderAccessRules)
            return $"A folder can have at most {AppInfo.MaxMediaFolderAccessRules} access rules";

        for (int i = 0; i < Rules.Count; ++i)
        {
            var error = Rules[i].GetValidationError();

            if (error != null)
                return $"Rule {i + 1}: {error}";
        }

        return null;
    }
}
