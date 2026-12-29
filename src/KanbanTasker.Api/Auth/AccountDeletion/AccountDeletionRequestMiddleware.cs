using KanbanTasker.Application.Identity;
using KanbanTasker.DataAccess.Repositories.Contracts;
using Microsoft.AspNetCore.Authorization;

namespace KanbanTasker.Api.Auth;

[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
public sealed class AllowDuringAccountDeletionAttribute : Attribute;

/// <summary>Pending identities can recover deletion, not resume ordinary product work on another replica.</summary>
public sealed class AccountDeletionRequestMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext context, ICurrentUserAccessor caller, IAccountDeletionAccessReader access)
    {
        var endpoint = context.GetEndpoint();
        if (context.User.Identity?.IsAuthenticated != true
            || AdminEndpoint.IsAdministrative(context)
            || endpoint?.Metadata.GetMetadata<IAllowAnonymous>() is not null
            || endpoint?.Metadata.GetMetadata<AllowDuringAccountDeletionAttribute>() is not null)
        {
            await next(context);
            return;
        }
        var identity = caller.GetCurrentUser();
        if (await access.IsPendingAsync(identity.UserProfileId, identity.Provider, identity.SubjectId, context.RequestAborted))
            throw new AccountDeletionAdmissionException();
        await next(context);
    }
}
