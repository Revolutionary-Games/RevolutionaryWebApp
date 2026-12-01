namespace RevolutionaryWebApp.Server.Authorization;

using System;

/// <summary>
///   Marks routes whose content must be fetched by the mailbox UI.
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class RequireMailboxContentHeaderAttribute : Attribute;
