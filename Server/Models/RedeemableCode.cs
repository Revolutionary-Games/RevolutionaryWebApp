namespace RevolutionaryWebApp.Server.Models;

using System;
using System.ComponentModel.DataAnnotations;
using Enums;
using Microsoft.EntityFrameworkCore;
using Utilities;

[Index(nameof(HashedId), IsUnique = true)]
public class RedeemableCode : IContainsHashedLookUps
{
    public const string GrantAdminResource = "GroupAdmin";
    public const string GrantDeveloperResource = "GroupDeveloper";

    /// <summary>
    ///   How long codes that grant dangerous resources stay valid. Older ones are rejected and then deleted by
    ///   <see cref="Jobs.RegularlyScheduled.DeleteExpiredDangerousRedeemableCodesJob"/>.
    /// </summary>
    public static readonly TimeSpan DangerousCodeLifetime = TimeSpan.FromHours(24);

    /// <summary>
    ///   Resources that are too powerful to leave a code lying around for them indefinitely
    /// </summary>
    public static readonly string[] DangerousResources = [GrantAdminResource];

    [Key]
    [HashedLookUp]
    public Guid Id { get; set; } = Guid.NewGuid();

    [Required]
    public string HashedId { get; set; } = string.Empty;

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    /// <summary>
    ///   Specifies what this code grants. See CodeRedeemController
    /// </summary>
    [Required]
    public string GrantedResource { get; set; } = string.Empty;

    public bool MultiUse { get; set; } = false;

    /// <summary>
    ///   Number of uses for multi use codes
    /// </summary>
    public int Uses { get; set; }

    public static bool IsDangerous(string grantedResource)
    {
        return DangerousResources.Contains(grantedResource);
    }

    public bool IsExpired(DateTime now)
    {
        return IsDangerous(GrantedResource) && now - CreatedAt > DangerousCodeLifetime;
    }
}
