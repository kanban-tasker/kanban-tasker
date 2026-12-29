using System.Runtime.CompilerServices;

namespace KanbanTasker.Diagnostics;

/// <summary>Shares exception identity between callback and SDK observers without persisting exception objects.</summary>
public sealed class ManagedFaultRecorder(IncidentStore store)
{
    private readonly object gate = new();
    private readonly ConditionalWeakTable<Exception, Candidate> candidates = new();
    private readonly HashSet<Guid> provisional = [];

    public Guid Capture(Exception exception, bool recoverable, string appVersion = "2.0.4.0")
    {
        lock (gate)
        {
            if (!candidates.TryGetValue(exception, out var candidate) || !store.HasRecordedCandidate(candidate.Id) ||
                store.IsRecoveredCandidate(candidate.Id))
            {
                var report = CrashReport.FromException(store.Session.Id, exception, appVersion);
                if (!store.Capture(report)) return Guid.Empty;
                candidate = new Candidate(report.ReportId);
                candidates.Remove(exception);
                candidates.Add(exception, candidate);
            }
            if (!recoverable)
            {
                candidate.Terminal = true;
                provisional.Remove(candidate.Id);
                // An unrecoverable SDK/startup fault supersedes unconfirmed callback observations.
                // Persist the real fault first; delayed cleanup can never remove that record.
                foreach (var id in provisional) store.DiscardRecoveredCandidate(id);
                provisional.Clear();
                store.Prune(DateTimeOffset.UtcNow, candidate.Id);
            }
            else if (!candidate.Terminal) RetainProvisional(candidate.Id);
            return candidate.Id;
        }
    }

    private void RetainProvisional(Guid id)
    {
        provisional.Add(id);
        if (provisional.Count <= IncidentStore.MaximumReports) return;
        // Temporary observations have their own budget: recovery must not evict real history.
        var oldest = provisional.OrderBy(candidateId => store.Get(candidateId)?.Report.OccurredAt ?? DateTimeOffset.MinValue).First();
        store.DiscardRecoveredCandidate(oldest);
        provisional.Remove(oldest);
    }

    public void DiscardRecovered(Exception exception, Guid id)
    {
        lock (gate)
        {
            if (!candidates.TryGetValue(exception, out var candidate) || candidate.Id != id || candidate.Terminal) return;
            store.DiscardRecoveredCandidate(id);
            provisional.Remove(id);
            candidates.Remove(exception);
        }
    }

    private sealed class Candidate(Guid id)
    {
        public Guid Id { get; } = id;
        public bool Terminal { get; set; }
    }
}
