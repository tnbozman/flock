using Flock.BuildingBlocks.Data;
using Flock.BuildingBlocks.Events;
using Flock.BuildingBlocks.Modules;
using Flock.Modules.Advisories.Contracts;
using Flock.Modules.Assurance.Contracts;
using Flock.Modules.Catalogue.Contracts;
using Flock.Modules.Gateway.Contracts;
using Flock.Modules.Intake.Contracts;
using Flock.Modules.Notifications.Data;
using Flock.Modules.Notifications.Integration;
using Flock.Modules.Notifications.Services;
using Flock.Modules.Review.Contracts;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Flock.Modules.Notifications;

/// <summary>
/// The shepherd's call: tells people what happened to the packages they asked for and the work
/// waiting for them, in flock and through webhooks. Driven by other modules' events only.
/// </summary>
public sealed class NotificationsModule : IModule
{
    public string Name => NotificationsDbContext.Schema;

    public void Register(IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<NotificationsOptions>().Bind(configuration.GetSection(NotificationsOptions.Section));
        services.AddModuleDbContext<NotificationsDbContext>(NotificationsDbContext.Schema);
        services.AddScoped<INotificationRepository, NotificationRepository>();
        services.AddJobLeases<NotificationsDbContext>(NotificationsDbContext.Schema);
        services.AddScoped<INotificationService, NotificationService>();
        services.AddScoped<IWebhookDelivery, WebhookDelivery>();
        services.AddHttpClient(WebhookDelivery.HttpClientName, c => c.DefaultRequestHeaders.UserAgent.ParseAdd("flock/1.0 (+https://github.com/tnbozman/flock)"));
        services.AddHostedService<WebhookWorker>();

        services.AddScoped<Notifier>();
        services.AddScoped<IIntegrationEventHandler<PackageVersionsChanged>>(sp => sp.GetRequiredService<Notifier>());
        services.AddScoped<IIntegrationEventHandler<RequestSubmitted>>(sp => sp.GetRequiredService<Notifier>());
        services.AddScoped<IIntegrationEventHandler<TreeApproved>>(sp => sp.GetRequiredService<Notifier>());
        services.AddScoped<IIntegrationEventHandler<TreeRejected>>(sp => sp.GetRequiredService<Notifier>());
        services.AddScoped<IIntegrationEventHandler<IntegrityMismatch>>(sp => sp.GetRequiredService<Notifier>());
        services.AddScoped<IIntegrationEventHandler<WatchFailed>>(sp => sp.GetRequiredService<Notifier>());
        services.AddScoped<IIntegrationEventHandler<DaySealed>>(sp => sp.GetRequiredService<Notifier>());
        services.AddScoped<IIntegrationEventHandler<ApplicationExposureChanged>>(sp => sp.GetRequiredService<Notifier>());
        services.AddScoped<IIntegrationEventHandler<FixAvailable>>(sp => sp.GetRequiredService<Notifier>());
        services.AddScoped<IIntegrationEventHandler<AdvisoryFound>>(sp => sp.GetRequiredService<Notifier>());
        services.AddScoped<IIntegrationEventHandler<RiskExpiring>>(sp => sp.GetRequiredService<Notifier>());
    }
}
