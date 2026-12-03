namespace RevolutionaryWebApp.Server.Services;

using System;
using Microsoft.Extensions.Caching.Memory;
using Shared;
using Utilities;

/// <summary>
///   Memory cache with size limiting
/// </summary>
public class CustomMemoryCache
{
    public MemoryCache Cache { get; } = new(
        new MemoryCacheOptions
        {
            SizeLimit = AppInfo.MaxNormalCacheSize,
        });

    public static string InvalidCredentialKey(string scheme, string credential)
    {
        return "invalid:" + scheme + ":" + SelectByHashedProperty.HashForDatabaseValue(credential);
    }

    public void RememberInvalidCredential(string key)
    {
        Cache.Set(key, true, new MemoryCacheEntryOptions()
            .SetAbsoluteExpiration(TimeSpan.FromSeconds(30)).SetSize(key.Length).SetPriority(CacheItemPriority.Low));
    }
}
