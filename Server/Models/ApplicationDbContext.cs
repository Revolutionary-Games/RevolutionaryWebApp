namespace RevolutionaryWebApp.Server.Models;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CdnStatistics;
using Emails;
using Enums;
using Mailboxes;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Pages;
using Services;
using Shared;
using Shared.Models.Enums;
using Shared.Notifications;
using Suggestions;
using Translations;
using Utilities;

public class ApplicationDbContext : DbContext
{
    public ApplicationDbContext(DbContextOptions<ApplicationDbContext> options) : base(options) { }

    // These are automatically initialized by EF, we use null forgiving here to silence warnings
    public DbSet<User> Users { get; set; } = null!;
    public DbSet<UserGroup> UserGroups { get; set; } = null!;
    public DbSet<UserGroupExtraData> UserGroupsExtraData { get; set; } = null!;
    public DbSet<UserContributionCount> UserContributionCounts { get; set; } = null!;
    public DbSet<APIKey> APIKeys { get; set; } = null!;
    public DbSet<Session> Sessions { get; set; } = null!;
    public DbSet<TwoFactorAuthentication> TwoFactorAuthentications { get; set; } = null!;
    public DbSet<AccessKey> AccessKeys { get; set; } = null!;
    public DbSet<DehydratedObject> DehydratedObjects { get; set; } = null!;
    public DbSet<DevBuild> DevBuilds { get; set; } = null!;
    public DbSet<LauncherLink> LauncherLinks { get; set; } = null!;
    public DbSet<LfsObject> LfsObjects { get; set; } = null!;
    public DbSet<LfsProject> LfsProjects { get; set; } = null!;
    public DbSet<PatreonSettings> PatreonSettings { get; set; } = null!;
    public DbSet<Patron> Patrons { get; set; } = null!;
    public DbSet<ProjectGitFile> ProjectGitFiles { get; set; } = null!;
    public DbSet<StorageFile> StorageFiles { get; set; } = null!;
    public DbSet<StorageItem> StorageItems { get; set; } = null!;
    public DbSet<StorageItemDeleteInfo> StorageItemDeleteInfos { get; set; } = null!;
    public DbSet<StorageItemVersion> StorageItemVersions { get; set; } = null!;
    public DbSet<RedeemableCode> RedeemableCodes { get; set; } = null!;
    public DbSet<AdminAction> AdminActions { get; set; } = null!;
    public DbSet<LogEntry> LogEntries { get; set; } = null!;
    public DbSet<ActionLogEntry> ActionLogEntries { get; set; } = null!;
    public DbSet<GithubWebhook> GithubWebhooks { get; set; } = null!;
    public DbSet<GithubToken> GithubTokens { get; set; } = null!;
    public DbSet<CiProject> CiProjects { get; set; } = null!;
    public DbSet<CiSecret> CiSecrets { get; set; } = null!;
    public DbSet<CiBuild> CiBuilds { get; set; } = null!;
    public DbSet<CiJob> CiJobs { get; set; } = null!;
    public DbSet<CiJobArtifact> CiJobArtifacts { get; set; } = null!;
    public DbSet<CiJobOutputSection> CiJobOutputSections { get; set; } = null!;

    public DbSet<RemoteRunner> RemoteRunners { get; set; } = null!;
    public DbSet<ControlledServer> ControlledServers { get; set; } = null!;

    public DbSet<Cla> Clas { get; set; } = null!;
    public DbSet<ClaSignature> ClaSignatures { get; set; } = null!;
    public DbSet<Meeting> Meetings { get; set; } = null!;
    public DbSet<MeetingMember> MeetingMembers { get; set; } = null!;
    public DbSet<MeetingPoll> MeetingPolls { get; set; } = null!;
    public DbSet<MeetingPollVote> MeetingPollVotes { get; set; } = null!;
    public DbSet<MeetingPollVotingRecord> MeetingPollVotingRecords { get; set; } = null!;
    public DbSet<InProgressClaSignature> InProgressClaSignatures { get; set; } = null!;
    public DbSet<InProgressMultipartUpload> InProgressMultipartUploads { get; set; } = null!;
    public DbSet<GithubAutoComment> GithubAutoComments { get; set; } = null!;
    public DbSet<GithubPullRequest> GithubPullRequests { get; set; } = null!;
    public DbSet<SentBulkEmail> SentBulkEmails { get; set; } = null!;
    public DbSet<CrashReport> CrashReports { get; set; } = null!;
    public DbSet<StackwalkTask> StackwalkTasks { get; set; } = null!;
    public DbSet<DebugSymbol> DebugSymbols { get; set; } = null!;
    public DbSet<Backup> Backups { get; set; } = null!;
    public DbSet<BackupRunStatus> BackupRunStatuses { get; set; } = null!;
    public DbSet<AssociationMember> AssociationMembers { get; set; } = null!;
    public DbSet<GlobalDiscordBotCommand> GlobalDiscordBotCommands { get; set; } = null!;
    public DbSet<WatchedKeyword> WatchedKeywords { get; set; } = null!;
    public DbSet<RepoForReleaseStats> ReposForReleaseStats { get; set; } = null!;
    public DbSet<Feed> Feeds { get; set; } = null!;
    public DbSet<FeedDiscordWebhook> FeedDiscordWebhooks { get; set; } = null!;
    public DbSet<SeenFeedItem> SeenFeedItems { get; set; } = null!;
    public DbSet<CombinedFeed> CombinedFeeds { get; set; } = null!;
    public DbSet<LauncherDownloadMirror> LauncherDownloadMirrors { get; set; } = null!;
    public DbSet<LauncherLauncherVersion> LauncherLauncherVersions { get; set; } = null!;
    public DbSet<LauncherVersionAutoUpdateChannel> LauncherVersionAutoUpdateChannels { get; set; } = null!;
    public DbSet<LauncherVersionDownload> LauncherVersionDownloads { get; set; } = null!;
    public DbSet<LauncherThriveVersion> LauncherThriveVersions { get; set; } = null!;
    public DbSet<LauncherThriveVersionPlatform> LauncherThriveVersionPlatforms { get; set; } = null!;
    public DbSet<LauncherThriveVersionDownload> LauncherThriveVersionDownloads { get; set; } = null!;
    public DbSet<ExecutedMaintenanceOperation> ExecutedMaintenanceOperations { get; set; } = null!;
    public DbSet<DeletedResourceStats> DeletedResourceStats { get; set; } = null!;
    public DbSet<PrecompiledObject> PrecompiledObjects { get; set; } = null!;
    public DbSet<PrecompiledObjectVersion> PrecompiledObjectVersions { get; set; } = null!;
    public DbSet<VersionedPage> VersionedPages { get; set; } = null!;
    public DbSet<WikiCategory> WikiCategories { get; set; } = null!;
    public DbSet<PageVersion> PageVersions { get; set; } = null!;
    public DbSet<PageEditSuggestion> PageEditSuggestions { get; set; } = null!;
    public DbSet<MediaFolder> MediaFolders { get; set; } = null!;
    public DbSet<MediaFolderAccessRule> MediaFolderAccessRules { get; set; } = null!;
    public DbSet<MediaFile> MediaFiles { get; set; } = null!;
    public DbSet<MediaFileUsage> MediaFileUsages { get; set; } = null!;
    public DbSet<SiteLayoutPart> SiteLayoutParts { get; set; } = null!;
    public DbSet<PageRedirect> PageRedirects { get; set; } = null!;
    public DbSet<WikiRedirect> WikiRedirects { get; set; } = null!;
    public DbSet<UserEmailPreferences> UserEmailPreferences { get; set; } = null!;
    public DbSet<DirectEmailPreferences> DirectEmailPreferences { get; set; } = null!;
    public DbSet<Mailbox> Mailboxes { get; set; } = null!;
    public DbSet<MailboxGrant> MailboxGrants { get; set; } = null!;
    public DbSet<MailboxFolder> MailboxFolders { get; set; } = null!;
    public DbSet<MailboxMessage> MailboxMessages { get; set; } = null!;
    public DbSet<MailboxDelivery> MailboxDeliveries { get; set; } = null!;
    public DbSet<MailboxSendQuota> MailboxSendQuotas { get; set; } = null!;
    public DbSet<EmailBounce> EmailBounces { get; set; } = null!;
    public DbSet<PendingUserSignup> PendingUserSignups { get; set; } = null!;
    public DbSet<TranslationProject> TranslationProjects { get; set; } = null!;
    public DbSet<TranslationProjectLanguage> TranslationProjectLanguages { get; set; } = null!;
    public DbSet<TranslationUnit> TranslationUnits { get; set; } = null!;
    public DbSet<TranslationValue> TranslationValues { get; set; } = null!;
    public DbSet<TranslationChange> TranslationChanges { get; set; } = null!;
    public DbSet<TranslationProblem> TranslationProblems { get; set; } = null!;
    public DbSet<TranslationComment> TranslationComments { get; set; } = null!;
    public DbSet<TranslationSuggestion> TranslationSuggestions { get; set; } = null!;
    public DbSet<TranslationSuggestionVote> TranslationSuggestionVotes { get; set; } = null!;
    public DbSet<TranslationDictionary> TranslationDictionaries { get; set; } = null!;
    public DbSet<DictionaryTerm> DictionaryTerms { get; set; } = null!;
    public DbSet<DictionaryLanguageTerm> DictionaryLanguageTerms { get; set; } = null!;
    public DbSet<DictionaryTermTranslation> DictionaryTermTranslations { get; set; } = null!;
    public DbSet<DictionaryTermRequest> DictionaryTermRequests { get; set; } = null!;
    public DbSet<TranslationSubscription> TranslationSubscriptions { get; set; } = null!;
    public DbSet<ModerationUploadDeletion> ModerationUploadDeletions { get; set; } = null!;
    public DbSet<ModerationRevision> ModerationRevisions { get; set; } = null!;
    public DbSet<PendingUserModeration> PendingUserModeration { get; set; } = null!;

    public DbSet<UserReport> UserReports { get; set; } = null!;
    public DbSet<UserReportNote> UserReportNotes { get; set; } = null!;
    public DbSet<RegistrationBlock> RegistrationBlocks { get; set; } = null!;

    public DbSet<UserNotification> UserNotifications { get; set; } = null!;
    public DbSet<TranslationSyncRun> TranslationSyncRuns { get; set; } = null!;
    public DbSet<TranslationPullRequest> TranslationPullRequests { get; set; } = null!;
    public DbSet<TranslationImportConflict> TranslationImportConflicts { get; set; } = null!;

    public DbSet<CdnLogFetchState> CdnLogFetchStates { get; set; } = null!;
    public DbSet<CdnRequestLog> CdnRequestLogs { get; set; } = null!;
    public DbSet<CdnUserAgent> CdnUserAgents { get; set; } = null!;
    public DbSet<CdnNetwork> CdnNetworks { get; set; } = null!;
    public DbSet<CdnVisitorSalt> CdnVisitorSalts { get; set; } = null!;
    public DbSet<WebsiteDailyStats> WebsiteDailyStats { get; set; } = null!;
    public DbSet<WebsiteMonthlyStats> WebsiteMonthlyStats { get; set; } = null!;
    public DbSet<WebsiteHourlyStats> WebsiteHourlyStats { get; set; } = null!;
    public DbSet<WebsiteDailyDimensionStat> WebsiteDailyDimensionStats { get; set; } = null!;
    public DbSet<WebsiteMonthlyDimensionStat> WebsiteMonthlyDimensionStats { get; set; } = null!;
    public DbSet<PageDailyViews> PageDailyViews { get; set; } = null!;
    public DbSet<DownloadAbuseAlert> DownloadAbuseAlerts { get; set; } = null!;

    public DbSet<Suggestion> Suggestions { get; set; } = null!;
    public DbSet<SuggestionVote> SuggestionVotes { get; set; } = null!;
    public DbSet<SuggestionTag> SuggestionTags { get; set; } = null!;
    public DbSet<SuggestionComment> SuggestionComments { get; set; } = null!;
    public DbSet<SuggestionCommentReaction> SuggestionCommentReactions { get; set; } = null!;
    public DbSet<SuggestionSubscription> SuggestionSubscriptions { get; set; } = null!;
    public DbSet<SuggestionSettings> SuggestionSettings { get; set; } = null!;

    /// <summary>
    ///   If non-null, this will be used to send model update notifications on save
    /// </summary>
    public IModelUpdateNotificationSender? AutoSendNotifications { get; set; }

    public bool SuppressModerationJournal { get; set; }

    /// <summary>
    ///   Applies the warning configuration shared by all registrations of this context. This can't be done in
    ///   OnConfiguring as that is not allowed with context pooling.
    /// </summary>
    public static DbContextOptionsBuilder ConfigureWarnings(DbContextOptionsBuilder optionsBuilder)
    {
        // NpgsqlTsVector implements IReadOnlyList<Lexeme>, so EF considers the generated full text search columns
        // to be accidental scalar mappings of collections. They are intentionally single tsvector columns.
        return optionsBuilder.ConfigureWarnings(warnings =>
            warnings.Ignore(CoreEventId.AccidentalScalarCollection));
    }

    public override int SaveChanges()
    {
        ModerationRevisionJournal.Record(this).GetAwaiter().GetResult();

        var notificationsToSend = RunPreSaveChecks();

        var result = base.SaveChanges();

        SendUpdateNotifications(notificationsToSend).Wait();

        return result;
    }

    public override async Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        await ModerationRevisionJournal.Record(this);

        // Run pre-save validations and build notifications before saving
        var notificationsToSend = RunPreSaveChecks();

        var result = await base.SaveChangesAsync(cancellationToken);

        await SendUpdateNotifications(notificationsToSend);

        return result;
    }

    public List<Tuple<SerializedNotification, string>>? RunPreSaveChecks()
    {
        var changedEntities = ChangeTracker
            .Entries()
            .Where(e => e.State is EntityState.Added or EntityState.Modified or EntityState.Deleted).ToList();

        foreach (var entry in changedEntities)
        {
            if (entry.State != EntityState.Added && entry.State != EntityState.Modified)
                continue;

            // This is here as otherwise we would need a helper method for creating notices that does the custom
            // handling for the batchable types.
            if (entry.State == EntityState.Added && entry.Entity is UserNotification notification)
                UserNotificationBatching.Prepare(notification);

            if (entry.Entity is IContainsHashedLookUps containsHashedLookUps)
            {
                containsHashedLookUps.ComputeHashedLookUpValues();
            }
        }

        // TODO: do we want to run the validations here?
        // var errors = new List<ValidationResult>();
        // foreach (var e in changedEntities)
        // {
        //     Validator.TryValidateObject(
        //         e.Entity, new ValidationContext(e.Entity), errors, true);
        // }

        var notifications = AutoSendNotifications;

        if (notifications == null)
            return null;

        // Build notifications
        var notificationsToSend = new List<Tuple<SerializedNotification, string>>();

        foreach (var entry in changedEntities)
        {
            if (entry.Entity is IUpdateNotifications notifiable)
            {
                bool previousSoftDeleted = false;

                if (notifiable.UsesSoftDelete)
                    previousSoftDeleted = (bool)entry.OriginalValues[AppInfo.SoftDeleteAttribute]!;

                // This is a bit unclean, but the translation project needs access to the full entity state here to
                // generate notifications
                if (entry.Entity is TranslationProject translationProject)
                {
                    notificationsToSend.AddRange(translationProject.GetNotificationsForEntry(entry));
                }
                else
                {
                    notificationsToSend.AddRange(notifications.OnChangesDetected(entry.State, notifiable,
                        previousSoftDeleted));
                }
            }
        }

        return notificationsToSend;
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        TranslationModelConfiguration.Configure(modelBuilder);
        SuggestionModelConfiguration.Configure(modelBuilder, Database.IsNpgsql());

        modelBuilder.Entity<UserNotification>(entity =>
        {
            entity.HasKey(notification => new { notification.UserId, notification.Id });
            entity.Property(notification => notification.Id).ValueGeneratedOnAdd();
            entity.Property(notification => notification.CombinedCount).HasDefaultValue(1);
            entity.HasIndex(notification => new { notification.UserId, notification.DeduplicationKey }).IsUnique();
            entity.HasIndex(notification => new
            {
                notification.UserId, notification.ReadAt, notification.CreatedAt,
            });

            // Inbox status only counts unread notifications that are not combined into another item.
            entity.HasIndex(notification => notification.UserId)
                .HasFilter("read_at IS NULL AND combined_into_id IS NULL");

            // Match the inbox ordering, including its tie-breaker for notifications created at the same time.
            entity.HasIndex(notification => new { notification.UserId, notification.CreatedAt, notification.Id })
                .IsDescending(false, true, true)
                .HasFilter("combined_into_id IS NULL");
            entity.HasIndex(notification => new { notification.CreatedAt, notification.Type })
                .HasFilter("read_at IS NULL AND combined_into_id IS NULL AND email_sent_at IS NULL");
            entity.HasOne(notification => notification.CombinedInto).WithMany()
                .HasForeignKey(notification => new { notification.UserId, notification.CombinedIntoId })
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(notification => notification.User).WithMany(user => user.Notifications)
                .HasForeignKey(notification => notification.UserId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.HasAnnotation("Relational:Collation", "en_GB.UTF-8");
        modelBuilder.UseIdentityColumns();
        modelBuilder.UseDatabaseTemplate("template0");

        // Need to manually specify defaults as the auto generation doesn't seem to work with postgresql in EF
        // And also set more sensible on delete behaviours

        modelBuilder.Entity<DehydratedObject>(entity =>
        {
            entity.Property(e => e.Id).UseHiLo("dehydrated_objects_hilo");

            entity.HasOne(d => d.StorageItem)
                .WithMany(p => p.DehydratedObjects).OnDelete(DeleteBehavior.Restrict);

            entity.HasMany(p => p.DevBuilds).WithMany(p => p.DehydratedObjects)
                .UsingEntity(j => j.ToTable("dehydrated_objects_dev_builds"));
        });

        modelBuilder.Entity<DevBuild>(entity =>
        {
            // Seems like adding custom validation on a property requires this to mark it as nullable
            entity.Property(e => e.Description).IsRequired(false);

            entity.HasOne(d => d.StorageItem)
                .WithMany(p => p.DevBuilds).OnDelete(DeleteBehavior.Restrict);

            entity.HasOne(d => d.VerifiedBy)
                .WithMany(p => p.DevBuilds).OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<LauncherLink>(entity =>
        {
            entity.HasOne(d => d.User)
                .WithMany(p => p.LauncherLinks).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<LfsObject>(entity =>
        {
            entity.Property(e => e.Id).UseHiLo("lfs_objects_hilo");

            entity.HasOne(d => d.LfsProject)
                .WithMany(p => p.LfsObjects).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<LfsProject>(entity =>
        {
            entity.Property(e => e.BranchToBuildFileTreeFor).HasDefaultValue("master");
        });

        modelBuilder.Entity<UserEmailPreferences>(entity =>
        {
            entity.HasOne(d => d.User)
                .WithOne(p => p.EmailPreferences)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<UserReport>(entity =>
        {
            entity.HasOne(report => report.ReporterUser).WithMany().HasForeignKey(report => report.ReporterUserId)
                .OnDelete(DeleteBehavior.SetNull);
            entity.HasOne(report => report.TargetUser).WithMany().HasForeignKey(report => report.TargetUserId)
                .OnDelete(DeleteBehavior.SetNull);
            entity.HasOne(report => report.ResolvedByUser).WithMany().HasForeignKey(report => report.ResolvedByUserId)
                .OnDelete(DeleteBehavior.SetNull);
        });
        modelBuilder.Entity<UserReportNote>(entity =>
        {
            entity.HasOne(note => note.Report).WithMany(report => report.Notes).HasForeignKey(note => note.ReportId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(note => note.AuthorUser).WithMany().HasForeignKey(note => note.AuthorUserId)
                .OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<ModerationRevision>().HasOne(revision => revision.User).WithMany()
            .HasForeignKey(revision => revision.UserId).OnDelete(DeleteBehavior.SetNull);

        modelBuilder.Entity<PendingUserModeration>(entity =>
        {
            entity.HasOne(action => action.TargetUser).WithMany().HasForeignKey(action => action.TargetUserId)
                .OnDelete(DeleteBehavior.SetNull);
            entity.HasOne(action => action.ActorUser).WithMany().HasForeignKey(action => action.ActorUserId)
                .OnDelete(DeleteBehavior.SetNull);
            entity.HasOne(action => action.Report).WithMany().HasForeignKey(action => action.ReportId)
                .OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<RegistrationBlock>(entity =>
        {
            entity.HasOne(block => block.TargetUser).WithMany().HasForeignKey(block => block.TargetUserId)
                .OnDelete(DeleteBehavior.SetNull);
            entity.HasOne(block => block.ModerationAction).WithMany().HasForeignKey(block => block.ModerationActionId)
                .OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<UserContributionCount>(entity =>
        {
            entity.HasOne(d => d.User)
                .WithOne(p => p.ContributionCount).HasForeignKey<UserContributionCount>(count => count.UserId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<DirectEmailPreferences>(_ => { });

        // Email bounces
        modelBuilder.Entity<EmailBounce>(entity =>
        {
            entity.Property(e => e.BackoffWeeks).HasDefaultValue(0);
            entity.Property(e => e.DisabledBySystem).HasDefaultValue(false);
        });

        modelBuilder.Entity<Mailbox>(entity =>
        {
            entity.Property(e => e.Name).IsRequired();

            // Seed the default system mailbox used for notifications replies
            entity.HasData(new Mailbox("NotificationsReply")
            {
                Id = 1,
                Username = null,
                Password = null,
            });
        });

        modelBuilder.Entity<MailboxMessage>(entity =>
        {
            entity.HasOne(message => message.Folder).WithMany().HasForeignKey(message => message.FolderId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(message => message.PendingMoveFolder).WithMany()
                .HasForeignKey(message => message.PendingMoveFolderId).OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<MailboxDelivery>(entity =>
        {
            entity.HasOne(delivery => delivery.RequestedBy).WithMany().OnDelete(DeleteBehavior.SetNull);
            entity.HasOne(delivery => delivery.AttemptBy).WithMany().OnDelete(DeleteBehavior.SetNull);
        });

        // modelBuilder.Entity<PatreonSettings>(entity => { });

        // modelBuilder.Entity<Patron>(entity => { });

        modelBuilder.Entity<ProjectGitFile>(entity =>
        {
            entity.Property(e => e.Id).UseHiLo("project_git_files_hilo");

            entity.HasOne(d => d.LfsProject)
                .WithMany(p => p.ProjectGitFiles).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<StorageFile>(entity => { entity.Property(e => e.Id).UseHiLo("storage_files_hilo"); });

        modelBuilder.Entity<StorageItem>(entity =>
        {
            entity.Property(e => e.Id).UseHiLo("storage_items_hilo");

            entity.HasIndex(e => e.Name, "index_storage_items_on_name")
                .IsUnique()
                .HasFilter("(parent_id IS NULL)");

            entity.HasOne(d => d.Owner)
                .WithMany(p => p.StorageItems).OnDelete(DeleteBehavior.SetNull);

            entity.HasOne(d => d.LastModifiedBy)
                .WithMany(p => p.LastModifiedStorageItems).OnDelete(DeleteBehavior.SetNull);

            entity.HasOne(d => d.Parent)
                .WithMany(p => p.Children)
                .HasForeignKey(d => d.ParentId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<StorageItemDeleteInfo>(entity =>
        {
            entity.HasOne(d => d.StorageItem)
                .WithOne(p => p.DeleteInfo).OnDelete(DeleteBehavior.Cascade);

            entity.HasOne(p => p.OriginalFolder)
                .WithMany(d => d.OriginalFolderOfDeleted).OnDelete(DeleteBehavior.SetNull);

            entity.HasOne(d => d.OriginalFolderOwner)
                .WithMany(p => p.OwnerOfOriginalFolderOfDeleted).OnDelete(DeleteBehavior.SetNull);

            entity.HasOne(d => d.DeletedBy)
                .WithMany(p => p.DeleterOfFile).OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<StorageItemVersion>(entity =>
        {
            entity.Property(e => e.Id).UseHiLo("storage_item_versions_hilo");

            entity.HasOne(d => d.StorageFile)
                .WithMany(p => p.StorageItemVersions).OnDelete(DeleteBehavior.Cascade);

            entity.HasOne(d => d.StorageItem)
                .WithMany(p => p.StorageItemVersions).OnDelete(DeleteBehavior.Restrict);

            entity.HasOne(d => d.UploadedBy)
                .WithMany(p => p.UploadedStorageItemVersions).OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<User>(entity =>
        {
            entity.ToTable("users");

            entity.Property(e => e.Email).IsRequired();
            entity.Property(e => e.LfsToken).IsRequired(false);
            entity.Property(e => e.LauncherLinkCode).IsRequired(false);

            entity.Property(e => e.UserName).HasColumnName("name").IsRequired();

            entity.Property(e => e.SuspendedManually).HasDefaultValue(false);
        });

        modelBuilder.Entity<APIKey>(entity =>
        {
            entity.HasOne(k => k.User).WithMany(u => u.APIKeys)
                .HasForeignKey(k => k.UserId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<UserGroup>(entity =>
        {
            entity.ToTable(t => t.HasCheckConstraint("id_validity_check",
                $"id > 0 AND id != {(int)GroupType.SystemOnly} AND id != {(int)GroupType.Custom} " +
                $"AND id != {(int)GroupType.User}"));

            entity.HasMany(d => d.Members).WithMany(p => p.Groups);

            var defaultGroups = new List<UserGroup>();

            foreach (var enumValue in Enum.GetValues<GroupType>())
            {
                // Certain groups never have an associated model
                if (enumValue is GroupType.NotLoggedIn or GroupType.SystemOnly or GroupType.User or GroupType.Max
                    or GroupType.Custom)
                {
                    continue;
                }

                defaultGroups.Add(new UserGroup(enumValue, enumValue.ToString()));
            }

            entity.HasData(defaultGroups);
        });

        modelBuilder.Entity<UserGroupExtraData>(entity =>
        {
            entity.HasOne(d => d.Group).WithOne(p => p.ExtraData).OnDelete(DeleteBehavior.Cascade)
                .HasForeignKey<UserGroupExtraData>(d => d.GroupId).HasPrincipalKey<UserGroup>(p => p.Id);

            var now = DateTime.UtcNow;

            var defaultExtraData = new List<UserGroupExtraData>();

            foreach (var enumValue in Enum.GetValues<GroupType>())
            {
                // See above in the model setup which this needs to match
                if (enumValue is GroupType.NotLoggedIn or GroupType.SystemOnly or GroupType.User or GroupType.Max
                    or GroupType.Custom)
                {
                    continue;
                }

                var data = new UserGroupExtraData(enumValue, now, now)
                {
                    CustomDescription = "Inbuilt group, cannot be modified",

                    // Need to set a specific time to ensure DB migrations don't update this
                    CreatedAt = new DateTime(2023, 4, 2, 16, 4, 31, 355, DateTimeKind.Utc).AddTicks(4672),
                };

                data.UpdatedAt = data.CreatedAt;

                defaultExtraData.Add(data);
            }

            entity.HasData(defaultExtraData);
        });

        modelBuilder.Entity<Session>(entity =>
        {
            entity.HasOne(d => d.User).WithMany(p => p.Sessions).OnDelete(DeleteBehavior.Cascade);

            entity.HasOne<User>().WithMany().HasForeignKey(s => s.PendingTwoFactorUserId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.Property(e => e.StartedAt).HasDefaultValueSql("timezone('utc', now())");
        });

        modelBuilder.Entity<TwoFactorAuthentication>(entity =>
        {
            entity.HasOne(t => t.User).WithOne(u => u.TwoFactorAuthentication)
                .HasForeignKey<TwoFactorAuthentication>(t => t.UserId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<RedeemableCode>(entity =>
        {
            entity.Property(e => e.CreatedAt).HasDefaultValueSql("timezone('utc', now())");
            entity.Property(e => e.MultiUse).HasDefaultValue(false);
            entity.Property(e => e.MultiUse).HasDefaultValue(false);
            entity.Property(e => e.Uses).HasDefaultValue(0);
        });

        modelBuilder.Entity<LogEntry>(entity =>
        {
            entity.HasOne(d => d.TargetUser).WithMany(p => p.TargetedInLogs).OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<AdminAction>(entity =>
        {
            entity.HasOne(d => d.TargetUser).WithMany(p => p.TargetedByAdminActions)
                .OnDelete(DeleteBehavior.SetNull);
            entity.HasOne(d => d.PerformedBy).WithMany(p => p.PerformedAdminActions)
                .OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<ActionLogEntry>(entity =>
        {
            entity.HasOne(d => d.PerformedBy).WithMany(p => p.PerformedActions)
                .OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<CiProject>(entity =>
        {
            entity.HasMany(p => p.CiBuilds).WithOne(d => d.CiProject)
                .OnDelete(DeleteBehavior.Restrict);

            entity.HasMany(p => p.CiSecrets).WithOne(d => d.CiProject)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<CiSecret>(entity =>
        {
            entity.HasKey(nameof(CiSecret.CiProjectId), nameof(CiSecret.CiSecretId));
        });

        modelBuilder.Entity<CiBuild>(entity =>
        {
            entity.HasKey(nameof(CiBuild.CiProjectId), nameof(CiBuild.CiBuildId));

            entity.Property(e => e.CreatedAt).HasDefaultValueSql("timezone('utc', now())");

            entity.HasMany(p => p.CiJobs).WithOne(d => d.Build)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<CiJob>(entity =>
        {
            entity.HasKey(nameof(CiJob.CiProjectId), nameof(CiJob.CiBuildId), nameof(CiJob.CiJobId));

            entity.HasMany(p => p.CiJobArtifacts).WithOne(d => d.Job)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasMany(p => p.CiJobOutputSections).WithOne(d => d.Job)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasOne(d => d.ReservedByRunner).WithOne(p => p.ReservedJob).OnDelete(DeleteBehavior.SetNull);

            entity.Property(e => e.CreatedAt).HasDefaultValueSql("timezone('utc', now())");

            // Try to force this to be allowed to be null
            entity.Property(e => e.CacheSettingsJson).IsRequired(false).HasDefaultValue(null);
        });

        modelBuilder.Entity<CiJobArtifact>(entity =>
        {
            entity.HasKey(nameof(CiJobArtifact.CiProjectId), nameof(CiJobArtifact.CiBuildId),
                nameof(CiJobArtifact.CiJobId), nameof(CiJobArtifact.CiJobArtifactId));
            entity.HasOne(d => d.StorageItem).WithMany(p => p.CiJobArtifacts)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<CiJobOutputSection>(entity =>
        {
            entity.HasKey(nameof(CiJobOutputSection.CiProjectId), nameof(CiJobOutputSection.CiBuildId),
                nameof(CiJobOutputSection.CiJobId), nameof(CiJobOutputSection.CiJobOutputSectionId));

            entity.Property(e => e.StartedAt).HasDefaultValueSql("timezone('utc', now())");
        });

        modelBuilder.Entity<ControlledServer>(entity => { entity.Property(e => e.UsedDiskSpace).HasDefaultValue(-1); });

        modelBuilder.Entity<Cla>(entity =>
        {
            entity.HasMany(p => p.Signatures).WithOne(d => d.Cla).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<ClaSignature>(entity =>
        {
            entity.HasOne(d => d.User)
                .WithMany(p => p.ClaSignatures).OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<Meeting>(entity =>
        {
            entity.HasOne(d => d.Owner)
                .WithMany(p => p.OwnerOfMeetings).OnDelete(DeleteBehavior.SetNull);
            entity.HasOne(d => d.Secretary)
                .WithMany(p => p.SecretaryOfMeetings).OnDelete(DeleteBehavior.SetNull);
            entity.HasOne(d => d.Chairman)
                .WithMany(p => p.ChairmanOfMeetings).OnDelete(DeleteBehavior.SetNull);
            entity.HasMany(p => p.MeetingMembers)
                .WithOne(d => d.Meeting).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<MeetingMember>(entity =>
        {
            entity.HasKey(nameof(MeetingMember.MeetingId), nameof(MeetingMember.UserId));
            entity.HasOne(d => d.User)
                .WithMany(p => p.MemberOfMeetings).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<MeetingPoll>(entity =>
        {
            entity.HasKey(nameof(MeetingPoll.MeetingId), nameof(MeetingPoll.PollId));

            entity.HasOne(p => p.Meeting)
                .WithMany(d => d.MeetingPolls).OnDelete(DeleteBehavior.Cascade);
            entity.HasMany(p => p.Votes)
                .WithOne(d => d.Poll).OnDelete(DeleteBehavior.Cascade)
                .HasForeignKey(nameof(MeetingPollVote.MeetingId), nameof(MeetingPollVote.PollId));
            entity.HasMany(p => p.VotingRecords)
                .WithOne(d => d.Poll).OnDelete(DeleteBehavior.Cascade)
                .HasForeignKey(nameof(MeetingPollVotingRecord.MeetingId), nameof(MeetingPollVotingRecord.PollId));

            entity.HasOne(p => p.ManuallyClosedBy)
                .WithMany(d => d.ManuallyClosedPolls).OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<MeetingPollVote>(entity =>
        {
            entity.HasOne(d => d.Meeting)
                .WithMany(p => p.MeetingPollVotes).OnDelete(DeleteBehavior.Cascade);

            entity.HasOne(d => d.Meeting)
                .WithMany(p => p.MeetingPollVotes).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<MeetingPollVotingRecord>(entity =>
        {
            entity.HasKey(nameof(MeetingPollVotingRecord.MeetingId), nameof(MeetingPollVotingRecord.PollId),
                nameof(MeetingPollVotingRecord.UserId));

            entity.HasOne(d => d.Meeting)
                .WithMany(p => p.MeetingPollVotingRecords).OnDelete(DeleteBehavior.Cascade);

            entity.HasOne(d => d.User)
                .WithMany(p => p.VotedInPollsRecords).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<InProgressClaSignature>(entity =>
        {
            entity.HasOne(d => d.Session)
                .WithOne(p => p.InProgressClaSignature).OnDelete(DeleteBehavior.Cascade);

            entity.HasOne(d => d.Cla).WithMany(p => p.InProgressSignatures).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<GithubAutoComment>(entity =>
        {
            entity.HasMany(d => d.PostedOnPullRequests).WithMany(p => p.AutoComments);
        });

        modelBuilder.Entity<SentBulkEmail>(entity =>
        {
            entity.HasOne(d => d.SentBy).WithMany(p => p.SentBulkEmails).OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<CrashReport>(entity =>
        {
            entity.HasOne(d => d.DescriptionLastEditedBy).WithMany(p => p.LastEditedCrashReportDescriptions)
                .OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<DebugSymbol>(entity =>
        {
            entity.HasOne(d => d.StoredInItem).WithMany(p => p.DebugSymbols).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(d => d.CreatedBy).WithMany(p => p.CreatedDebugSymbols).OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<AssociationMember>(entity =>
        {
            entity.HasOne(d => d.User).WithOne(p => p.AssociationMember).OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<Feed>(entity =>
        {
            entity.HasMany(p => p.SeenFeedItems).WithOne(d => d.Feed).OnDelete(DeleteBehavior.Cascade);
            entity.HasMany(p => p.DiscordWebhooks).WithOne(d => d.Feed).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<FeedDiscordWebhook>(entity =>
        {
            entity.HasKey(nameof(FeedDiscordWebhook.FeedId), nameof(FeedDiscordWebhook.WebhookUrl));
        });

        modelBuilder.Entity<SeenFeedItem>(entity =>
        {
            entity.HasKey(nameof(SeenFeedItem.FeedId), nameof(SeenFeedItem.ItemIdentifier));
        });

        modelBuilder.Entity<CombinedFeed>(entity =>
        {
            entity.HasMany(d => d.CombinedFromFeeds).WithMany(p => p.CombinedInto);
        });

        // Start of launcher info models, first the mirrors
        modelBuilder.Entity<LauncherDownloadMirror>(entity =>
        {
            entity.HasMany(p => p.LauncherVersionDownloads).WithOne(d => d.Mirror)
                .OnDelete(DeleteBehavior.Restrict);

            entity.HasMany(p => p.ThriveVersionDownloads).WithOne(d => d.Mirror)
                .OnDelete(DeleteBehavior.Restrict);
        });

        // Launcher downloads
        modelBuilder.Entity<LauncherLauncherVersion>(entity =>
        {
            entity.HasMany(p => p.AutoUpdateDownloads).WithOne(d => d.Version).OnDelete(DeleteBehavior.Cascade);

            // Ensures only one true value can exist
            entity.HasIndex(e => e.Latest)
                .IsUnique()
                .HasFilter("(latest IS TRUE)");
        });

        modelBuilder.Entity<LauncherVersionAutoUpdateChannel>(entity =>
        {
            entity.HasKey(nameof(LauncherVersionAutoUpdateChannel.VersionId),
                nameof(LauncherVersionAutoUpdateChannel.Channel));

            entity.HasMany(p => p.Mirrors).WithOne(d => d.UpdateChannel)
                .HasForeignKey(nameof(LauncherVersionDownload.VersionId), nameof(LauncherVersionDownload.Channel))
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<LauncherVersionDownload>(entity =>
        {
            entity.HasKey(nameof(LauncherVersionDownload.VersionId),
                nameof(LauncherVersionDownload.Channel), nameof(LauncherVersionDownload.MirrorId));
        });

        // Thrive downloads
        modelBuilder.Entity<LauncherThriveVersion>(entity =>
        {
            entity.HasMany(p => p.Platforms).WithOne(d => d.Version).OnDelete(DeleteBehavior.Cascade);

            entity.HasIndex(e => new { e.Stable, e.Latest })
                .IsUnique()
                .HasFilter("(latest IS TRUE)");
        });

        modelBuilder.Entity<LauncherThriveVersionPlatform>(entity =>
        {
            entity.HasKey(nameof(LauncherThriveVersionPlatform.VersionId),
                nameof(LauncherThriveVersionPlatform.Platform));

            entity.HasMany(p => p.Mirrors).WithOne(d => d.PartOfPlatform)
                .HasForeignKey(nameof(LauncherThriveVersionDownload.VersionId),
                    nameof(LauncherThriveVersionDownload.Platform)).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<LauncherThriveVersionDownload>(entity =>
        {
            entity.HasKey(nameof(LauncherThriveVersionDownload.VersionId),
                nameof(LauncherThriveVersionDownload.Platform), nameof(LauncherThriveVersionDownload.MirrorId));
        });

        modelBuilder.Entity<ExecutedMaintenanceOperation>(entity =>
        {
            entity.HasOne(d => d.PerformedBy).WithMany(p => p.ExecutedMaintenanceOperations)
                .OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<PrecompiledObject>(entity =>
        {
            entity.HasMany(p => p.Versions).WithOne(p => p.OwnedBy)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<PrecompiledObjectVersion>(entity =>
        {
            entity.HasKey(nameof(PrecompiledObjectVersion.OwnedById), nameof(PrecompiledObjectVersion.Version),
                nameof(PrecompiledObjectVersion.Platform), nameof(PrecompiledObjectVersion.Tags));

            entity.HasOne(d => d.StoredInItem).WithMany(p => p.PrecompiledObjectVersions)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(d => d.CreatedBy).WithMany(p => p.CreatedPrecompiledObjects).OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<VersionedPage>(entity =>
        {
            entity.HasOne(d => d.Creator).WithMany(p => p.CreatedPages)
                .OnDelete(DeleteBehavior.SetNull);
            entity.HasOne(d => d.LastEditor).WithMany(p => p.LastEditedPages)
                .OnDelete(DeleteBehavior.SetNull);
            entity.HasOne(p => p.WikiCategory).WithMany().OnDelete(DeleteBehavior.Restrict);

            // Site pages/posts share a namespace. Wiki titles and permalinks are independent.
            entity.HasIndex(p => p.Title, "IX_VersionedPages_Title").IsUnique().HasFilter("type <> 3");
            entity.HasIndex(p => p.Permalink, "IX_VersionedPages_Permalink").IsUnique()
                .HasFilter("type <> 3 AND permalink IS NOT NULL");
            entity.HasIndex(p => p.Title, "IX_VersionedPages_WikiTitle").IsUnique().HasFilter("type = 3");
            entity.HasIndex(p => p.Permalink, "IX_VersionedPages_WikiPermalink").IsUnique()
                .HasFilter("type = 3 AND permalink IS NOT NULL");

            if (Database.IsNpgsql())
            {
                entity.HasGeneratedTsVectorColumn(p => p.WikiSearchVector!, "simple",
                    p => new { p.Title, p.WikiSearchText });
                entity.HasIndex(p => p.WikiSearchVector).HasMethod("GIN").HasFilter("type = 3 AND NOT deleted");
            }
            else
            {
                entity.Ignore(p => p.WikiSearchVector);
            }
        });

        modelBuilder.Entity<WikiCategory>().HasOne(c => c.Parent).WithMany().OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<PageVersion>(entity =>
        {
            entity.HasKey(nameof(PageVersion.PageId), nameof(PageVersion.Version));

            entity.HasOne(d => d.Page).WithMany(p => p.PreviousVersions)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(d => d.EditedBy).WithMany(p => p.CreatedPageVersions).OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<PageEditSuggestion>(entity =>
        {
            entity.HasOne(d => d.Page).WithMany(p => p.EditSuggestions)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(d => d.SuggestedBy).WithMany(p => p.PageEditSuggestions).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<CdnRequestLog>(entity =>
        {
            entity.HasOne(d => d.UserAgent).WithMany(p => p.Requests).HasForeignKey(d => d.UserAgentId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<PageDailyViews>(entity =>
        {
            entity.HasOne(d => d.VersionedPage).WithMany().HasForeignKey(d => d.VersionedPageId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<DownloadAbuseAlert>(entity =>
        {
            entity.HasOne(d => d.User).WithMany().HasForeignKey(d => d.UserId).OnDelete(DeleteBehavior.SetNull);
            entity.HasOne(d => d.AcknowledgedBy).WithMany().HasForeignKey(d => d.AcknowledgedById)
                .OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<MediaFile>(entity =>
        {
            entity.HasOne(d => d.LastModifiedBy).WithMany(p => p.LastModifierOfMediaFiles)
                .OnDelete(DeleteBehavior.SetNull);
            entity.HasOne(d => d.UploadedBy).WithMany(p => p.UploaderOfMediaFiles)
                .OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<MediaFileUsage>(entity =>
        {
            entity.HasKey(nameof(MediaFileUsage.UsedByResource), nameof(MediaFileUsage.Usage),
                nameof(MediaFileUsage.MediaFileGuid));

            entity.HasOne(d => d.MediaFile).WithMany(p => p.Usages).HasForeignKey(d => d.MediaFileGuid)
                .HasPrincipalKey(p => p.GlobalId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<MediaFolder>(entity =>
        {
            entity.HasOne(d => d.LastModifiedBy).WithMany(p => p.LastModifierOfMediaFolders)
                .OnDelete(DeleteBehavior.SetNull);
            entity.HasOne(d => d.OwnedBy).WithMany(p => p.OwnerOfMediaFolders)
                .OnDelete(DeleteBehavior.SetNull);

            entity.HasData(new MediaFolder("Website Parts")
                {
                    Id = MediaFolder.WebsitePartsId,
                    ContentReadAccess = GroupType.Developer,
                    ContentWriteAccess = GroupType.SiteLayoutEditor,
                    SubFolderModifyAccess = GroupType.Admin,
                    FolderModifyAccess = GroupType.SystemOnly,
                    CreatedAt = new DateTime(2024, 8, 4, 19, 0, 0, DateTimeKind.Utc),
                    UpdatedAt = new DateTime(2024, 8, 4, 19, 0, 0, DateTimeKind.Utc),
                },
                new MediaFolder("Website Pages")
                {
                    Id = MediaFolder.WebsitePagesId,
                    ContentReadAccess = GroupType.Developer,
                    ContentWriteAccess = GroupType.SiteLayoutEditor,
                    SubFolderModifyAccess = GroupType.Admin,
                    FolderModifyAccess = GroupType.SystemOnly,
                    CreatedAt = new DateTime(2024, 8, 4, 19, 0, 0, DateTimeKind.Utc),
                    UpdatedAt = new DateTime(2024, 8, 4, 19, 0, 0, DateTimeKind.Utc),
                },
                new MediaFolder("Website Posts")
                {
                    Id = MediaFolder.WebsitePostsId,
                    ContentReadAccess = GroupType.Developer,
                    ContentWriteAccess = GroupType.SiteLayoutEditor,
                    SubFolderModifyAccess = GroupType.Admin,
                    FolderModifyAccess = GroupType.SystemOnly,
                    CreatedAt = new DateTime(2024, 8, 4, 19, 0, 0, DateTimeKind.Utc),
                    UpdatedAt = new DateTime(2024, 8, 4, 19, 0, 0, DateTimeKind.Utc),
                },
                new MediaFolder("Wiki Media")
                {
                    Id = MediaFolder.WikiImagesId,
                    ContentReadAccess = GroupType.Developer,
                    ContentWriteAccess = GroupType.Developer,
                    SubFolderModifyAccess = GroupType.Admin,
                    FolderModifyAccess = GroupType.SystemOnly,
                    CreatedAt = new DateTime(2024, 8, 4, 19, 0, 0, DateTimeKind.Utc),
                    UpdatedAt = new DateTime(2024, 8, 4, 19, 0, 0, DateTimeKind.Utc),
                },
                new MediaFolder("User Avatars")
                {
                    Id = MediaFolder.AvatarsId,
                    ContentReadAccess = GroupType.RestrictedUser,
                    ContentWriteAccess = GroupType.User,
                    SubFolderModifyAccess = GroupType.SystemOnly,
                    FolderModifyAccess = GroupType.SystemOnly,
                    CreatedAt = new DateTime(2024, 8, 4, 19, 0, 0, DateTimeKind.Utc),
                    UpdatedAt = new DateTime(2024, 8, 4, 19, 0, 0, DateTimeKind.Utc),
                },
                new MediaFolder("User Uploads")
                {
                    Id = MediaFolder.UserUploadsId,
                    ContentReadAccess = GroupType.RestrictedUser,
                    ContentWriteAccess = GroupType.User,
                    SubFolderModifyAccess = GroupType.SystemOnly,
                    FolderModifyAccess = GroupType.SystemOnly,
                    CreatedAt = new DateTime(2024, 8, 4, 19, 0, 0, DateTimeKind.Utc),
                    UpdatedAt = new DateTime(2024, 8, 4, 19, 0, 0, DateTimeKind.Utc),
                });
        });

        modelBuilder.Entity<MediaFolderAccessRule>(entity =>
        {
            entity.HasOne(d => d.Folder).WithMany(p => p.AccessRules).HasForeignKey(d => d.FolderId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(d => d.User).WithMany().HasForeignKey(d => d.UserId).OnDelete(DeleteBehavior.Cascade);

            entity.ToTable(t => t.HasCheckConstraint("single_target_check",
                "(\"group\" IS NULL) <> (user_id IS NULL)"));

            // Leave space for seeded rules
            entity.Property(e => e.Id).HasIdentityOptions(startValue: 1000);

            // Developers and wiki editors can equally upload and edit all wiki media
            const MediaFolderPermissions wikiEditPermissions = MediaFolderPermissions.Read |
                MediaFolderPermissions.WriteContent | MediaFolderPermissions.ModifyContent;

            entity.HasData(new MediaFolderAccessRule
                {
                    Id = 1,
                    FolderId = MediaFolder.WikiImagesId,
                    Group = GroupType.WikiEditor,
                    Permissions = wikiEditPermissions,
                    Type = AccessRuleType.Allow,
                },
                new MediaFolderAccessRule
                {
                    Id = 2,
                    FolderId = MediaFolder.WikiImagesId,
                    Group = GroupType.Developer,
                    Permissions = wikiEditPermissions,
                    Type = AccessRuleType.Allow,
                });
        });

        modelBuilder.Entity<SiteLayoutPart>(entity =>
        {
            // This uses restrict as images should not be allowed to be deleted when use by layout parts
            entity.HasOne(d => d.Image).WithMany(p => p.UsedInSiteParts).HasForeignKey(d => d.ImageId)
                .HasPrincipalKey(p => p.GlobalId).OnDelete(DeleteBehavior.Restrict);
        });
    }

    private Task SendUpdateNotifications(List<Tuple<SerializedNotification, string>>? messages)
    {
        var notifications = AutoSendNotifications;

        if (notifications == null || messages == null || messages.Count < 1)
            return Task.CompletedTask;

        return notifications.SendNotifications(messages);
    }
}
