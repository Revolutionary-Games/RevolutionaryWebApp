namespace RevolutionaryWebApp.Shared.Services;

using System;
using Models.Pages;

public sealed record WikiMarkdownOptions(string PublicBase = WikiRoutes.PublicPrefix,
    string PrivateBase = WikiRoutes.PrivatePrefix, string AssetBase = "",
    Func<string, string, string?>? ResolveIcon = null);
