using System.Net;
using KanbanTasker.Shared.Dto;

namespace KanbanTasker.Api.Client;

public sealed class AiRegionUnavailableException(string? reason) : Exception(MessageFor(reason))
{
    public string Code { get; } = reason ?? AiAvailabilityDto.Unavailable;

    public static bool IsRegionalRejection(KanbanApiException exception) => exception.StatusCode switch
    {
        HttpStatusCode.Forbidden => exception.Code is AiAvailabilityDto.Unsupported or AiAvailabilityDto.Unverified,
        HttpStatusCode.ServiceUnavailable => exception.Code == AiAvailabilityDto.Unavailable,
        _ => false
    };

    public static string MessageFor(string? reason) => MessageFor(reason, includeCredits: true);

    public static string MessageFor(string? reason, bool includeCredits) => reason switch
    {
        AiAvailabilityDto.Unsupported when !includeCredits => "Kora isn't available in your current region. Your boards are unchanged.",
        AiAvailabilityDto.Unverified when !includeCredits => "Kora couldn't verify your current region. Your boards are unchanged.",
        AiAvailabilityDto.Unsupported => "Kora isn't available in your current region. Your boards and existing credits are unchanged.",
        AiAvailabilityDto.Unverified => "Kora couldn't verify your current region. Your boards and existing credits are unchanged.",
        _ => "Kora's regional availability check is temporarily unavailable. Please try again later."
    };
}
