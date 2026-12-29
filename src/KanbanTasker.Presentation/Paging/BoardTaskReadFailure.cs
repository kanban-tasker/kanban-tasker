using System.Net;

namespace KanbanTasker.Presentation.Paging;

public enum BoardTaskReadOperation { Initial, Refresh, Forward, Backward }
public enum BoardTaskReadFailureCategory { Api, Transport, Validation, RevisionChanged, ContinuationRejected, Unexpected }

/// <summary>Safe diagnostic metadata only; never retains the failed request or exception.</summary>
public sealed record BoardTaskReadFailure
{
    internal BoardTaskReadFailure(BoardTaskReadOperation operation, BoardTaskReadFailureCategory category,
        HttpStatusCode? statusCode)
    {
        Operation = operation;
        Category = category;
        StatusCode = statusCode is HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized
            or HttpStatusCode.PaymentRequired or HttpStatusCode.Forbidden or HttpStatusCode.NotFound
            or HttpStatusCode.RequestTimeout or HttpStatusCode.Conflict or HttpStatusCode.TooManyRequests
            or HttpStatusCode.InternalServerError or HttpStatusCode.BadGateway
            or HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout ? statusCode : null;
    }

    public BoardTaskReadOperation Operation { get; }
    public BoardTaskReadFailureCategory Category { get; }
    public HttpStatusCode? StatusCode { get; }
}
