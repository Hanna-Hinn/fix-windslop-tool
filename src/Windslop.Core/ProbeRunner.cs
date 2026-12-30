using System.Diagnostics;

namespace Windslop.Core;

/// <summary>
/// Runs the parts of one scan side by side. A probe spends most of its time waiting for Windows to answer (the event log,
/// WMI, the registry, a command), so several can wait at once and the scan ends when the slowest one does.
/// What comes out does not depend on which probe finished first: runs and failures are listed in the order given up front.
/// </summary>
public sealed class ProbeRunner
{
    readonly IReadOnlyList<string> _order;
    readonly Action<string>? _progress;
    readonly SemaphoreSlim _slots;
    readonly object _gate = new();
    readonly List<(ProbeRun Run, CheckResult? Failure)> _done = [];
    readonly List<(long Ticket, string Label)> _running = [];
    long _tickets;
    string? _shown;

    /// <param name="order">The probe ids in the order their runs and failures are listed.</param>
    /// <param name="limit">How many probes may run at the same moment. 1 runs them one after another.</param>
    /// <param name="progress">Told what the scan is doing: the label of the probe that has been running the longest.</param>
    public ProbeRunner(IReadOnlyList<string> order, int limit, Action<string>? progress = null)
    {
        _order = order;
        _progress = progress;
        _slots = new SemaphoreSlim(Math.Max(1, limit));
    }

    /// <summary>
    /// Enough to overlap the waiting, few enough that a small PC does not stall while it is scanned: the answers come from
    /// Windows services that every other program on the PC also depends on.
    /// </summary>
    public static int DefaultLimit => Math.Clamp(Environment.ProcessorCount, 2, 6);

    /// <summary>
    /// Runs one probe on the calling thread, once a slot is free. One broken probe must not take the whole scan down:
    /// it yields null and becomes a "not checked" entry instead. How each probe went is kept too: a probe that is slow or
    /// fails on one kind of PC is how the scan gets better.
    /// </summary>
    public T? Step<T>(string label, string category, string id, string title, Func<T> probe) where T : class
    {
        _slots.Wait();
        var ticket = Enter(label);
        var timer = Stopwatch.StartNew();
        try
        {
            var facts = probe();
            Leave(ticket, new ProbeRun(id, (int)timer.ElapsedMilliseconds, true), null);
            return facts;
        }
        catch (Exception e)
        {
            Leave(ticket, new ProbeRun(id, (int)timer.ElapsedMilliseconds, false, e.GetType().Name),
                new CheckResult(id, title, Severity.NotChecked, "Could not be read",
                    "This check failed to run, so it has no result.", [], "Not applicable: nothing was measured.", "Scan again.",
                    [$"{e.GetType().Name}: {e.Message}"])
                { Category = category });
            return null;
        }
        finally { _slots.Release(); }
    }

    /// <summary>Starts work that runs beside the others. It gets a thread of its own, because it mostly waits.</summary>
    public static Task<T> Start<T>(Func<T> work) =>
        Task.Factory.StartNew(work, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

    /// <summary>Starts one probe beside the others. The task never fails: a broken probe yields null.</summary>
    public Task<T?> Start<T>(string label, string category, string id, string title, Func<T> probe) where T : class =>
        Start(() => Step(label, category, id, title, probe));

    /// <summary>How each probe went, in the order given up front.</summary>
    public IReadOnlyList<ProbeRun> Runs
    {
        get { lock (_gate) return _done.Select(d => d.Run).OrderBy(r => Place(r.Id)).ToList(); }
    }

    /// <summary>A "not checked" entry for each probe that failed, in the order given up front.</summary>
    public IReadOnlyList<CheckResult> Failures
    {
        get { lock (_gate) return _done.Where(d => d.Failure != null).OrderBy(d => Place(d.Run.Id)).Select(d => d.Failure!).ToList(); }
    }

    int Place(string id)
    {
        for (var i = 0; i < _order.Count; i++)
            if (_order[i] == id) return i;
        return _order.Count;
    }

    long Enter(string label)
    {
        lock (_gate)
        {
            var ticket = ++_tickets;
            _running.Add((ticket, label));
            Show();
            return ticket;
        }
    }

    void Leave(long ticket, ProbeRun run, CheckResult? failure)
    {
        lock (_gate)
        {
            _running.RemoveAll(r => r.Ticket == ticket);
            _done.Add((run, failure));
            Show();
        }
    }

    // Called with the gate held, so two probes cannot report out of turn. The callbacks only queue a line of text.
    void Show()
    {
        if (_progress == null || _running.Count == 0 || _running[0].Label == _shown) return;
        _shown = _running[0].Label;
        _progress(_shown);
    }
}
