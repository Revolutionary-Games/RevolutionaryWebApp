namespace RevolutionaryWebApp.Server.Services;

using Models;

/// <summary>
///   Result of creating a user report
/// </summary>
/// <param name="StatusCode">HTTP status code for the result (201 on success)</param>
/// <param name="Error">Error message when not successful</param>
/// <param name="Report">The created report</param>
public sealed record UserReportCreateResult(int StatusCode, string? Error, UserReport? Report);
