namespace KanbanTasker.Application.Billing;

/// <summary>Infrastructure evidence that an attempted reservation was not accepted.</summary>
public interface IBillingReservationFailure
{
    bool ReservationDefinitelyRejected { get; }
}
