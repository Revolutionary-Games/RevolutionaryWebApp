namespace RevolutionaryWebApp.Server.Common.Models;

using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;

/// <summary>
///   Build configuration read from a YAML file before starting build jobs
/// </summary>
public class CiBuildConfiguration
{
    [Required]
    [Range(1, 1)]
    public int Version { get; set; }

    // ReSharper disable once CollectionNeverUpdated.Global
    [MaxLength(20)]
    [MinLength(1)]
    [Required]
    public Dictionary<string, CiJobConfiguration> Jobs { get; set; } = new();
}

public class CiJobConfiguration
{
    [Required]
    [StringLength(500, MinimumLength = 4)]
    public string Image { get; set; } = string.Empty;

    [Required]
    public CiJobCacheConfiguration Cache { get; set; } = new();

    [Required]
    [MinLength(1)]
    [MaxLength(50)]

    // ReSharper disable once CollectionNeverUpdated.Global
    public List<CiJobBuildStep> Steps { get; set; } = new();

    public CiArtifactsConfiguration Artifacts { get; set; } = new();
}

public class CiJobCacheConfiguration
{
    [Required]
    [MinLength(1)]
    [MaxLength(10)]
    [JsonPropertyName("load_from")]

    // ReSharper disable once CollectionNeverUpdated.Global
    public List<string> LoadFrom { get; set; } = new();

    [Required]
    [JsonPropertyName("write_to")]
    [StringLength(120, MinimumLength = 2)]
    public string WriteTo { get; set; } = string.Empty;

    [MinLength(1)]
    [MaxLength(10)]
    [JsonPropertyName("shared")]
    public Dictionary<string, string>? Shared { get; set; }

    [MinLength(1)]
    [MaxLength(5)]
    [JsonPropertyName("system")]
    public Dictionary<string, string>? System { get; set; }
}

public class CiJobCacheConfigurationEnriched : CiJobCacheConfiguration
{
    // Augmented properties which are given to the executor when running
    [JsonPropertyName("image_filename")]
    public string? CIImageFileName { get; set; }

    [JsonPropertyName("image_name")]
    public string? CIImageName { get; set; }

    [JsonPropertyName("branch_name")]
    public string? CIBranch { get; set; }

    [JsonPropertyName("default_branch")]
    public string? CIDefaultBranch { get; set; }

    [JsonPropertyName("job_name")]
    public string? CIJobName { get; set; }

    [JsonPropertyName("ref")]
    public string? CIRef { get; set; }

    [JsonPropertyName("ci_is_safe")]
    public bool? IsSafe { get; set; }

    [JsonPropertyName("ci_earlier_commit")]
    public string? CIEarlierCommit { get; set; }

    [JsonPropertyName("ci_commit_hash")]
    public string? CICommitHash { get; set; }

    [JsonPropertyName("ci_origin")]
    public string? CIOrigin { get; set; }

    /// <summary>
    ///   The fork repository an unsafe build comes from, used to keep caches of different forks separate
    /// </summary>
    [JsonPropertyName("ci_fork_repository")]
    public string? CIForkRepository { get; set; }

    [JsonPropertyName("ci_secrets")]
    public List<CiSecretExecutorData>? CISecrets { get; set; }

    [JsonPropertyName("ci_image_download_url")]
    public string? CIImageDownloadUrl { get; set; }
}

public class CiJobBuildStep
{
    public CiJobBuildStepRun? Run { get; set; }
}

public class CiJobBuildStepRun
{
    [StringLength(90, MinimumLength = 2)]
    public string? Name { get; set; }

    [Required]
    [StringLength(4000, MinimumLength = 1)]
    public string Command { get; set; } = string.Empty;

    public CiJobStepRunCondition When { get; set; } = CiJobStepRunCondition.Success;
}

public class CiArtifactsConfiguration
{
    [MaxLength(25)]

    // ReSharper disable once CollectionNeverUpdated.Global
    public List<string> Paths { get; set; } = new();
}
