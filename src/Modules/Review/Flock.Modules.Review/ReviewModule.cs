using Flock.BuildingBlocks.Data;
using Flock.BuildingBlocks.Events;
using Flock.BuildingBlocks.Mediator;
using Flock.BuildingBlocks.Modules;
using Flock.Modules.Intake.Contracts;
using Flock.Modules.Review.Contracts;
using Flock.Modules.Review.Data;
using Flock.Modules.Review.Integration;
using Flock.Modules.Review.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Flock.Modules.Review;

/// <summary>
/// Who joins the flock: the review queue, and reviewers' decisions on each request's whole tree.
/// The decision itself is recorded in the Catalogue, through the mediator.
/// </summary>
public sealed class ReviewModule : IModule
{
    public string Name => ReviewDbContext.Schema;

    public void Register(IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<ReviewOptions>().Bind(configuration.GetSection(ReviewOptions.Section));
        services.AddModuleDbContext<ReviewDbContext>(ReviewDbContext.Schema);
        services.AddScoped<IDecisionRepository, DecisionRepository>();
        services.AddScoped<IReviewSettingsRepository, ReviewSettingsRepository>();
        services.AddScoped<IReviewSettingsService, ReviewSettingsService>();
        services.AddScoped<IReviewService, ReviewService>();
        services.AddRequestHandler<GetReviewPolicy, ReviewPolicyDocument, GetReviewPolicyHandler>();
        services.AddScoped<AutoApproval>();
        services.AddScoped<IIntegrationEventHandler<RequestSubmitted>>(sp => sp.GetRequiredService<AutoApproval>());
        services.AddScoped<IIntegrationEventHandler<RequestReassessed>>(sp => sp.GetRequiredService<AutoApproval>());
    }
}
