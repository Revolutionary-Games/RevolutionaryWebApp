namespace RevolutionaryWebApp.Server.Hubs;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Authorization;
using DevCenterCommunication.Models;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Primitives;
using Models;
using Services;
using Shared;
using Shared.Models;
using Shared.Models.Enums;
using Shared.Notifications;
using SharedBase.Models;
using Utilities;

public class NotificationsHub : Hub<INotifications>
{
    private static readonly TimeSpan AuthorizationRefreshInterval = TimeSpan.FromMinutes(15);

    private readonly ILogger<NotificationsHub> logger;
    private readonly ITokenVerifier csrfVerifier;
    private readonly ApplicationDbContext database;
    private readonly IHubConnectionLimiter connectionLimiter;

    private readonly IReadOnlyCollection<Func<long, object>> launcherUpdateChannelMappers =
        new List<Func<long, object>>
        {
            IdentityMapper, ChannelMapper,
        };

    private readonly IReadOnlyCollection<Func<long, object>> thriveVersionPlatformMappers =
        new List<Func<long, object>>
        {
            IdentityMapper, PlatformMapper,
        };

    public NotificationsHub(ILogger<NotificationsHub> logger, ITokenVerifier csrfVerifier,
        ApplicationDbContext database, IHubConnectionLimiter connectionLimiter)
    {
        this.logger = logger;
        this.csrfVerifier = csrfVerifier;
        this.database = database;
        this.connectionLimiter = connectionLimiter;
    }

    public override async Task OnConnectedAsync()
    {
        var http = Context.GetHttpContext();
        User? connectedUser = null;
        Session? session = null;

        if (http != null)
        {
            var queryParams = http.Request.Query;

            if (!queryParams.TryGetValue("minorVersion", out StringValues minorStr) ||
                !queryParams.TryGetValue("majorVersion", out StringValues majorStr))
            {
                throw new HubException("invalid connection parameters");
            }

            if (minorStr.Count < 1 || majorStr.Count < 1)
                throw new HubException("invalid connection parameters");

            string csrf;

            if (!queryParams.TryGetValue("access_token", out StringValues accessToken))
            {
                // In release mode (at least I saw this happen once) the access token is in a header
                if (http.Request.Headers.TryGetValue("Authorization", out StringValues header) &&
                    header.Count > 0 && header[0] != null && header[0]!.StartsWith("Bearer "))
                {
                    // In format "Bearer TOKEN"
                    csrf = header[0]!.Split(' ').Last();
                }
                else
                {
                    throw new HubException("invalid connection parameters");
                }
            }
            else
            {
                if (accessToken.Count < 1 || string.IsNullOrEmpty(accessToken[0]))
                    throw new HubException("invalid connection parameters");

                csrf = accessToken[0]!;
            }

            try
            {
                session = await http.Request.Cookies.GetSession(database);
                connectedUser = await UserFromCookiesHelper.GetUserFromSession(session, database, true,
                    http.Connection.RemoteIpAddress);
            }
            catch (ArgumentException)
            {
                throw new HubException("invalid session cookie");
            }

            if (!csrfVerifier.IsValidCSRFToken(csrf, connectedUser, true, http))
                throw new HubException("invalid CSRF token");

            Context.Items["Session"] = session;

            bool invalidVersion = false;

            try
            {
                var major = Convert.ToInt32(majorStr[0]);
                var minor = Convert.ToInt32(minorStr[0]);

                if (major != AppInfo.Major || minor != AppInfo.Minor)
                    invalidVersion = true;
            }
            catch (Exception)
            {
                throw new HubException("invalid connection parameters");
            }

            if (invalidVersion)
                await Clients.Caller.ReceiveVersionMismatch();
        }

        if (connectedUser != null && session == null)
            throw new Exception("Logic error! user is not null but session is null");

        // Logged-in users are limited per user (they can legitimately have many tabs open, possibly behind a shared
        // IP), anonymous connections are limited per IP
        if (!await connectionLimiter.TryAcquire(Context.ConnectionId, connectedUser, http?.Connection.RemoteIpAddress))
        {
            logger.LogWarning("Rejecting notifications connection from {Address} (user: {UserId}) due to connection " +
                "limit", http?.Connection.RemoteIpAddress, connectedUser?.Id);
            throw new HubException(IHubConnectionLimiter.LimitReachedMessage);
        }

        try
        {
            await FinishConnecting(connectedUser, session);
        }
        catch
        {
            // OnDisconnectedAsync is not called when OnConnectedAsync fails, so the slot needs to be released here
            await connectionLimiter.Release(Context.ConnectionId);
            throw;
        }
    }

    public override async Task OnDisconnectedAsync(Exception? exception)
    {
        await connectionLimiter.Release(Context.ConnectionId);
        await base.OnDisconnectedAsync(exception);
    }

    public async Task JoinGroup(string groupName)
    {
        await RefreshAuthorizationIfNeeded();

        var user = Context.Items["User"] as User;
        var session = Context.Items["Session"] as Session;

        // Special group joining has its own rules, so it is done first
        if (await HandleSpecialGroupJoin(groupName, user, session))
            return;

        if (!await IsUserAllowedInGroup(groupName, user))
        {
            logger.LogWarning("Client failed to join group: {GroupName}", groupName);
            throw new HubException("You don't have access to the specified group");
        }

        await Groups.AddToGroupAsync(Context.ConnectionId, groupName);
    }

    public async Task LeaveGroup(string groupName)
    {
        if (await HandleSpecialGroupLeave(groupName))
            return;

        // TODO: does this need also group checking?
        await Groups.RemoveFromGroupAsync(Context.ConnectionId, groupName);
    }

    public async Task WhoAmI()
    {
        await RefreshAuthorizationIfNeeded();
        var user = Context.Items["User"] as User;

        var accessLevel = RequireAccessLevel(GroupType.Admin, user) ?
            RecordAccessLevel.Admin :
            RecordAccessLevel.Private;

        await Clients.Caller.ReceiveOwnUserInfo(user?.GetDTO(accessLevel));
    }

    private static object IdentityMapper(long id)
    {
        return id;
    }

    private static object ChannelMapper(long raw)
    {
        return (LauncherAutoUpdateChannel)raw;
    }

    private static object PlatformMapper(long raw)
    {
        return (PackagePlatform)raw;
    }

    private static bool GetTargetModelFromGroup<T>(string groupName, DbSet<T> existingItems, out T? item)
        where T : class
    {
        if (!GetIDPartFromGroup(groupName, out long id))
        {
            item = null;
            return false;
        }

        // This lookup probably can timing-attack leak the IDs of objects
        item = existingItems.Find(id);

        return item != null;
    }

    // This should be useful in the future like for GetTargetModelFromGroup
    // ReSharper disable once OutParameterValueIsAlwaysDiscarded.Local
    private static bool GetTargetModelFromGroupCompositeId<T>(string groupName, DbSet<T> existingItems, out T? item,
        IEnumerable<Func<long, object>> keyMappers)
        where T : class
    {
        if (!GetCompositeIDPartFromGroup(groupName, out var ids) || ids == null)
        {
            item = null;
            return false;
        }

        var keys = new object?[ids.Length];
        int index = 0;

        // Map the id values to the actual types (this mostly works just for enums currently, another approach is
        // needed if arbitrary data need to be stored in the group name)
        foreach (var keyMapper in keyMappers)
        {
            if (index >= keys.Length)
            {
                // Too many ID values provided
                item = null;
                return false;
            }

            keys[index] = keyMapper.Invoke(ids[index]);
            ++index;
        }

        if (index < keys.Length)
        {
            // Not enough ID values provided
            item = null;
            return false;
        }

        // This lookup probably can timing-attack leak the IDs of objects
        item = existingItems.Find(keys);

        return item != null;
    }

    private static bool GetTargetFolderFromGroup(string groupName, DbSet<StorageItem> existingItems,
        out StorageItem? item)
    {
        var idRaw = groupName.Split('_').Last();

        if (long.TryParse(idRaw, out long id))
        {
            // This lookup probably can timing-attack leak the IDs of objects
            item = existingItems.Find(id);
            return item != null;
        }

        item = null;

        // Raw may be also "root" to listen for root folder items
        if (idRaw == "root")
        {
            return true;
        }

        return false;
    }

    private static bool CheckFolderContentsAccess(User? user, GroupType baseAccessLevel, StorageItem? folder)
    {
        if (!RequireAccessLevel(baseAccessLevel, user))
            return false;

        // Base folder is null, and it has public read by default
        if (folder == null)
            return true;

        return folder.IsReadableBy(user);
    }

    private static bool GetIDPartFromGroup(string groupName, out long id)
    {
        var idRaw = groupName.Split('_').Last();

        if (!long.TryParse(idRaw, out id))
        {
            return false;
        }

        return true;
    }

    private static bool GetCompositeIDPartFromGroup(string groupName, out long[]? id)
    {
        try
        {
            id = groupName.Split('_').Skip(1).Select(long.Parse).ToArray();
            return true;
        }
        catch (Exception)
        {
            id = null;
            return false;
        }
    }

    private static bool RequireAccessLevel(GroupType level, User? user)
    {
        // All site visitors have the not-logged-in access level
        if (level == GroupType.NotLoggedIn)
            return true;

        // All other access levels require a user
        if (user == null)
            return false;

        return user.AccessCachedGroupsOrThrow().HasAccessLevel(level);
    }

    /// <summary>
    ///   Checks group membership, note that doesn't have an admin override (i.e. a separate admin check needs to be
    ///   done when needed)
    /// </summary>
    private static bool RequireGroup(GroupType group, User? user)
    {
        if (group == GroupType.NotLoggedIn)
            return true;

        if (user == null)
            return false;

        return user.AccessCachedGroupsOrThrow().HasGroup(group);
    }

    /// <summary>
    ///   The rest of connection setup after the connection limit has been checked
    /// </summary>
    private async Task FinishConnecting(User? connectedUser, Session? session)
    {
        Context.Items["User"] = connectedUser;
        Context.Items["AuthorizationRefreshedAt"] = DateTime.UtcNow;

        await base.OnConnectedAsync();

        if (connectedUser == null)
        {
            await Clients.Caller.ReceiveOwnUserInfo(null);
        }
        else
        {
            if (session == null)
                throw new Exception("logic error, session is null when connected user is not null");

            // All sessions listen to notifications about them
            await Groups.AddToGroupAsync(Context.ConnectionId,
                NotificationGroups.SessionImportantMessage + session.Id);

            await Clients.Caller.ReceiveOwnUserInfo(connectedUser.GetDTO(
                connectedUser.AccessCachedGroupsOrThrow().HasGroup(GroupType.Admin) ?
                    RecordAccessLevel.Admin :
                    RecordAccessLevel.Private));

            // Could send some user-specific notices here
            // await Clients.Caller.ReceiveSiteNotice(SiteNoticeType.Primary, "hey you connected");
        }
    }

    /// <summary>
    ///   Refreshes the user info in a connection to keep it approximately up to date
    /// </summary>
    private async Task RefreshAuthorizationIfNeeded()
    {
        if (Context.Items["Session"] is not Session session ||
            (Context.Items.TryGetValue("AuthorizationRefreshedAt", out var previous) && previous is DateTime last &&
                DateTime.UtcNow - last < AuthorizationRefreshInterval))
        {
            return;
        }

        var current = await database.Sessions.AsNoTracking().Include(s => s.User)
            .ThenInclude(u => u!.AssociationMember).Include(s => s.User).ThenInclude(u => u!.ContributionCount)
            .Include(s => s.User).ThenInclude(u => u!.Groups)
            .SingleOrDefaultAsync(s => s.Id == session.Id, Context.ConnectionAborted);
        if (current?.User != null)
            current.CachedUserGroups = current.User.ProcessGroupDataFromLoadedGroups();

        var user = await UserFromCookiesHelper.GetUserFromSession(current, database, false);
        var previousUser = Context.Items["User"] as User;

        if (current == null || user?.Id != previousUser?.Id ||
            (user != null && previousUser != null && !previousUser.AccessCachedGroupsOrThrow().Groups.ToHashSet()
                .SetEquals(user.AccessCachedGroupsOrThrow().Groups)))
        {
            // Closing the connection drops all of its existing groups. Reconnection obtains fresh authorization.
            // TODO: IHubContext has no API to abort idle connections by session across replicas.
            Context.Abort();
            throw new HubException("Session or permissions changed. Reconnect to continue.");
        }

        Context.Items["Session"] = current;
        Context.Items["User"] = user;
        Context.Items["AuthorizationRefreshedAt"] = DateTime.UtcNow;
    }

    private async Task<bool> HandleSpecialGroupJoin(string groupName, User? user, Session? session)
    {
        _ = user;

        // Special joins for only server-known groups
        switch (groupName)
        {
            case NotificationGroups.InProgressCLASignatureUpdated:
            {
                if (session != null)
                {
                    await Groups.AddToGroupAsync(Context.ConnectionId,
                        NotificationGroups.InProgressCLASignatureUpdated + session.Id);
                    return true;
                }

                break;
            }
        }

        return false;
    }

    /// <summary>
    ///   Special handling for groups joined by HandleSpecialGroupJoin
    /// </summary>
    /// <param name="groupName">
    ///   The group name the client provided (if handled this isn't the real group name)
    /// </param>
    /// <returns>True if the leave is handled and no further actions are required</returns>
    private async Task<bool> HandleSpecialGroupLeave(string groupName)
    {
        switch (groupName)
        {
            case NotificationGroups.InProgressCLASignatureUpdated:
            {
                if (Context.Items["Session"] is Session session)
                {
                    await Groups.RemoveFromGroupAsync(Context.ConnectionId,
                        NotificationGroups.InProgressCLASignatureUpdated + session.Id);
                    return true;
                }

                break;
            }
        }

        return false;
    }

    private async Task<bool> IsUserAllowedInGroup(string groupName, User? user)
    {
        // First, check explicitly named groups
        switch (groupName)
        {
            case NotificationGroups.TranslationDictionaryRequestsUpdated:
                return RequireAccessLevel(GroupType.Admin, user) || RequireGroup(GroupType.DictionaryManager, user);

            case NotificationGroups.UserListUpdated:
                return RequireAccessLevel(GroupType.Admin, user) || RequireGroup(GroupType.ContentModerator, user);

            case NotificationGroups.PatronListUpdated:
            case NotificationGroups.AccessKeyListUpdated:
            case NotificationGroups.ControlledServerListUpdated:
            case NotificationGroups.ExternalServerListUpdated:
            case NotificationGroups.CLAListUpdated:
            case NotificationGroups.GithubAutoCommentListUpdated:
            case NotificationGroups.GithubTokenListUpdated:
            case NotificationGroups.SentBulkEmailListUpdated:
            case NotificationGroups.BackupRunStatusListUpdated:
            case NotificationGroups.AssociationMemberListUpdated:
            case NotificationGroups.RepoForReleaseStatsListUpdated:
            case NotificationGroups.FeedListUpdated:
            case NotificationGroups.CombinedFeedListUpdated:
            case NotificationGroups.LauncherDownloadMirrorListUpdated:
            case NotificationGroups.LauncherLauncherVersionListUpdated:
            case NotificationGroups.LauncherThriveVersionListUpdated:
            case NotificationGroups.ExecutedMaintenanceOperationListUpdated:
            case NotificationGroups.RemoteRunnersUpdated:
            {
                return RequireAccessLevel(GroupType.Admin, user);
            }

            case NotificationGroups.PrivateLFSUpdated:
            case NotificationGroups.PrivateCIProjectUpdated:
            case NotificationGroups.CrashReportListUpdatedPrivate:
            case NotificationGroups.SymbolListUpdated:
            case NotificationGroups.PrivatePrecompiledObjectUpdated:
            {
                return RequireAccessLevel(GroupType.Developer, user);
            }

            // TODO: switch this to patron group (Patreon)
            case NotificationGroups.DevBuildsListUpdated:
                return RequireAccessLevel(GroupType.User, user);

            // This is not a protected per-listened resource as finding out user ids of pages they are editing
            // should not be a security problem
            case NotificationGroups.PageEditNotice:
                return RequireAccessLevel(GroupType.User, user);
            case NotificationGroups.PrivateWikiEditNotice:
                // Developers can always edit the wiki and private wiki pages are only visible to developers
                return RequireAccessLevel(GroupType.Developer, user);
            case NotificationGroups.WikiCategoriesUpdated:
                return RequireAccessLevel(GroupType.Developer, user) || RequireGroup(GroupType.WikiEditor, user);
            case NotificationGroups.LFSListUpdated:
            case NotificationGroups.CIProjectListUpdated:
            case NotificationGroups.CrashReportListUpdatedPublic:
            case NotificationGroups.PrecompiledObjectListUpdated:
            case NotificationGroups.TranslationProjectListUpdated:
            case NotificationGroups.TranslationDictionaryListUpdated:
            {
                return RequireAccessLevel(GroupType.NotLoggedIn, user);
            }

            case NotificationGroups.LayoutPartUpdated:
                if (RequireAccessLevel(GroupType.Admin, user))
                    return true;

                return RequireGroup(GroupType.SiteLayoutEditor, user);

            case NotificationGroups.PageRedirectListUpdated:
                if (RequireAccessLevel(GroupType.Admin, user))
                    return true;

                return RequireGroup(GroupType.RedirectEditor, user);

            case NotificationGroups.WikiRedirectListUpdated:
                if (RequireAccessLevel(GroupType.Admin, user))
                    return true;

                return RequireGroup(GroupType.WikiRedirectEditor, user);
        }

        // Then check prefixes
        if (groupName.StartsWith(NotificationGroups.UserUpdatedPrefix) ||
            groupName.StartsWith(NotificationGroups.UserSessionsUpdatedPrefix))
        {
            if (!GetIDPartFromGroup(groupName, out long id))
                return false;

            // Early return if the user is not an admin and not looking at themselves, this prevents user id
            // enumeration from this endpoint
            if (user?.Id != id && !RequireAccessLevel(GroupType.Admin, user) &&
                !(groupName.StartsWith(NotificationGroups.UserUpdatedPrefixAdminInfo) &&
                    RequireGroup(GroupType.ContentModerator, user)))
            {
                return false;
            }

            // Can't join non-existent user groups
            if (!GetTargetModelFromGroup(groupName, database.Users, out var item))
                return false;

            // Staff can inspect account details.
            if (RequireAccessLevel(GroupType.Admin, user) ||
                (groupName.StartsWith(NotificationGroups.UserUpdatedPrefixAdminInfo) &&
                    RequireGroup(GroupType.ContentModerator, user)))
            {
                return true;
            }

            // People can see their own info
            return item!.Id == user?.Id;
        }

        if (groupName.StartsWith(NotificationGroups.TranslationScopeUpdatedPrefix) ||
            groupName.StartsWith(NotificationGroups.TranslationKeyScopeUpdatedPrefix))
        {
            var parts = groupName.Split('_');
            return parts.Length == 3 && long.TryParse(parts[1], out var projectId) &&
                parts[2].Length == 64 && parts[2].All(Uri.IsHexDigit) &&
                await database.TranslationProjects.AnyAsync(project => project.Id == projectId && project.Enabled);
        }

        if (groupName.StartsWith(NotificationGroups.TranslationDictionaryUpdatedPrefix))
        {
            return GetTargetModelFromGroup(groupName, database.TranslationDictionaries, out _);
        }

        if (groupName.StartsWith(NotificationGroups.TranslationProjectUpdatedPrefix))
        {
            return GetTargetModelFromGroup(groupName, database.TranslationProjects, out _);
        }

        // TODO: refactor this with the same code that's after this
        if (groupName.StartsWith(NotificationGroups.LFSItemUpdatedPrefix))
        {
            if (!GetTargetModelFromGroup(groupName, database.LfsProjects, out var item))
                return false;

            if (RequireAccessLevel(GroupType.Admin, user))
                return true;

            // Only admins see deleted items
            if (item!.Deleted)
                return false;

            // Everyone sees public projects
            if (item.Public)
                return true;

            return RequireAccessLevel(GroupType.Developer, user);
        }

        if (groupName.StartsWith(NotificationGroups.CIProjectUpdatedPrefix) ||
            groupName.StartsWith(NotificationGroups.CIProjectBuildsUpdatedPrefix))
        {
            if (!GetTargetModelFromGroup(groupName, database.CiProjects, out var item))
                return false;

            if (RequireAccessLevel(GroupType.Admin, user))
                return true;

            // Only admins see deleted items
            // This doesn't really apply to deleted projects, but for code simplicity admin access is allowed to
            // builds list even when the project is deleted
            if (item!.Deleted)
                return false;

            // Everyone sees public projects
            if (item.Public)
                return true;

            return RequireAccessLevel(GroupType.Developer, user);
        }

        if (groupName.StartsWith(NotificationGroups.CIProjectsBuildUpdatedPrefix) ||
            groupName.StartsWith(NotificationGroups.CIProjectBuildJobsUpdatedPrefix))
        {
            if (!GetCompositeIDPartFromGroup(groupName, out var ids) || ids!.Length != 2)
                return false;

            var item = await database.CiBuilds.Include(b => b.CiProject)
                .FirstOrDefaultAsync(b => b.CiProjectId == ids[0] && b.CiBuildId == ids[1]);

            if (item == null)
                return false;

            if (item.CiProject == null)
                throw new NotLoadedModelNavigationException();

            // Everyone sees public projects' builds
            if (item.CiProject.Public)
                return true;

            return RequireAccessLevel(GroupType.Developer, user);
        }

        if (groupName.StartsWith(NotificationGroups.CIProjectsBuildsJobUpdatedPrefix) ||
            groupName.StartsWith(NotificationGroups.CIProjectBuildJobSectionsUpdatedPrefix) ||
            groupName.StartsWith(NotificationGroups.CIProjectsBuildsJobRealtimeOutputPrefix))
        {
            if (!GetCompositeIDPartFromGroup(groupName, out var ids) || ids!.Length != 3)
                return false;

            var item = await database.CiJobs.Include(j => j.Build!).ThenInclude(b => b.CiProject)
                .FirstOrDefaultAsync(b => b.CiProjectId == ids[0] && b.CiBuildId == ids[1] && b.CiJobId == ids[2]);

            if (item == null)
                return false;

            if (item.Build?.CiProject == null)
                throw new NotLoadedModelNavigationException();

            // Everyone sees public projects' builds' jobs (and output sections)
            if (item.Build.CiProject.Public)
                return true;

            return RequireAccessLevel(GroupType.Developer, user);
        }

        if (groupName.StartsWith(NotificationGroups.CIProjectSecretsUpdatedPrefix))
        {
            if (!GetTargetModelFromGroup(groupName, database.CiProjects, out _))
                return false;

            // Only admins see secrets
            return RequireAccessLevel(GroupType.Admin, user);
        }

        if (groupName.StartsWith(NotificationGroups.MediaFolderContentsUpdatedPrefix) ||
            groupName.StartsWith(NotificationGroups.MediaFolderUpdatedPrefix))
        {
            if (!GetTargetModelFromGroup(groupName, database.MediaFolders, out var item))
                return false;

            if (RequireAccessLevel(GroupType.Admin, user))
                return true;

            // Write access allows also read
            if (RequireAccessLevel(item!.ContentWriteAccess, user))
                return true;

            // Owner or last modifier can read
            if (user != null)
            {
                if (item.LastModifiedById == user.Id || item.OwnedById == user.Id)
                    return true;
            }

            return RequireAccessLevel(item.ContentReadAccess, user);
        }

        if (groupName.StartsWith(NotificationGroups.MediaFileUpdatedPrefix))
        {
            if (!GetTargetModelFromGroup(groupName, database.MediaFiles, out var item))
                return false;

            if (RequireAccessLevel(GroupType.Admin, user))
                return true;

            // Write access allows also read
            if (RequireAccessLevel(item!.ModifyAccess, user))
                return true;

            // Uploader or last modifier can read
            if (user != null)
            {
                if (item.LastModifiedById == user.Id || item.UploadedById == user.Id)
                    return true;
            }

            return RequireAccessLevel(item.MetadataVisibility, user);
        }

        if (groupName.StartsWith(NotificationGroups.PrecompiledObjectUpdatedPrefix))
        {
            if (!GetTargetModelFromGroup(groupName, database.PrecompiledObjects, out var item))
                return false;

            if (RequireAccessLevel(GroupType.Admin, user))
                return true;

            // Only admins see deleted items
            if (item!.Deleted)
                return false;

            // Everyone sees public projects
            if (item.Public)
                return true;

            return RequireAccessLevel(GroupType.Developer, user);
        }

        if (groupName.StartsWith(NotificationGroups.UserAPIKeysUpdatedPrefix))
        {
            if (!GetTargetModelFromGroup(groupName, database.Users, out var item))
                return false;

            return RequireAccessLevel(GroupType.Admin, user) || item!.Id == user?.Id;
        }

        if (groupName.StartsWith(NotificationGroups.UserLauncherLinksUpdatedPrefix))
        {
            if (!GetTargetModelFromGroup(groupName, database.Users, out var item))
                return false;

            // Admin can view other people's launcher links
            if (RequireAccessLevel(GroupType.Admin, user))
                return true;

            // Users can see their own links
            return item!.Id == user?.Id;
        }

        if (groupName.StartsWith(NotificationGroups.DevBuildUpdatedPrefix))
        {
            if (!GetTargetModelFromGroup(groupName, database.DevBuilds, out _))
                return false;

            return RequireAccessLevel(GroupType.User, user);
        }

        if (groupName.StartsWith(NotificationGroups.StorageItemUpdatedPrefix))
        {
            if (!GetTargetModelFromGroup(groupName, database.StorageItems, out var item))
                return false;

            return item!.IsReadableBy(user);
        }

        if (groupName.StartsWith(NotificationGroups.FolderContentsUpdatedPublicPrefix))
        {
            if (!GetTargetFolderFromGroup(groupName, database.StorageItems, out var item))
                return false;

            return CheckFolderContentsAccess(user, GroupType.NotLoggedIn, item);
        }

        if (groupName.StartsWith(NotificationGroups.FolderContentsUpdatedRestrictedUserPrefix))
        {
            if (!GetTargetFolderFromGroup(groupName, database.StorageItems, out var item))
                return false;

            return CheckFolderContentsAccess(user, GroupType.RestrictedUser, item);
        }

        if (groupName.StartsWith(NotificationGroups.FolderContentsUpdatedUserPrefix))
        {
            if (!GetTargetFolderFromGroup(groupName, database.StorageItems, out var item))
                return false;

            return CheckFolderContentsAccess(user, GroupType.User, item);
        }

        if (groupName.StartsWith(NotificationGroups.FolderContentsUpdatedPatronPrefix))
        {
            if (!GetTargetFolderFromGroup(groupName, database.StorageItems, out var item))
                return false;

            // Patreon level is not a real level, so we need this special check here
            if (!RequireGroup(GroupType.PatreonSupporter, user) && !RequireAccessLevel(GroupType.Developer, user))
                return false;

            return CheckFolderContentsAccess(user, GroupType.User, item);
        }

        if (groupName.StartsWith(NotificationGroups.FolderContentsUpdatedDeveloperPrefix))
        {
            if (!GetTargetFolderFromGroup(groupName, database.StorageItems, out var item))
                return false;

            return CheckFolderContentsAccess(user, GroupType.Developer, item);
        }

        if (groupName.StartsWith(NotificationGroups.MeetingUpdatedPrefix) ||
            groupName.StartsWith(NotificationGroups.MeetingPollListUpdatedPrefix))
        {
            if (!GetTargetModelFromGroup(groupName, database.Meetings, out var item))
                return false;

            if (RequireAccessLevel(GroupType.Admin, user))
                return true;

            if (user == null)
                return item!.ReadAccess == AssociationResourceAccess.Public;

            return user.ComputeAssociationAccessLevel() >= item!.ReadAccess;
        }

        if (groupName.StartsWith(NotificationGroups.FolderContentsUpdatedOwnerPrefix))
        {
            // Anonymous users can't be the owners of any folders
            if (user == null)
                return false;

            if (!GetTargetFolderFromGroup(groupName, database.StorageItems, out StorageItem? item))
                return false;

            // Admins can act like the owner of any folder for listening to it
            if (RequireAccessLevel(GroupType.Admin, user))
                return true;

            // Base folder can't be owned by anyone. Only admins can join this group (see above)
            // ReSharper disable once UseNullPropagation
            if (item == null)
                return false;

            // Folders with no owner can't be listened to by normal users
            if (item.OwnerId == null)
                return false;

            // Only owner can join this group
            return user.Id == item.OwnerId;
        }

        if (groupName.StartsWith(NotificationGroups.CLAUpdatedPrefix))
        {
            if (!GetTargetModelFromGroup(groupName, database.Clas, out var item))
                return false;

            // Everyone sees active CLA data
            if (item!.Active)
                return true;

            // Only admins see other CLA data
            return RequireAccessLevel(GroupType.Admin, user);
        }

        if (groupName.StartsWith(NotificationGroups.CrashReportUpdatedPrefix))
        {
            if (!GetTargetModelFromGroup(groupName, database.CrashReports, out var item))
                return false;

            if (RequireAccessLevel(GroupType.Developer, user))
                return true;

            return item!.Public;
        }

        if (groupName == NotificationGroups.PageListUpdated ||
            groupName.StartsWith(NotificationGroups.PageUpdatedPrefix))
        {
            if (RequireAccessLevel(GroupType.Admin, user))
                return true;

            return RequireGroup(GroupType.SitePageEditor, user);
        }

        if (groupName == NotificationGroups.PostListUpdated ||
            groupName.StartsWith(NotificationGroups.PostUpdatedPrefix))
        {
            if (RequireAccessLevel(GroupType.Admin, user))
                return true;

            if (RequireAccessLevel(GroupType.Developer, user))
                return true;

            return RequireGroup(GroupType.PostPublisher, user) || RequireGroup(GroupType.PostEditor, user);
        }

        if (groupName == NotificationGroups.PageTemplateListUpdated ||
            groupName.StartsWith(NotificationGroups.PageTemplateUpdatedPrefix))
        {
            if (RequireAccessLevel(GroupType.Admin, user))
                return true;

            return RequireGroup(GroupType.TemplateEditor, user);
        }

        if (groupName == NotificationGroups.WikiPageListUpdated ||
            groupName.StartsWith(NotificationGroups.WikiPageUpdatedPrefix))
        {
            if (RequireAccessLevel(GroupType.Developer, user))
                return true;

            return RequireGroup(GroupType.WikiEditor, user);
        }

        if (groupName == NotificationGroups.PrivateWikiPageListUpdated ||
            groupName.StartsWith(NotificationGroups.PrivateWikiPageUpdatedPrefix))
        {
            // Developers can always edit the wiki and private wiki pages are only visible to developers
            return RequireAccessLevel(GroupType.Developer, user);
        }

        if (groupName.StartsWith(NotificationGroups.FeedUpdatedPrefix) ||
            groupName.StartsWith(NotificationGroups.FeedDiscordWebhookListUpdatedPrefix))
        {
            if (!GetTargetModelFromGroup(groupName, database.Feeds, out _))
                return false;

            return RequireAccessLevel(GroupType.Admin, user);
        }

        if (groupName.StartsWith(NotificationGroups.CombinedFeedUpdatedPrefix))
        {
            if (!GetTargetModelFromGroup(groupName, database.CombinedFeeds, out _))
                return false;

            return RequireAccessLevel(GroupType.Admin, user);
        }

        if (groupName.StartsWith(NotificationGroups.LauncherDownloadMirrorUpdatedPrefix))
        {
            if (!GetTargetModelFromGroup(groupName, database.LauncherDownloadMirrors, out _))
                return false;

            return RequireAccessLevel(GroupType.Admin, user);
        }

        if (groupName.StartsWith(NotificationGroups.LauncherLauncherVersionUpdatedPrefix) ||
            groupName.StartsWith(NotificationGroups.LauncherLauncherVersionUpdateChannelListUpdatedPrefix))
        {
            if (!GetTargetModelFromGroup(groupName, database.LauncherLauncherVersions, out _))
                return false;

            return RequireAccessLevel(GroupType.Admin, user);
        }

        if (groupName.StartsWith(NotificationGroups.LauncherLauncherVersionUpdateChannelUpdatedPrefix) ||
            groupName.StartsWith(NotificationGroups.LauncherLauncherVersionUpdateChannelDownloadsListUpdatedPrefix))
        {
            if (!GetTargetModelFromGroupCompositeId(groupName, database.LauncherVersionAutoUpdateChannels, out _,
                    launcherUpdateChannelMappers))
            {
                return false;
            }

            return RequireAccessLevel(GroupType.Admin, user);
        }

        if (groupName.StartsWith(NotificationGroups.LauncherThriveVersionUpdatedPrefix) ||
            groupName.StartsWith(NotificationGroups.LauncherThriveVersionPlatformListUpdatedPrefix))
        {
            if (!GetTargetModelFromGroup(groupName, database.LauncherThriveVersions, out _))
                return false;

            return RequireAccessLevel(GroupType.Admin, user);
        }

        if (groupName.StartsWith(NotificationGroups.LauncherThriveVersionPlatformUpdatedPrefix) ||
            groupName.StartsWith(NotificationGroups.LauncherThriveVersionPlatformDownloadsListUpdatedPrefix))
        {
            if (!GetTargetModelFromGroupCompositeId(groupName, database.LauncherThriveVersionPlatforms, out _,
                    thriveVersionPlatformMappers))
            {
                return false;
            }

            return RequireAccessLevel(GroupType.Admin, user);
        }

        // Staff can inspect account details.
        if (groupName.StartsWith(NotificationGroups.UserUpdatedPrefixAdminInfo))
            return RequireAccessLevel(GroupType.Admin, user) || RequireGroup(GroupType.ContentModerator, user);

        if (groupName == NotificationGroups.ModerationQueue)
            return RequireAccessLevel(GroupType.Admin, user) || RequireGroup(GroupType.ContentModerator, user);

        // Unknown groups are not allowed
        return false;
    }
}
