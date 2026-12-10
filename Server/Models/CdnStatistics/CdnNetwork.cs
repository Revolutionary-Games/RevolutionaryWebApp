namespace RevolutionaryWebApp.Server.Models.CdnStatistics;

using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Shared;

/// <summary>
///   Name of an autonomous system (network operator) seen in the CDN logs
/// </summary>
public class CdnNetwork
{
    public CdnNetwork(int asn, string name)
    {
        Asn = asn;
        Name = name;
    }

    [Key]
    [DatabaseGenerated(DatabaseGeneratedOption.None)]
    public int Asn { get; set; }

    [MaxLength(AppInfo.MaxCdnNetworkNameLength)]
    public string Name { get; set; }
}
