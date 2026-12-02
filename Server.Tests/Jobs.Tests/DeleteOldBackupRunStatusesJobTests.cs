namespace RevolutionaryWebApp.Server.Tests.Jobs.Tests;

using System;
using System.Threading;
using System.Threading.Tasks;
using Fixtures;
using Microsoft.EntityFrameworkCore;
using Server.Jobs.RegularlyScheduled;
using Server.Models;
using Shared;
using Shared.Models;
using TestUtilities.Utilities;
using Xunit;
using Xunit.Abstractions;

public sealed class DeleteOldBackupRunStatusesJobTests : IClassFixture<RealUnitTestDatabaseFixture>, IDisposable
{
    private readonly XunitLogger<DeleteOldBackupRunStatusesJob> logger;
    private readonly RealUnitTestDatabaseFixture fixture;

    public DeleteOldBackupRunStatusesJobTests(RealUnitTestDatabaseFixture fixture, ITestOutputHelper output)
    {
        this.fixture = fixture;
        logger = new XunitLogger<DeleteOldBackupRunStatusesJob>(output);
    }

    [Fact]
    public async Task DeleteOldBackupRunStatusesJob_DeletesOnlyOldStatuses()
    {
        var database = fixture.Database;
        await using var transaction = await database.Database.BeginTransactionAsync();

        var recent = CreateStatus(DateTime.UtcNow - TimeSpan.FromMinutes(30));
        var notYetOld = CreateStatus(DateTime.UtcNow - AppInfo.DeleteBackupRunStatusesAfter + TimeSpan.FromDays(1));
        var old = CreateStatus(DateTime.UtcNow - AppInfo.DeleteBackupRunStatusesAfter - TimeSpan.FromSeconds(30));
        var veryOld = CreateStatus(DateTime.UtcNow - AppInfo.DeleteBackupRunStatusesAfter * 3);

        await database.BackupRunStatuses.AddRangeAsync(recent, notYetOld, old, veryOld);

        var legacyBackup = new Backup("legacy-test-backup.tar.xz", 1234)
        {
            CreatedAt = DateTime.UtcNow - TimeSpan.FromDays(1000),
            UpdatedAt = DateTime.UtcNow - TimeSpan.FromDays(1000),
        };
        await database.Backups.AddAsync(legacyBackup);

        await database.SaveChangesAsync();

        var countBefore = await database.BackupRunStatuses.CountAsync();

        var job = new DeleteOldBackupRunStatusesJob(logger, database);
        await job.Execute(CancellationToken.None);

        Assert.NotNull(await ReadWithRawSql(recent.Id));
        Assert.NotNull(await ReadWithRawSql(notYetOld.Id));
        Assert.Null(await ReadWithRawSql(old.Id));
        Assert.Null(await ReadWithRawSql(veryOld.Id));
        Assert.Equal(countBefore - 2, await database.BackupRunStatuses.CountAsync());

        // Legacy backup records must not be touched
        Assert.NotNull(await database.Backups
            .FromSqlInterpolated($"SELECT * FROM backups WHERE id = {legacyBackup.Id}").FirstOrDefaultAsync());
    }

    public void Dispose()
    {
        logger.Dispose();
    }

    private static BackupRunStatus CreateStatus(DateTime finishedAt)
    {
        return new BackupRunStatus
        {
            Host = "test-host",
            Operation = BackupOperation.PostgreSql,
            FinishedAt = finishedAt,
            ExitCode = 0,
        };
    }

    private Task<BackupRunStatus?> ReadWithRawSql(long id)
    {
        // See the comments in SessionCleanupJobTests
        return fixture.Database.BackupRunStatuses
            .FromSqlInterpolated($"SELECT * FROM backup_run_statuses WHERE id = {id}").FirstOrDefaultAsync();
    }
}
