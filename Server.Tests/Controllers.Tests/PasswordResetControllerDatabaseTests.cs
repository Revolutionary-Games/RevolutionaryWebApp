namespace RevolutionaryWebApp.Server.Tests.Controllers.Tests;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Fixtures;
using Hubs;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Server.Controllers;
using Server.Models;
using Server.Services;
using Server.Utilities;
using Shared.Forms;
using Xunit;

public class PasswordResetControllerDatabaseTests(RealUnitTestDatabaseFixture fixture)
    : IClassFixture<RealUnitTestDatabaseFixture>
{
    [Fact]
    public async Task ConcurrentResetsCanOnlyConsumeThePasswordVersionOnce()
    {
        var db = fixture.Database;
        var name = $"reset-{Guid.NewGuid():N}";
        var user = new User($"{name}@example.test", name)
        {
            Id = Random.Shared.NextInt64(100000, long.MaxValue),
        };
        await db.Users.AddAsync(user);
        await db.SaveChangesAsync();

        try
        {
            var options = new DbContextOptionsBuilder<ApplicationDbContext>()
                .UseNpgsql(fixture.GetConnectionStringForAdditionalDatabase()).UseSnakeCaseNamingConvention()
                .AddInterceptors(new ConcurrentSaveInterceptor()).Options;
            var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["BaseUrl"] = "https://example.test/",
            }).Build();
            var dataProtection = new EphemeralDataProtectionProvider();
            var protector = dataProtection.CreateProtector(PasswordResetToken.ProtectionPurpose)
                .ToTimeLimitedDataProtector();
            var token = PasswordResetToken.ForUser(user).ToEncodedString(protector);

            var notificationSender = Substitute.For<IModelUpdateNotificationSender>();
            await using var firstDb = new NotificationsEnabledDb(options, notificationSender);
            await using var secondDb = new NotificationsEnabledDb(options, notificationSender);
            using var first = CreateController(firstDb, configuration, dataProtection);
            using var second = CreateController(secondDb, configuration, dataProtection);

            var results = await Task.WhenAll(
                first.ResetPassword(new ResetPasswordRequest { Token = token, Password = "FirstPassword456" }),
                second.ResetPassword(new ResetPasswordRequest { Token = token, Password = "SecondPassword456" }));

            Assert.Single(results.OfType<OkObjectResult>());
            Assert.Single(results.OfType<ConflictObjectResult>());
            Assert.Equal(1, await db.UserNotifications.CountAsync(notification => notification.UserId == user.Id));
        }
        finally
        {
            await db.UserNotifications.Where(notification => notification.UserId == user.Id).ExecuteDeleteAsync();
            await db.ActionLogEntries.Where(entry => entry.PerformedById == user.Id).ExecuteDeleteAsync();
            db.Users.Remove(user);
            await db.SaveChangesAsync();
        }
    }

    private static PasswordResetController CreateController(NotificationsEnabledDb db, IConfiguration configuration,
        IDataProtectionProvider dataProtection)
    {
        var hub = Substitute.For<IHubContext<NotificationsHub, INotifications>>();
        return new PasswordResetController(NullLogger<PasswordResetController>.Instance, db,
            Substitute.For<IMailQueue>(), configuration, dataProtection, new ModerationSessionService(db, hub))
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() },
        };
    }

    private sealed class ConcurrentSaveInterceptor : SaveChangesInterceptor
    {
        private readonly TaskCompletionSource allReady = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int ready;

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            // Both requests must validate the original password version before either can update it.
            if (Interlocked.Increment(ref ready) == 2)
                allReady.SetResult();

            await allReady.Task.WaitAsync(TimeSpan.FromSeconds(15), cancellationToken);
            return result;
        }
    }
}
