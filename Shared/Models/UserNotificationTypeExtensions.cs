namespace RevolutionaryWebApp.Shared.Models;

public static class UserNotificationTypeExtensions
{
    /// <summary>
    ///   True when the notification links to a server rendered page instead of a route in the Blazor app. Those need
    ///   a full page load to navigate to.
    /// </summary>
    public static bool TargetsServerRenderedPage(this UserNotificationType type)
    {
        return type is UserNotificationType.SuggestionComment or UserNotificationType.SuggestionStatusChanged
            or UserNotificationType.SuggestionMention;
    }
}
