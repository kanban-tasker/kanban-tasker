using System.Collections.Frozen;
using KanbanTasker.Shared.Dto;

namespace KanbanTasker.Application.Ai.Region;

/// <summary>A reviewed allowlist; database updates never silently change product policy.</summary>
public sealed class AiRegionalPolicy(IAiRegionContext context) : IAiRegionalPolicy
{
    public const string Version = "openai-2026-11-02-country-v1";

    // Source: https://developers.openai.com/api/docs/supported-countries, reviewed 2026-11-02.
    // Owner: Kanban backend maintainers. UA is conservatively excluded pending subdivision review.
    // Territories are explicit: never infer support from the governing country's code.
    private static readonly FrozenSet<string> Countries = (
        "AL DZ AF AX AD AO AG AR AM AW AU AT AZ BS BH BD BB BE BZ BM BJ BT BO BA BW BR BN BG BF BI " +
        "CV KH CM CA KY CF TD CL CO KM CG CD CR CI HR CY CZ DK DJ DM DO EC EG SV GQ ER EE SZ ET " +
        "FO FJ FI FR GF PF TF GA GM GE DE GH GR GD GL GT GP GN GW GY HT VA HN HU IS IN ID IQ IE IL IT " +
        "JM JP JO KZ KE KI KW KG LA LV LB LS LR LY LI LT LU MG MW MY MV ML MT MH MQ MR MU YT MX FM " +
        "MD MC MN ME MA MZ MM NA NR NP NL NC NZ NI NE NG MK NO OM PK PW PS PA PG PY PE PH PL PT QA " +
        "RE RO RW BL SH KN LC MF PM VC WS SM ST SA SN RS SC SL SG SK SI SB SO ZA KR SS ES LK SR SE " +
        "CH SD SJ TW TJ TZ TH TL TG TO TT TN TR TM TV UG AE GB US UY UZ VU VN WF YE ZM ZW")
        .Split(' ', StringSplitOptions.RemoveEmptyEntries).ToFrozenSet(StringComparer.Ordinal);

    public AiAvailabilityDto GetAvailability()
    {
        var location = context.Resolve();
        if (!location.ResolverAvailable)
        {
            return new(false, AiAvailabilityDto.Unavailable, Version);
        }

        if (string.IsNullOrEmpty(location.CountryCode))
        {
            return new(false, AiAvailabilityDto.Unverified, Version);
        }

        return Countries.Contains(location.CountryCode)
            ? new(true, null, Version)
            : new(false, AiAvailabilityDto.Unsupported, Version);
    }

    public void EnsureNewWorkAllowed()
    {
        var availability = GetAvailability();
        if (!availability.Available)
        {
            throw new AiRegionDeniedException(availability);
        }
    }
}
