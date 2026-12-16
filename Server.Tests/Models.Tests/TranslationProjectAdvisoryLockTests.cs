namespace RevolutionaryWebApp.Server.Tests.Models.Tests;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using NSubstitute;
using Server.Models;
using Server.Models.Translations;
using Server.Services;
using Shared.Notifications;
using Xunit;

public class TranslationProjectAdvisoryLockTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SyncNotifiesOnAcquisitionAndReleaseEvenWhenOperationFails(bool fail)
    {
        await using var database = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var sender = Substitute.For<IModelUpdateNotificationSender>();

        // Unconfigured Task-returning substitute methods return a completed task, so the calls are inspected
        // afterwards instead of using an argument matcher
        try
        {
            await using var projectLock = await TranslationProjectAdvisoryLock.AcquireForSyncAsync(database, 42,
                sender);
            Assert.Single(GetSentNotifications(sender));
            if (fail)
                throw new InvalidOperationException("Operation failed");
        }
        catch (InvalidOperationException) when (fail)
        {
        }

        var sent = GetSentNotifications(sender);
        Assert.Equal(2, sent.Count);
        Assert.All(sent, notifications =>
        {
            var notification = Assert.Single(notifications);
            Assert.Equal(NotificationGroups.TranslationProjectUpdatedPrefix + 42, notification.Item2);
            Assert.Equal(42, Assert.IsType<TranslationProjectUpdated>(notification.Item1).ProjectId);
        });
    }

    private static List<List<Tuple<SerializedNotification, string>>> GetSentNotifications(
        IModelUpdateNotificationSender sender)
    {
        return
        [
            .. sender.ReceivedCalls()
                .Where(c => c.GetMethodInfo().Name == nameof(IModelUpdateNotificationSender.SendNotifications))
                .Select(c => ((IEnumerable<Tuple<SerializedNotification, string>>)c.GetArguments()[0]!).ToList()),
        ];
    }
}
