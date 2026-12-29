using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc.ApplicationModels;
using Microsoft.AspNetCore.Mvc.Authorization;

namespace KanbanTasker.Api.Auth;

public sealed class ProductApiAuthorizationConvention : IControllerModelConvention
{
    public void Apply(ControllerModel controller)
    {
        // Admin controllers already require the separately validated operator
        // policy. Applying the customer-session policy would reject those operators.
        if (!controller.Attributes.OfType<IAuthorizeData>().Any(data => data.Policy == "AdminAccess"))
        {
            controller.Filters.Add(new AuthorizeFilter("ApiAccess"));
        }
    }
}
