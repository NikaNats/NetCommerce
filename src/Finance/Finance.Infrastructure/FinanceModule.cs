using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using NetCommerce.Finance.Application.Services;
using NetCommerce.Finance.Domain.Audit;
using NetCommerce.Finance.Domain.Gateways;
using NetCommerce.Finance.Domain.Reconciliation;
using NetCommerce.Finance.Domain.Webhooks;
using NetCommerce.Finance.Infrastructure.Gateways;
using NetCommerce.Finance.Infrastructure.Persistence;
using NetCommerce.Finance.Infrastructure.Persistence.Repositories;
using NetCommerce.Finance.Infrastructure.Services;
using NetCommerce.Kernel.Application;
using NetCommerce.Kernel.Compliance.Pii;
using NetCommerce.Kernel.Core.Domain;
using NetCommerce.Kernel.EfCore;
using NetCommerce.Kernel.Stripe;

namespace NetCommerce.Finance.Infrastructure;

/// <summary>
///     Finance Module configuration for dependency injection.
///     Registers all Finance-related services and infrastructure.
/// </summary>
public static class FinanceModule
{
    public static IServiceCollection AddFinanceModule(this IServiceCollection services, IConfiguration configuration)
    {
        // ============================================================================
        // Domain Services
        // ============================================================================
        services.AddScoped<ReconciliationEngine>();

        // ============================================================================
        // Repositories
        // ============================================================================
        services.AddScoped<IReconciliationSessionRepository, ReconciliationSessionRepository>();
        services.AddScoped<IWebhookEventStore, WebhookEventStore>();
        services.AddScoped<IFinancialAuditRepository, FinancialAuditRepository>();
        services.AddScoped<IPiiVaultRepository<PiiVaultEntry>, PiiVaultRepository>();
        services.AddScoped<ISearchablePiiVaultRepository<PiiVaultEntry>, PiiVaultRepository>();

        // Non-blocking PII access auditing: reads enqueue, background service flushes.
        services.AddSingleton<PiiAccessAuditChannel>();
        services.AddHostedService<PiiAccessAuditFlusher>();

        // T+1 reconciliation: nothing sent CheckDailyReconciliation on a schedule.
        services.Configure<DailyReconciliationOptions>(configuration.GetSection(DailyReconciliationOptions.SectionName));
        services.AddHostedService<DailyReconciliationScheduler>();

        // ============================================================================
        // Alerting Configuration
        // ============================================================================
        services.Configure<AlertingOptions>(configuration.GetSection("Finance:Alerting"));

        // ============================================================================
        // Shared Stripe Infrastructure (from NetCommerce.Kernel.Stripe)
        // ============================================================================
        // Note: AddStripeKernel may already be called by Payments module, but is idempotent
        services.AddStripeKernel(configuration);

        // ============================================================================
        // Reconciliation Gateway using Stripe SDK
        // ============================================================================
        // Uses StripeClientFactory for proper connection pooling and resilience
        services.AddScoped<IPaymentGateway, StripeReconciliationGateway>();

        // ============================================================================
        // HTTP Client for PagerDuty/External Alerting
        // ============================================================================
        services.AddHttpClient("PagerDuty", client =>
        {
            client.BaseAddress = new Uri("https://events.pagerduty.com/v2/");
            client.Timeout = TimeSpan.FromSeconds(10);
        });

        // Database - pooled strict limits (Finance: 20) - see NpgsqlPoolingExtensions
        services.AddPooledKernelDbContext<FinanceDbContext>(configuration, "FinanceDb", maxPoolSize: 20);

        return services;
    }
}
