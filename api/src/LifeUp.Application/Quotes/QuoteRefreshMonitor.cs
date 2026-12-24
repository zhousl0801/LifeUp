namespace LifeUp.Application.Quotes;

public sealed class QuoteRefreshMonitor
{
    private readonly object _lock = new();
    private bool _isRunning;
    private string? _runningTrigger;
    private QuoteRefreshRunDto? _lastRun;
    private long _businessChangeVersion;
    private long _statusChangeVersion;
    private bool _schedulerEnabled;
    private int _intervalSeconds;
    private DateTimeOffset? _nextRunAt;

    public bool IsRunning
    {
        get
        {
            lock (_lock)
            {
                return _isRunning;
            }
        }
    }

    public bool TryBegin(string trigger)
    {
        lock (_lock)
        {
            if (_isRunning)
            {
                return false;
            }

            _isRunning = true;
            _runningTrigger = trigger;

            return true;
        }
    }

    public QuoteRefreshRunDto Complete(QuoteRefreshRunDto run)
    {
        lock (_lock)
        {
            if (run.BusinessChanged || run.Updated > 0 || run.ConfirmedBuys > 0)
            {
                _businessChangeVersion++;
            }

            if (run.StatusChanged)
            {
                _statusChangeVersion++;
            }

            var completedRun = run with
            {
                BusinessChangeVersion = _businessChangeVersion,
                StatusChangeVersion = _statusChangeVersion
            };

            _lastRun = completedRun;
            _isRunning = false;
            _runningTrigger = null;

            return completedRun;
        }
    }

    public void SetSchedule(bool enabled, int intervalSeconds, DateTimeOffset? nextRunAt)
    {
        lock (_lock)
        {
            _schedulerEnabled = enabled;
            _intervalSeconds = intervalSeconds;
            _nextRunAt = nextRunAt;
        }
    }

    public QuoteRefreshMonitorSnapshot Snapshot()
    {
        lock (_lock)
        {
            return new QuoteRefreshMonitorSnapshot(
                _isRunning,
                _runningTrigger,
                _lastRun,
                _schedulerEnabled,
                _intervalSeconds,
                _nextRunAt,
                _businessChangeVersion,
                _statusChangeVersion);
        }
    }
}

public sealed record QuoteRefreshMonitorSnapshot(
    bool IsRunning,
    string? RunningTrigger,
    QuoteRefreshRunDto? LastRun,
    bool SchedulerEnabled,
    int IntervalSeconds,
    DateTimeOffset? NextRunAt,
    long BusinessChangeVersion = 0,
    long StatusChangeVersion = 0);
