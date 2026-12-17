namespace RevolutionaryWebApp.Server.Filters;

using System;
using System.Threading.Tasks;
using Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Models;
using Services;

/// <summary>
///   Charges successful (2xx) actions against the authenticated user's daily contribution budget.
///   Apply alongside an authorization attribute. Amounts must be positive.
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class CountContributionAttribute : Attribute, IAsyncActionFilter
{
    public CountContributionAttribute(int amount)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(amount);
        Amount = amount;
    }

    public int Amount { get; }

    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        var user = context.HttpContext.AuthenticatedUserOrThrow();

        // Use a separate context: actions may manage their own transactions and notification-enabled saves.
        await using var scope = context.HttpContext.RequestServices.CreateAsyncScope();
        var database = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        if (!await UserContributionBudget.CanContribute(database, user, context.HttpContext.RequestAborted))
        {
            context.Result = new ObjectResult(UserContributionBudget.LimitReachedMessage)
            {
                StatusCode = StatusCodes.Status429TooManyRequests,
            };

            return;
        }

        // Run the actual endpoint action
        var executed = await next();
        var status = (executed.Result as IStatusCodeActionResult)?.StatusCode ??
            context.HttpContext.Response.StatusCode;

        // Then consume quota if it succeeded
        if (executed.Exception == null && !executed.Canceled && status is >= 200 and < 300)
        {
            // As the user's request has succeeded, we no longer want to cancel the transaction as otherwise the user
            // could maybe with careful timing avoid eating quota for requests that still managed to run.
            await UserContributionBudget.Charge(database, user, Amount);
        }
    }
}
