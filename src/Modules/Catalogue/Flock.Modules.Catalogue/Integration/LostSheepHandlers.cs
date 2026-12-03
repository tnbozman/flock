using Flock.BuildingBlocks.Events;
using Flock.BuildingBlocks.Packages;
using Flock.Modules.Catalogue.Contracts;
using Flock.Modules.Catalogue.Services;
using Flock.Modules.Gateway.Contracts;

namespace Flock.Modules.Catalogue.Integration;

/// <summary>
/// When the gate or the nightly head count finds an approved version gone upstream, it leaves the
/// flock: flock keeps no copies, so there is nothing left to serve and nothing to patch.
/// </summary>
internal sealed class MarkLostOnUpstreamMissing(IQuarantineService service) : IIntegrationEventHandler<UpstreamMissing>
{
    public async Task HandleAsync(CloudEvent<UpstreamMissing> envelope, CancellationToken cancellationToken)
    {
        if (!PackageUrl.TryParse(envelope.Data.Purl, out var purl) || purl.Version is null)
        {
            return;
        }

        await service.MarkLostAsync(new PackageKey(purl.Type, purl.FullName, purl.Version), envelope.Data.NoticedBy, cancellationToken);
    }
}
