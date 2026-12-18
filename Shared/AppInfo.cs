namespace RevolutionaryWebApp.Shared;

using System;
using SharedBase.Utilities;

/// <summary>
///   Holds App-wide constant values.
///   Contains the current version of the app, to detect mismatch between the client and the server.
///   Increment these numbers when the signalr definitions change or the APIs change.
/// </summary>
public static class AppInfo
{
    public const bool UsePrerendering = false;

    public const string SessionCookieName = "ThriveWebSession";

    public const string SudoModeResponseHeader = "X-Sudo-Mode";
    public const string SudoModeRequiredHeaderValue = "required";
    public const string SudoModeWebsiteOnlyMessage = "This operation can only be performed on the website.";

    public const string MailboxContentRequestHeader = "X-Mailbox-Content";
    public const string MailboxContentRequestValue = "fetch";

    // TODO: find out why this is not used
    public const string SecondPrecisionDurationFormat = @"hh\:mm\:ss";

    public const string GitLfsContentType = "application/vnd.git-lfs+json";
    public const string GithubApiContentType = "application/vnd.github.v3+json";

    public const string CIConfigurationFile = "CIConfiguration.yml";
    public const string NoCommitHash = "0000000000000000000000000000000000000000";

    public const string CSRFNeededName = "CSRFRequired";
    public const string CSRFStatusName = "CSRF";
    public const string CurrentUserMiddlewareKey = "AuthenticatedUser";
    public const string CurrentUserSessionMiddleWareKey = "AuthenticatedUserSessionIfBrowser";
    public const string AuthenticationScopeRestrictionMiddleWareKey = "AuthenticatedUserScopeRestriction";
    public const string AuthenticationKeyMiddleWareKey = "APIKey";
    public const string AccessKeyMiddlewareKey = "UsedAccessKey";
    public const string LauncherLinkMiddlewareKey = "UsedLauncherLink";

    public const string LocalStorageUserInfo = "LastPageLoadUser";

    public const string SoftDeleteAttribute = "Deleted";

    public const string IndexPermalinkName = "index";

    /// <summary>
    ///   Alternative to <see cref="IndexPermalinkName"/> for the wiki main page
    /// </summary>
    public const string WikiMainPagePermalink = "Main_Page";

    public const string MarkdownMimeType = "text/markdown; charset=UTF-8";
    public const string TarXZMimeType = "application/x-xz";
    public const string TarGZMimeType = "application/gzip";

    public const int APITokenByteCount = 34;
    public const int SsoNonceLength = 32;

    public const int PartialEmailMatchRevealAfterLength = 15;
    public const int PartialGithubMatchRevealAfterLength = 8;

    public const int MaxDevBuildDescriptionLength = 4000;
    public const int MinimumDevBuildDescriptionLength = 20;
    public const int MaxDevBuildDescriptionNiceLineLength = 70;

    public const int PersonsNameMaximumLength = 500;

    public const int MinPasswordLength = 8;
    public const int MaxPasswordLength = 250;

    public const int MinNameLengthToLookFor = 2;

    public const int MinimumReportTextSearchLength = 3;

    public const int MaxDiscordMessageLength = 2000;

    /// <summary>
    ///   Maximum size of the CI configuration file to read. This protects against denial of service with huge YAML.
    /// </summary>
    public const int MaxCIConfigurationFileSize = GlobalConstants.MEBIBYTE;

    public const int MaxPageTitleLength = 120;
    public const int MaxPagePermalinkLength = 80;
    public const int MaxWikiRedirectTargetLength = 200;
    public const int MaxPageLength = GlobalConstants.MEBIBYTE * 2;

    public const int MaxLogEntryExtraInfoLength = GlobalConstants.MEBIBYTE;

    public const int MaxPageEditCommentLength = GlobalConstants.KIBIBYTE;

    /// <summary>
    ///   Maximum size of a file to upload through LFS
    /// </summary>
    public const long MaxLfsUploadSize = 75 * GlobalConstants.MEBIBYTE;

    /// <summary>
    ///   Maximum size of a file uploaded to the general file storage by a client.
    ///   Note that if this is increased over this value, multipart uploads need to go directly to the final
    ///   storage path (as they can't be copied)
    /// </summary>
    public const long MaxGeneralFileStoreSize = 4024L * GlobalConstants.MEBIBYTE;

    public const long MaxMediaFileSize = 5 * GlobalConstants.MEBIBYTE;
    public const int MaxMediaImageDimension = 10000;

    /// <summary>
    ///   Maximum number of extra access rules a single media folder can have
    /// </summary>
    public const int MaxMediaFolderAccessRules = 50;

    public const long FileSizeBeforeMultipartUpload = 70 * GlobalConstants.MEBIBYTE;
    public const long MultipartUploadChunkSize = 50 * GlobalConstants.MEBIBYTE;
    public const long MultipartUploadChunkSizeLarge = 100 * GlobalConstants.MEBIBYTE;
    public const long MultipartUploadChunkSizeLargeThreshold = 1 * GlobalConstants.GIBIBYTE;
    public const int MultipartSimultaneousUploads = 3;
    public const int MultipartUploadPartsToReturnInSingleCall = 5;

    public const int MaxInBrowserPreviewTextFileSize = GlobalConstants.MEBIBYTE * 20;
    public const int MaxSingleBuildOutputMessageLength = GlobalConstants.MEBIBYTE * 20;

    public const long MaxCrashDumpUploadSize = GlobalConstants.MEBIBYTE * 9;
    public const long MaxCrashLogsLength = GlobalConstants.MEBIBYTE * 5;

    public const long QuotaRestrictedUser = 0;
    public const long QuotaNormalUser = 500 * (long)GlobalConstants.MEBIBYTE;
    public const long QuotaPatron = 2 * (long)GlobalConstants.GIBIBYTE;
    public const long QuotaDeveloper = 10 * (long)GlobalConstants.GIBIBYTE;
    public const long QuotaAdmin = 500 * (long)GlobalConstants.GIBIBYTE;

    public const int MaxSuggestionTitleLength = 200;
    public const int MinSuggestionTitleLength = 10;
    public const int MaxSuggestionSlugLength = 100;
    public const int MaxSuggestionTextLength = 10000;
    public const int MaxSuggestionCommentLength = 10000;
    public const int MaxSuggestionResponseLength = 5000;
    public const int MaxSuggestionImportedAuthorNameLength = 200;
    public const int MaxSuggestionTagNameLength = 50;
    public const int MaxSuggestionTagsPerSuggestion = 10;
    public const int MaxSuggestionSettingsTextLength = 20000;
    public const int MaxSuggestionMentionsPerMessage = 10;

    /// <summary>
    ///   Max number of suggestions a single user can create per (UTC) day
    /// </summary>
    public const int MaxSuggestionsPerDay = 20;

    /// <summary>
    ///   Max number of votes a single user can cast per (UTC) day. Removing a vote doesn't refund it.
    /// </summary>
    public const int MaxSuggestionVotesPerDay = 50;

    /// <summary>
    ///   Max number of suggestion comments a single user can post per (UTC) day. This is a hard cap on top of the
    ///   contribution budget. Deleting a comment doesn't refund it.
    /// </summary>
    public const int MaxSuggestionCommentsPerDay = 50;

    // Amounts of daily contribution budget (see UserContributionCount) consumed by suggestion actions. These are
    // aligned with the translation system costs.
    public const int SuggestionCreateContribution = 100;
    public const int SuggestionCommentContribution = 100;
    public const int SuggestionVoteContribution = 1;
    public const int SuggestionReactionContribution = 1;
    public const int SuggestionEditContribution = 10;

    public const int MaxBuildOutputLineLength = 4000;

    public const int MaxBulkEmailsPerInterval = 4;
    public const int MaxBulkEmailDelaySeconds = 3600;
    public const int BulkEmailChunkSize = 10;

    public const int MaxBulkCLAChecksPerCall = 250;

    /// <summary>
    ///   Sessions (and cookies) expire after 30 days of inactivity
    /// </summary>
    public const int SessionExpirySeconds = 60 * 60 * 24 * 30;

    public const int SudoModeDurationMinutes = 15;

    public const int AbsoluteMaxSessionDuration = 60 * 60 * 24 * 90;

    /// <summary>
    ///   Cookies expire 60 days after creation as there is no refresh mechanism this is set higher
    ///   than the session expiry
    /// </summary>
    public const int ClientCookieExpirySeconds = 60 * 60 * 24 * 60;

    public const int CrashDumpDumpFileRetentionDays = 90;
    public const int MaximumDuplicateReports = 1000;
    public const int MaximumSameReporterReports = 200;

    public const int ShortTableNotificationFetchTimer = 400;
    public const int NormalTableNotificationFetchTimer = 1000;
    public const int LongerTableNotificationFetchTimer = 5000;
    public const int LongestTableNotificationFetchTimer = 30000;
    public const int ShortTableRefreshIntervalCutoff = 2;
    public const int LongerTableRefreshIntervalCutoff = 4;
    public const int LongestTableRefreshIntervalCutoff = 11;

    /// <summary>
    ///   Interval after which a data retrieve is cleared from the history of data refresh due to an update
    ///   notification. This ensures that pages that rarely get updates but are kept open for a long time refresh
    ///   in a reasonable time.
    /// </summary>
    public const int ForgetDataRefreshFetchInterval = 10000;

    public const long SingleResourceTableRowId = 1;
    public const int MinExternalServerPriority = -5;
    public const int MaxExternalServerPriority = 15;

    public const int SshServerCommandAttempts = 3;
    public const int SshConnectionTimeoutSeconds = 45;

    /// <summary>
    ///   Should be as high as the number of builds that can happen in a day
    /// </summary>
    public const int MaxDevBuildsToCleanAtOnce = 500;

    /// <summary>
    ///   Needs to be high enough to remove as many dehydrated objects as needed. The dehydrated delete is only
    ///   triggered when a devbuild is deleted, so in a worst case scenario this should on average be high enough to
    ///   allow deleting enough objects for <see cref="MaxDevBuildsToCleanAtOnce"/> (or at least over a few deletion
    ///   cycles on average)
    /// </summary>
    public const int MaxDehydratedToDeleteAtOnce = 5000;

    /// <summary>
    ///   Used to ensure that we don't completely blow up the process memory (as this loads each section's text into
    ///   memory)
    /// </summary>
    public const int MaxCiJobOutputsToDeleteAtOnce = 500;

    public const long SmallFileSizeVersionsKeepLimit = GlobalConstants.MEBIBYTE * 10;
    public const long MediumFileSizeVersionsKeepLimit = GlobalConstants.MEBIBYTE * 50;
    public const long LargeFileSizeVersionsKeepLimit = GlobalConstants.MEBIBYTE * 200;

    /// <summary>
    ///   Maximum length any tokens to this application are allowed to be (to not create absolutely massive DB queries
    ///   on bad client input)
    /// </summary>
    public const int MaxTokenLength = 128;

    // When changed would be nice to also update the value in RevolutionaryWebApp.Server.csproj
    public const int Major = 3;
    public const int Minor = 9;

    public const int DefaultMaxLauncherLinks = 5;

    public const int MinimumRedeemableCodeLength = 8;

    public const int DefaultDatabaseUpdateFailureAttempts = 100;

    public const int UsernameRetrieveBatchSize = 50;

    /// <summary>
    ///   Maximum size of our normal caches combined across all controllers (in bytes)
    /// </summary>
    public const int MaxNormalCacheSize = 150 * GlobalConstants.MEBIBYTE;

    public const int MediaResolutionLarge = 2000;
    public const int MediaResolutionPage = 900;
    public const int MediaResolutionThumbnail = 300;

    public const int ProgressUpdateBannerWidth = 1200;
    public const int ProgressUpdateBannerHeight = 630;

    // If this is changed, the code in ProcessUploadedImageJob needs also to be updated. Do not change for
    // PNG file handling especially.
    public const string MediaPreviewFileExtension = ".webp";
    public const int PreviewImageQuality = 92;
    public const bool RemovePreviewAnimations = true;

    public const int MaxCdnPathLength = 1024;
    public const int MaxCdnReferrerLength = 1024;
    public const int MaxCdnUserAgentLength = 1024;
    public const int MaxCdnDimensionKeyLength = 512;
    public const int MaxCdnLogFetchErrorLength = 1000;
    public const int MaxCdnNetworkNameLength = 250;
    public const int MaxCdnCacheStatusLength = 20;
    public const int MaxCdnJa4Length = 64;
    public const int MaxCdnIpPrefixLength = 64;
    public const int CdnTokenHashLength = 32;
    public const int CdnVisitorHashLength = 16;

    // TODO: add support for webm uploads
    // public static readonly string[] MediaFileTypes = [".png", ".jpg", ".jpeg", ".gif", ".webm"];
    public static readonly string[] MediaFileTypes = [".webp", ".png", ".jpg", ".jpeg", ".gif"];

    /// <summary>
    ///   The interval in seconds that a session-use is updated to the database
    /// </summary>
    public static readonly TimeSpan LastUsedSessionAccuracy = TimeSpan.FromSeconds(60);

    public static readonly TimeSpan LastUsedAccessKeyAccuracy = TimeSpan.FromSeconds(60);

    /// <summary>
    ///   How long the token is valid to upload to the general remote storage
    /// </summary>
    public static readonly TimeSpan RemoteStorageUploadExpireTime = TimeSpan.FromMinutes(60);

    public static readonly TimeSpan MultipartUploadTotalAllowedTime = TimeSpan.FromHours(4);

    public static readonly TimeSpan RemoteStorageDownloadExpireTime = TimeSpan.FromMinutes(15);

    public static readonly TimeSpan LauncherLinkCodeExpireTime = TimeSpan.FromMinutes(15);

    public static readonly TimeSpan StartedSigningTimeout = TimeSpan.FromHours(4);

    public static readonly TimeSpan BulkEmailRateLimitInterval = TimeSpan.FromDays(1);

    public static readonly TimeSpan DeleteAbandonedInProgressSignaturesAfter = TimeSpan.FromDays(2);

    public static readonly TimeSpan OldMultipartUploadThreshold = TimeSpan.FromDays(30);

    public static readonly TimeSpan WaitBeforeNameRetrieveBatchStart = TimeSpan.FromMilliseconds(100);

    /// <summary>
    ///   Max time a CI job is allowed to run before it is killed.
    /// </summary>
    public static readonly TimeSpan MaxCIJobExecutorTime = TimeSpan.FromMinutes(120);

    /// <summary>
    ///   This should be high enough to allow at least one reconnection attempt
    /// </summary>
    public static readonly TimeSpan TimeBeforeShowingConnectionLoss = TimeSpan.FromMilliseconds(900);

    public static readonly TimeSpan KeepStackwalkResultsFor = TimeSpan.FromHours(1);

    public static readonly TimeSpan DeleteFailedStackwalkAttemptsAfter = TimeSpan.FromHours(8);

    public static readonly TimeSpan InactiveSymbolKeepDuration = TimeSpan.FromDays(180);

    public static readonly TimeSpan UnimportantDevBuildKeepDuration = TimeSpan.FromDays(90);

    public static readonly TimeSpan DeleteTrashedItemsAfter = TimeSpan.FromDays(90);
    public static readonly TimeSpan DeleteFileVersionsAfter = TimeSpan.FromDays(90);

    public static readonly TimeSpan DeleteFailedVersionUploadAfter = TimeSpan.FromHours(24);

    public static readonly TimeSpan RemoveMovedFromInfoAfter = TimeSpan.FromDays(30);

    public static readonly TimeSpan DeleteSuccessfulJobLogsAfter = TimeSpan.FromDays(180);
    public static readonly TimeSpan DeleteFailedJobLogsAfter = TimeSpan.FromDays(365);
    public static readonly TimeSpan DeleteCIBuildsAfter = TimeSpan.FromDays(365 * 5);

    public static readonly TimeSpan DeleteServerLogsAfter = TimeSpan.FromDays(365 * 2);
    public static readonly TimeSpan DeleteActionLogsAfter = TimeSpan.FromDays(365 * 3);
    public static readonly TimeSpan DeleteAdminActionLogsAfter = TimeSpan.FromDays(365 * 10);
    public static readonly TimeSpan DeleteBackupRunStatusesAfter = TimeSpan.FromDays(90);

    public static readonly TimeSpan DeleteUnusedPrecompiledAfter = TimeSpan.FromDays(500);

    /// <summary>
    ///   How long daily (and hourly) aggregated website statistics are kept. Monthly statistics are kept forever.
    /// </summary>
    public static readonly TimeSpan DeleteDailyWebsiteStatisticsAfter = TimeSpan.FromDays(365 * 2);

    public static readonly TimeSpan DeleteDownloadAbuseAlertsAfter = TimeSpan.FromDays(365 * 2);

    /// <summary>
    ///   CDN visitor hash salts are deleted quickly after they are no longer needed so that the visitor hashes cannot
    ///   be linked between days (Bunny keeps logs for 3 days, so late data can't arrive after this).
    /// </summary>
    public static readonly TimeSpan DeleteCdnVisitorSaltsAfter = TimeSpan.FromDays(4);

    /// <summary>
    ///   Bunny only keeps logs for 3 days, we need to stay a bit under that when fetching old data
    /// </summary>
    public static readonly TimeSpan MaxCdnLogFetchAge = TimeSpan.FromHours(70);

    public static readonly TimeSpan NegativeAuthCacheTimeMax = TimeSpan.FromSeconds(15);
    public static readonly TimeSpan NegativeAuthCacheTime = TimeSpan.FromSeconds(5);

    public static readonly TimeSpan TimeBetweenReportEditingPage = TimeSpan.FromSeconds(30);
    public static readonly TimeSpan OtherUserEditStaleAfter = TimeSpan.FromMinutes(9);

    public static readonly TimeSpan NotFoundPageCacheTime = TimeSpan.FromMinutes(2);
    public static readonly TimeSpan MaxPageCacheTime = TimeSpan.FromDays(14);
    public static readonly TimeSpan PageRedirectCacheTime = TimeSpan.FromHours(2);
}
