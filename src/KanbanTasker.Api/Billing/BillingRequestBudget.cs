using System.Net;

namespace KanbanTasker.Api.Billing;

internal enum BillingRequestWork { Preparing, Sending }

/// <summary>One bounded, queue-free budget shared by this process's typed Billing gateways.</summary>
internal sealed class BillingRequestBudget(BillingOptions options, ILogger? diagnosticLogger = null)
{
    private readonly Lane requests = new(options.MaximumConcurrentRequests, diagnosticLogger, BillingAdmissionPhase.HttpRequest);
    private readonly Lane diagnostics = new(options.MaximumConcurrentDiagnostics, diagnosticLogger, BillingAdmissionPhase.HttpDiagnostic);

    public IDisposable? TryEnterRefresh() => requests.TryEnterRefresh();

    public IDisposable Enter(bool diagnostic, CancellationToken cancellationToken,
        BillingRequestWork work = BillingRequestWork.Sending)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return (diagnostic ? diagnostics : requests).Enter(work);
    }

    private sealed class Lane(int maximum, ILogger? logger, BillingAdmissionPhase phase)
    {
        private int active;
        private int preparing;
        private int sending;

        public IDisposable? TryEnterRefresh()
        {
            var observed = Volatile.Read(ref active);
            // Never consume the last foreground permit or queue behind a user.
            if (maximum is < 2 or > 1024 || observed >= maximum - 1 ||
                Interlocked.CompareExchange(ref active, observed + 1, observed) != observed) return null;
            Interlocked.Increment(ref preparing);
            return new Permit(this, BillingRequestWork.Preparing);
        }

        public IDisposable Enter(BillingRequestWork work)
        {
            if (maximum is < 1 or > 1024)
            {
                throw new InvalidOperationException("Billing concurrency limits must be between 1 and 1024.");
            }

            if (Interlocked.Increment(ref active) <= maximum)
            {
                var permit = new Permit(this, work);
                Interlocked.Increment(ref Counter(work));
                return permit;
            }

            var observedActive = Interlocked.Decrement(ref active);
            // Independent atomic reads are a bounded observation, not an atomic partition.
            BillingAdmissionDiagnostic.Report(logger, phase, observedActive, maximum,
                Math.Clamp(Volatile.Read(ref preparing), 0, maximum),
                Math.Clamp(Volatile.Read(ref sending), 0, maximum));
            throw new BillingGatewayException(HttpStatusCode.ServiceUnavailable, "Billing temporarily busy",
                "Billing request capacity is temporarily unavailable. Check the operation status before retrying.",
                null, null, "billing_capacity_unavailable", TimeSpan.FromSeconds(1));
        }

        private ref int Counter(BillingRequestWork work)
        {
            if (work == BillingRequestWork.Preparing) return ref preparing;
            return ref sending;
        }

        private sealed class Permit(Lane owner, BillingRequestWork work) : IDisposable
        {
            private Lane? current = owner;

            public void Dispose()
            {
                var lane = Interlocked.Exchange(ref current, null);
                if (lane is not null)
                {
                    Interlocked.Decrement(ref lane.Counter(work));
                    Interlocked.Decrement(ref lane.active);
                }
            }
        }
    }
}
