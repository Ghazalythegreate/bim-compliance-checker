using BimChecker.Core;
namespace BimChecker.Core.Rules;

/// <summary>
/// BIM uses a rule can belong to. A rule with no BIM use applies to every project.
/// A rule with BIM uses applies only when the project's scope includes at least one of them.
/// </summary>
public static class BimUses
{
    public const string DesignAuthoring = "designAuthoring";
    public const string Coordination3D = "3dCoordination";
    public const string Drawings = "drawingProduction";
    public const string Scheduling4D = "4d";
    public const string Cost5D = "5d";
    public const string AssetManagement = "assetManagement";
    public const string OpenBimExchange = "openBimExchange";

    public static readonly IReadOnlyDictionary<string, string> Descriptions = new Dictionary<string, string>
    {
        [DesignAuthoring] = "Design authoring (model set-up, naming, parameters)",
        [Coordination3D] = "3D coordination (clash detection, federated models, Navisworks/Revizto)",
        [Drawings] = "Drawing production (sheets, views, title blocks, 2D/3D consistency)",
        [Scheduling4D] = "4D construction sequencing (phasing, programme activity IDs)",
        [Cost5D] = "5D cost and quantities (BoQ codes, pay items)",
        [AssetManagement] = "Asset information / FM handover (asset tags, COBie)",
        [OpenBimExchange] = "OpenBIM exchange (IFC export and configurations)",
    };

    public static readonly IReadOnlyCollection<string> All = Descriptions.Keys.ToHashSet();
}
