using Flock.BuildingBlocks.Modules;
using Flock.Modules.Catalogue;

namespace Flock.Host;

/// <summary>
/// The modules this host runs. This is the only place modules are listed, and the
/// host is the only project allowed to reference module projects.
/// </summary>
public static class ModuleCatalog
{
    public static readonly IReadOnlyList<IModule> All =
    [
        new CatalogueModule(),
    ];
}
