using System.Text.Json;
using KanbanTasker.Application.DelegatedAccess;
using KanbanTasker.Application.Billing;
using KanbanTasker.Application.Kanban;
using KanbanTasker.Application.Workspaces;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;

namespace KanbanTasker.Mcp.Mapping;

public static class McpToolResults
{
    public const int MaximumResultBytes = 64 * 1024;

    public static async ValueTask<CallToolResult> ExecuteAsync(
        Func<ValueTask<CallToolResult>> execute,
        bool mutation,
        CancellationToken cancellationToken)
    {
        try
        {
            var result = await execute();
            if (result.IsError == true)
            {
                // SDK/provider error text is not a reviewed public error contract.
                return UncertainOrUnavailable(mutation);
            }

            using var counter = new ResultSizeCounter(MaximumResultBytes);
            await JsonSerializer.SerializeAsync(counter, result, McpJsonUtilities.DefaultOptions, cancellationToken);

            return result;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (DelegatedAccessDeniedException)
        {
            return Error("access_denied", "This connection cannot access the requested operation.");
        }
        catch (DelegatedRequestException)
        {
            return Error("invalid_request", "Check the arguments or start a fresh page request.");
        }
        catch (DelegatedCapacityException exception)
        {
            return CapacityError(exception);
        }
        catch (DelegatedWriteConflictException)
        {
            return Error("conflict", "The task version or operation payload changed. Reconcile the original operation before making a new change.");
        }
        catch (DelegatedOperationExpiredException)
        {
            return Error("operation_result_expired", "This key has already been used. Reconcile the task state; this operation will not execute again.");
        }
        catch (BillingFeatureDeniedException exception) when (exception.BillingState == "unavailable")
        {
            return Error("dependency_unavailable", "Product access could not be verified. Try later with the original operation key.");
        }
        catch (BillingFeatureDeniedException)
        {
            return Error("plan_limit", "The current plan does not allow this operation or its quota has been reached.");
        }
        catch (KanbanOperationException exception) when (exception.Code == KanbanOperationException.TaskMoveConflict)
        {
            return Error("conflict", "The task or destination order changed. Reread before making another change.");
        }
        catch (KanbanOperationException)
        {
            return Error("invalid_request", "Check the selected task, board and column.");
        }
        catch (WorkspaceException)
        {
            return Error("access_denied", "The workspace is not currently available to this connection.");
        }
        catch (UnauthorizedAccessException)
        {
            return Error("access_denied", "This connection cannot access the requested operation.");
        }
        catch (ResultSizeExceededException)
        {
            return mutation
                ? UncertainOrUnavailable(mutation: true)
                : Error("result_too_large", "Use a smaller page or a narrower query.");
        }
        catch (Exception)
        {
            // Never expose stack traces, dependency responses, tokens or connection strings.
            return UncertainOrUnavailable(mutation);
        }
    }

    private static CallToolResult UncertainOrUnavailable(bool mutation)
    {
        return mutation
            ? Error("operation_outcome_unknown", "Check the original operation key before retrying. Do not create a new key.")
            : Error("operation_unavailable", "The operation could not be completed. Try again later.");
    }

    private static CallToolResult CapacityError(DelegatedCapacityException exception)
    {
        var code = exception.Unavailable ? "admission_unavailable" : "throttled";
        const string message = "Capacity is temporarily unavailable. Respect retryAfterMilliseconds and retain the original operation key.";
        var capacityKind = exception.Kind switch
        {
            DelegatedCapacityKind.RateLimit => "rate_limit",
            DelegatedCapacityKind.ConcurrencyLimit => "concurrency_limit",
            _ => "dependency_unavailable"
        };

        return new CallToolResult
        {
            IsError = true,
            StructuredContent = JsonSerializer.SerializeToElement(new
            {
                code,
                message,
                capacityKind,
                retryAfterMilliseconds = exception.RetryAfterMilliseconds
            }, McpJsonUtilities.DefaultOptions),
            Content = [new TextContentBlock { Text = $"{code}: {message}" }]
        };
    }

    private static CallToolResult Error(string code, string message)
    {
        return new CallToolResult
        {
            IsError = true,
            StructuredContent = JsonSerializer.SerializeToElement(new { code, message }),
            Content = [new TextContentBlock { Text = $"{code}: {message}" }]
        };
    }

    private sealed class ResultSizeExceededException : Exception;

    private sealed class ResultSizeCounter(long limit) : Stream
    {
        private long written;

        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => written;
        public override long Position { get => written; set => throw new NotSupportedException(); }

        public override void Write(byte[] buffer, int offset, int count)
        {
            Count(count);
        }

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Count(buffer.Length);

            return ValueTask.CompletedTask;
        }

        private void Count(int count)
        {
            if (count > limit - written)
            {
                throw new ResultSizeExceededException();
            }

            written += count;
        }

        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }
}
