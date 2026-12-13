namespace RevolutionaryWebApp.Shared.Models.Enums;

/// <summary>
///   Whether an access rule grants or removes permissions. Deny rules take precedence over allow rules.
/// </summary>
public enum AccessRuleType
{
    Allow = 0,
    Deny = 1,
}
