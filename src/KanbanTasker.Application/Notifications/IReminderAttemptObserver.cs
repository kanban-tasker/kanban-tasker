namespace KanbanTasker.Application.Notifications;

/// <summary>Optional passive evidence; observers must never affect delivery or ownership.</summary>
public interface IReminderAttemptObserver
{
    bool IsEnabled { get; }
    void Observe(ReminderAttemptObservation observation);
}

public enum ReminderAttemptPhase
{
    Claimed,
    DispatchStarted,
    DispatchReturned,
    LeaseLost,
    AttemptEnded
}

/// <summary>The digest identifies a fencing attempt without disclosing its capability.</summary>
public sealed record ReminderAttemptObservation(
    long ReminderId,
    string AttemptDigest,
    ReminderAttemptPhase Phase,
    DateTimeOffset ObservedAt,
    DateTimeOffset ClaimedLeaseExpiresAt);
