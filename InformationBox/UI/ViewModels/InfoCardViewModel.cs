using InformationBox.Services;

namespace InformationBox.UI.ViewModels;

/// <summary>
/// Simple DTO for header info.
/// </summary>
/// <param name="DeviceName">Device hostname.</param>
/// <param name="TenantId">Tenant identifier, if known.</param>
/// <param name="TenantName">Tenant display name.</param>
/// <param name="JoinType">Device join classification.</param>
/// <param name="ConfigSource">Active configuration source identifier.</param>
public sealed record InfoCardViewModel(
    string DeviceName,
    string? TenantId,
    string? TenantName,
    TenantJoinType JoinType,
    string ConfigSource)
{
    /// <summary>
    /// Human-friendly join text for the pill badge.
    /// </summary>
    public string JoinTypeLabel => DescribeJoinType(JoinType);

    /// <summary>Gets the name shown to users for a join type.</summary>
    internal static string DescribeJoinType(TenantJoinType joinType) => joinType switch
    {
        TenantJoinType.AzureAdJoined => "Entra joined",
        TenantJoinType.HybridAzureAdJoined => "Entra hybrid joined",
        TenantJoinType.DomainJoined => "Domain joined",
        TenantJoinType.WorkplaceJoined => "Entra registered",
        TenantJoinType.Workgroup => "Workgroup",
        _ => "Unknown"
    };

    /// <summary>
    /// Whether the join badge should be rendered.
    /// </summary>
    public bool ShowJoinType => JoinType != TenantJoinType.Unknown;
}
