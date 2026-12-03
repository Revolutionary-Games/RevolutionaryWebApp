namespace RevolutionaryWebApp.Server.Tests.Jobs.Tests;

using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Server.Jobs.RegularlyScheduled;
using Server.Models;
using Server.Services;
using Xunit;

public class DeleteExpiredDangerousRedeemableCodesJobTests
{
    [Fact]
    public async Task OnlyOldDangerousCodesAreDeleted()
    {
        await using var database = new NotificationsEnabledDb(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options, Substitute.For<IModelUpdateNotificationSender>());

        var oldAdmin = new RedeemableCode
        {
            GrantedResource = RedeemableCode.GrantAdminResource,
            CreatedAt = DateTime.UtcNow.AddHours(-25),
            HashedId = "1",
        };
        var oldMultiUseAdmin = new RedeemableCode
        {
            GrantedResource = RedeemableCode.GrantAdminResource,
            CreatedAt = DateTime.UtcNow.AddDays(-30),
            MultiUse = true,
            HashedId = "2",
        };
        var newAdmin = new RedeemableCode
        {
            GrantedResource = RedeemableCode.GrantAdminResource,
            CreatedAt = DateTime.UtcNow.AddHours(-23),
            HashedId = "3",
        };
        var oldDeveloper = new RedeemableCode
        {
            GrantedResource = RedeemableCode.GrantDeveloperResource,
            CreatedAt = DateTime.UtcNow.AddDays(-30),
            HashedId = "4",
        };

        database.RedeemableCodes.AddRange(oldAdmin, oldMultiUseAdmin, newAdmin, oldDeveloper);
        await database.SaveChangesAsync();

        await new DeleteExpiredDangerousRedeemableCodesJob(
            NullLogger<DeleteExpiredDangerousRedeemableCodesJob>.Instance, database).Execute(CancellationToken.None);

        var remaining = await database.RedeemableCodes.Select(c => c.Id).ToListAsync();
        Assert.Equal(2, remaining.Count);
        Assert.Contains(newAdmin.Id, remaining);
        Assert.Contains(oldDeveloper.Id, remaining);
        Assert.Single(await database.LogEntries.ToListAsync());
    }
}
