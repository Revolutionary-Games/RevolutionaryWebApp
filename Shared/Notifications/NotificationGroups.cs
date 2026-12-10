namespace RevolutionaryWebApp.Shared.Notifications;

using System;
using System.Security.Cryptography;
using System.Text;

/// <summary>
///   Lists the names of notification groups (or in case of dynamically generated ones, the name prefix).
///   TODO: maybe there is a better place to put the authorization checks than in the hub directly
/// </summary>
public static class NotificationGroups
{
    public const string LFSListUpdated = "LFS";
    public const string PrivateLFSUpdated = "LFS_Developer";
    public const string LFSItemUpdatedPrefix = "SLFS_";

    public const string ModerationQueue = "ModerationQueue";

    public const string UserListUpdated = "Users";
    public const string UserUpdatedPrefix = "SUser_";
    public const string UserUpdatedPrefixAdminInfo = "SAUser_";
    public const string UserSessionsUpdatedPrefix = "SUserSession_";

    public const string CLAListUpdated = "CLAs";
    public const string CLAUpdatedPrefix = "CLA_";

    // CI related groups
    public const string CIProjectListUpdated = "CIProjects";
    public const string PrivateCIProjectUpdated = "CIProject_Developer";
    public const string CIProjectUpdatedPrefix = "SCIProject_";

    public const string CIProjectBuildsUpdatedPrefix = "CIProjectBuilds_";
    public const string CIProjectsBuildUpdatedPrefix = "CIProjectBuild_";

    public const string CIProjectSecretsUpdatedPrefix = "CIProjectSecrets_";

    public const string CIProjectBuildJobsUpdatedPrefix = "CIProjectBuildJobs_";
    public const string CIProjectsBuildsJobUpdatedPrefix = "CIProjectBuildJob_";

    public const string CIProjectsBuildsJobRealtimeOutputPrefix = "CIProjectBuildJobRTOutput_";
    public const string CIProjectBuildJobSectionsUpdatedPrefix = "CIProjectBuildJobSections_";

    // Not used as the the sections list updated notification already contains all the data we want to send
    // (the output doesn't make sense to re-send fully on each subsequent update)
    // public const string CIProjectsBuildsJobsSectionUpdatedPrefix = "CIProjectBuildJobSection_";

    // Other groups
    public const string PatronListUpdated = "Patrons";
    public const string AccessKeyListUpdated = "AccessKeys";

    public const string DevBuildsListUpdated = "DevBuilds";
    public const string DevBuildUpdatedPrefix = "SDevBuild_";

    public const string StorageItemUpdatedPrefix = "StorageItem_";
    public const string FolderContentsUpdatedPublicPrefix = "PubFolder_";
    public const string FolderContentsUpdatedRestrictedUserPrefix = "RUserFolder_";
    public const string FolderContentsUpdatedUserPrefix = "UserFolder_";
    public const string FolderContentsUpdatedPatronPrefix = "PatronFolder_";
    public const string FolderContentsUpdatedDeveloperPrefix = "DeveloperFolder_";
    public const string FolderContentsUpdatedOwnerPrefix = "OwnerFolder_";

    public const string ControlledServerListUpdated = "CServers";
    public const string ExternalServerListUpdated = "EServers";

    public const string UserAPIKeysUpdatedPrefix = "UserAPIKeys_";

    public const string UserLauncherLinksUpdatedPrefix = "UserLaunchers_";

    public const string MeetingUpdatedPrefix = "SMeeting_";
    public const string MeetingListUpdatedPublic = "Meeting";
    public const string MeetingListUpdatedUser = "Meeting_User";
    public const string MeetingListUpdatedDeveloper = "Meeting_Developer";
    public const string MeetingListUpdatedAssociation = "Meeting_Association";
    public const string MeetingListUpdatedBoardMember = "Meeting_Board";

    public const string MeetingPollListUpdatedPrefix = "MeetingPoll_";

    public const string GithubAutoCommentListUpdated = "GHAutoComment";
    public const string GithubTokenListUpdated = "GHTokens";
    public const string SentBulkEmailListUpdated = "BulkMails";

    public const string CrashReportUpdatedPrefix = "SCReport_";
    public const string CrashReportListUpdatedPublic = "CReport";
    public const string CrashReportListUpdatedPrivate = "CReport_Developer";

    public const string SymbolListUpdated = "Symbol";

    public const string BackupRunStatusListUpdated = "BackupRunStatus";

    public const string AssociationMemberListUpdated = "AsMember";

    public const string RepoForReleaseStatsListUpdated = "RepoReleaseStats";

    public const string FeedListUpdated = "Feeds";
    public const string FeedUpdatedPrefix = "SFeed_";
    public const string FeedDiscordWebhookListUpdatedPrefix = "SFeedDisWeb_";
    public const string CombinedFeedListUpdated = "CombinedFeeds";
    public const string CombinedFeedUpdatedPrefix = "SCombinedFeed_";

    public const string PrecompiledObjectListUpdated = "PrecompiledObjects";
    public const string PrivatePrecompiledObjectUpdated = "PrecompiledObjects_Developer";
    public const string PrecompiledObjectUpdatedPrefix = "PrecompiledObject_";

    // Launcher info modification models
    public const string LauncherDownloadMirrorListUpdated = "LaunchMirrors";
    public const string LauncherDownloadMirrorUpdatedPrefix = "SLaunchMirror_";

    public const string LauncherLauncherVersionListUpdated = "LaunchVersions";
    public const string LauncherLauncherVersionUpdatedPrefix = "SLaunchVersion_";
    public const string LauncherLauncherVersionUpdateChannelListUpdatedPrefix = "SLaunchVersionUpdateChannels_";
    public const string LauncherLauncherVersionUpdateChannelUpdatedPrefix = "SLaunchVersionUpdateChannel_";

    public const string LauncherLauncherVersionUpdateChannelDownloadsListUpdatedPrefix =
        "SLaunchVersionUpdateChannelDownloads_";

    // public const string LauncherLauncherVersionUpdateChannelDownloadUpdatedPrefix =
    //     "SLaunchVersionUpdateChannelDownloads_";

    public const string LauncherThriveVersionListUpdated = "LaunchThrives";
    public const string LauncherThriveVersionUpdatedPrefix = "SLaunchThrive_";
    public const string LauncherThriveVersionPlatformListUpdatedPrefix = "SLaunchThrivePlatforms_";
    public const string LauncherThriveVersionPlatformUpdatedPrefix = "SLaunchThrivePlatform_";
    public const string LauncherThriveVersionPlatformDownloadsListUpdatedPrefix = "SLaunchThrivePlatformDownloads_";

    // public const string LauncherThriveVersionPlatformDownloadUpdatedPrefix = "SLaunchThrivePlatformDownload_";

    public const string ExecutedMaintenanceOperationListUpdated = "MaintenanceOps";

    /// <summary>
    ///   The client doesn't know their session ID so this is used as-is on the client but with a suffix on the
    ///   server side
    /// </summary>
    public const string InProgressCLASignatureUpdated = "InProgressCLA_";

    public const string PageListUpdated = "Pages";
    public const string PageUpdatedPrefix = "SPage_";
    public const string PostListUpdated = "Posts";
    public const string PostUpdatedPrefix = "SPost_";
    public const string WikiPageListUpdated = "WikiPages";
    public const string WikiPageUpdatedPrefix = "SWikiPages_";
    public const string PrivateWikiPageListUpdated = "PrivateWikiPages";
    public const string PrivateWikiPageUpdatedPrefix = "SPrivateWikiPages_";
    public const string WikiCategoriesUpdated = "WikiCategories";
    public const string PrivateWikiEditNotice = "PrivateWikiEditNotice";
    public const string PageTemplateListUpdated = "PTemplates";
    public const string PageTemplateUpdatedPrefix = "SPTemplate_";

    public const string MediaFolderUpdatedPrefix = "SMFolder_";
    public const string MediaFolderContentsUpdatedPrefix = "MFolder_";
    public const string MediaFileUpdatedPrefix = "SMFile_";

    public const string LayoutPartUpdated = "Layout";

    public const string PageRedirectListUpdated = "PRedirects";
    public const string WikiRedirectListUpdated = "WRedirects";

    public const string PageEditNotice = "PEditNotice";

    public const string TranslationDictionaryUpdatedPrefix = "TranslationDictionary_";
    public const string TranslationProjectUpdatedPrefix = "TranslationProject_";
    public const string TranslationScopeUpdatedPrefix = "TranslationScope_";
    public const string TranslationKeyScopeUpdatedPrefix = "TranslationKeyScope_";
    public const string TranslationProjectListUpdated = "TranslationProjects";
    public const string TranslationDictionaryListUpdated = "TranslationDictionaries";
    public const string TranslationDictionaryRequestsUpdated = "TranslationDictionaryRequests";

    /// <summary>
    ///   This is always listened for a valid connected session, this is used to send very important messages
    ///   like logout requests.
    /// </summary>
    public const string SessionImportantMessage = "USM_";

    /// <summary>
    ///   Sent when a new connection opens. This is done to allow flushing the previous connection's state.
    /// </summary>
    public const string RealtimeNewConnectionOpened = "RNewConnection";

    public const string RemoteRunnersUpdated = "RRunners";

    /// <summary>
    ///   Gets a stable group for the translation editor's single key/language scope.
    ///   Hashing keeps arbitrary translation keys out of group names and avoids length limits.
    /// </summary>
    public static string TranslationScopeUpdated(long projectId, string key, string languageCode)
    {
        var scope = $"{projectId}\n{key}\n{languageCode}";
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(scope)));
        return TranslationScopeUpdatedPrefix + projectId + "_" + hash;
    }

    /// <summary>
    ///   Gets a stable group for changes to one translation key across its configured languages.
    /// </summary>
    public static string TranslationKeyScopeUpdated(long projectId, string key)
    {
        var scope = $"{projectId}\n{key}";
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(scope)));
        return TranslationKeyScopeUpdatedPrefix + projectId + "_" + hash;
    }
}
