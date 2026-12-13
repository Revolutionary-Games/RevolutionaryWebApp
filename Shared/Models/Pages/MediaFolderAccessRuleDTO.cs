namespace RevolutionaryWebApp.Shared.Models.Pages;

using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using Enums;

/// <summary>
///   An extra access rule on a media folder that is applied on top of the basic folder access groups. Exactly one of
///   <see cref="Group"/> or <see cref="UserId"/> must be set.
/// </summary>
public class MediaFolderAccessRuleDTO : IValidatableObject
{
    public long Id { get; set; }

    public GroupType? Group { get; set; }

    public long? UserId { get; set; }

    public MediaFolderPermissions Permissions { get; set; }

    public AccessRuleType Type { get; set; }

    /// <summary>
    ///   Checks this rule is valid. Shared between the client and the server to have the same checks on both sides.
    /// </summary>
    /// <returns>An error message or null if valid</returns>
    public string? GetValidationError()
    {
        if ((Group == null) == (UserId == null))
            return "Each access rule must target exactly one of a group or a user";

        if (Group is { } group && !group.IsValidAccessRuleGroup())
            return $"Invalid group for an access rule: {group}";

        if (Permissions == MediaFolderPermissions.None || (Permissions & ~MediaFolderPermissions.All) != 0)
            return "Access rule must have at least one valid permission set";

        if (!Enum.IsDefined(Type))
            return "Invalid access rule type";

        return null;
    }

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        var error = GetValidationError();

        if (error != null)
            yield return new ValidationResult(error);
    }

    public MediaFolderAccessRuleDTO Clone()
    {
        return new MediaFolderAccessRuleDTO
        {
            Id = Id,
            Group = Group,
            UserId = UserId,
            Permissions = Permissions,
            Type = Type,
        };
    }
}
