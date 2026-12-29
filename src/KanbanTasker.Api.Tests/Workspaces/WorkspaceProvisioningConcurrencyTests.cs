using System.Data.Common;
using KanbanTasker.Application.Email;
using KanbanTasker.Application.Identity;
using KanbanTasker.Application.Workspaces;
using KanbanTasker.DataAccess;
using KanbanTasker.DataAccess.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace KanbanTasker.Api.Tests;

public sealed partial class WorkspaceProvisioningServiceTests
{
    private static ITransactionalEmailOutbox RealOutbox(IDbContextFactory<KanbanDbContext> factory) =>
        new TransactionalEmailOutbox(factory, Options.Create(new EmailOptions { Enabled = true }),
            TimeProvider.System, NullLogger<TransactionalEmailOutbox>.Instance);
}
