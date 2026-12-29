using KanbanTasker.Application.Account;
using KanbanTasker.Application.Billing;
using KanbanTasker.DataAccess.Repositories.Contracts;
using KanbanTasker.DataAccess.Repositories.Ef;

namespace KanbanTasker.Api.Auth;

public static class AccountDeletionRegistration
{
    public static IServiceCollection AddDurableAccountDeletion(this IServiceCollection services)
    {
        services.AddScoped<IAccountDeletionOperationRepository, EfAccountDeletionOperationRepository>();
        services.AddScoped<IAccountDeletionProfileReader, EfAccountDeletionProfileReader>();
        services.AddScoped<IAccountDeletionOutcomeReader, EfAccountDeletionOutcomeReader>();
        services.AddScoped<IAccountDeletionAccountingReadiness, EfAccountDeletionAccountingReadiness>();
        services.AddScoped<IBillingMutationRecoveryRepository, EfBillingMutationRecoveryRepository>();
        services.AddScoped<AccountDeletionAccountingRecovery>();
        services.AddScoped<IBillingMutationRecoveryGateway>(provider =>
            provider.GetRequiredService<IBillingGateway>() as IBillingMutationRecoveryGateway
            ?? new UnavailableMutationRecoveryGateway());
        services.AddScoped<IAccountDeletionPayloadCleanup, EfAccountDeletionPayloadCleanup>();
        services.AddSingleton<IAccountDeletionPayloadProtector, DataProtectionAccountDeletionPayloadProtector>();
        services.AddScoped<IPreparedAppleDeletionReauthorizationService>(provider =>
            (IPreparedAppleDeletionReauthorizationService)provider.GetRequiredService<IAppleDeletionReauthorizationGrantService>());
        services.AddScoped<IDurableAppleTokenRevocationService>(provider => provider.GetRequiredService<AppleSignInService>());
        services.AddScoped<IAccountDeletionLocalWorkflow>(provider => provider.GetRequiredService<AccountDeletionService>());
        services.AddScoped<IAccountDeletionBillingGateway>(provider =>
        {
            var gateway = provider.GetRequiredService<IBillingGateway>();
            return gateway as IAccountDeletionBillingGateway ?? new UnavailableDeletionBillingGateway(gateway.IsEnabled);
        });
        services.AddScoped<AccountDeletionAdmissionService>();
        services.AddScoped<AccountDeletionRecoveryProcessor>();
        services.AddScoped<AccountDeletionOperationService>();
        services.AddScoped<AccountDeletionStatusService>();
        services.AddSingleton<AccountDeletionStatusReceiptProtector>();
        services.AddSingleton<AccountDeletionReceiptCookieService>();
        return services;
    }

    private sealed class UnavailableMutationRecoveryGateway : IBillingMutationRecoveryGateway
    {
        public Task<BillingMutationOutcome> ReconcileAsync(int accountId, Guid identity, string kind, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("Billing mutation recovery is unavailable.");
    }

    private sealed class UnavailableDeletionBillingGateway(bool enabled) : IAccountDeletionBillingGateway
    {
        public bool IsEnabled => enabled;

        public Task<AccountDeletionBillingOperation> BeginDeletionAsync(int accountId, string requestedOperationId,
            CancellationToken cancellationToken) => throw Unavailable();

        public Task<AccountDeletionBillingOperation> ReadDeletionAsync(int accountId, string operationId,
            bool includeResultDetails, CancellationToken cancellationToken) => throw Unavailable();

        public Task<AccountDeletionBillingOperation> ConfirmDeletionAsync(int accountId, string operationId,
            CancellationToken cancellationToken) => throw Unavailable();

        private static InvalidOperationException Unavailable() =>
            new("Durable Billing deletion is unavailable. Accepted work must remain pending.");
    }
}
