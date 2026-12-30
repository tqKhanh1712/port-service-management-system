using PortFlow.ESign.Api;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.SignalR;
using PortFlow.Notification.Events;
using PortFlow.Notification.Realtime;
using PortFlow.Shared.Messaging;
using PortFlow.Notification.Infrastructure;
using PortFlow.Shared.Persistence;
using PortFlow.Shared.Outbox;
using PortFlow.Workflow.Api.Events;
using PortFlow.Pricing.Api;
using PortFlow.Notification.Application;

namespace PortFlow.Notification;

public static class NotificationModule
{
    public static IServiceCollection AddPortFlowNotifications(this IServiceCollection services, bool serveApi = true)
    {
        services.AddPortFlowDbContext<NotificationDbContext>();
        services.AddScoped<NotificationStore>();
        services.AddControllers().AddApplicationPart(typeof(NotificationModule).Assembly);
        services.AddDomainEventListener<StepAssigned, StepAssignedNotificationHandler>();
        services.AddDomainEventListener<StepOverdue, StepOverdueNotificationHandler>();
        services.AddDomainEventListener<DocumentApproved, DocumentApprovedNotificationHandler>();
        services.AddDomainEventListener<DocumentRejected, DocumentRejectedNotificationHandler>();
        services.AddDomainEventListener<RevisionRequested, RevisionRequestedNotificationHandler>();
        services.AddDomainEventListener<SigningCompleted, ContractSigningNotificationHandler<SigningCompleted>>();
        services.AddDomainEventListener<SigningFailed, ContractSigningNotificationHandler<SigningFailed>>();
        services.AddDomainEventListener<ContractExpiringSoon, ContractExpiringSoonNotificationHandler>();
        services.AddDomainEventListener<PriceListExpiryNotificationRequested, PriceListExpiryNotificationHandler>();
        services.AddDomainEventListener<SigningNeedsManualRetry, SigningNeedsManualRetryNotificationHandler>();
        services.AddConsumerQueue(NotificationRealtimeConsumer.Queue, "notification.created");
        if (serveApi)
        {
            services.AddSignalR();
            services.AddSingleton<IUserIdProvider, NotificationUserIdProvider>();
            services.AddRabbitListener<NotificationCreated, NotificationRealtimeConsumer>(
                NotificationRealtimeConsumer.Queue, idempotentConsumer: "notification-realtime");
            services.PostConfigure<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme, options =>
            {
                var previous = options.Events.OnMessageReceived;
                options.Events.OnMessageReceived = async context =>
                {
                    if (previous is not null) await previous(context);
                    var request = context.HttpContext.Request;
                    if (string.IsNullOrEmpty(context.Token) && !request.Headers.ContainsKey("Authorization") &&
                        request.Path == NotificationHub.Path &&
                        (context.HttpContext.WebSockets.IsWebSocketRequest ||
                         string.Equals(request.Headers.Upgrade.ToString(), "websocket", StringComparison.OrdinalIgnoreCase) ||
                         request.Headers.Accept == "text/event-stream"))
                        context.Token = request.Query["access_token"];
                };
            });
        }
        return services;
    }
}
