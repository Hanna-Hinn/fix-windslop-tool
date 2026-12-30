using System.Diagnostics;
using Windslop.Core;

namespace Windslop.Core.Tests;

public class ProcessProbeTests
{
    // The scan used to read each program's processor time one by one in a slow loop that ran for seconds after the
    // measuring pause, and then divided by the length of the pause alone. Programs came out several times busier than they were.
    [Fact]
    public void A_program_that_keeps_one_processor_busy_is_not_reported_as_using_several()
    {
        if (!OperatingSystem.IsWindows()) return;

        // A command prompt that loops forever has one thread, so it can never use more than one processor.
        using var busy = Process.Start(new ProcessStartInfo("cmd.exe", "/d /c \"for /l %i in (0,0,1) do @rem\"") { UseShellExecute = false, CreateNoWindow = true })!;
        try
        {
            Thread.Sleep(300);
            var facts = Processes.Probe(sampleMs: 400);

            var prompt = Assert.Single(facts.Groups, g => g.Name == "cmd");
            var processors = prompt.CpuPct * Environment.ProcessorCount / 100;
            Assert.True(processors > 0.05, $"The busy program was not measured at all ({processors:F2} processors).");
            Assert.True(processors < 1.6, $"One busy thread was reported as {processors:F1} processors.");
        }
        finally { busy.Kill(entireProcessTree: true); }
    }
}

public class ProcessGroupTests
{
    [Fact]
    public void Processes_of_one_program_are_added_together_under_the_name_people_know()
    {
        var groups = Processes.Group(
        [
            new("chrome", 300, 100),
            new("chrome", 200, 100),
            new("notepad", 50, 0),
        ], processorMs: 1000);

        Assert.Equal(["Chrome", "notepad"], groups.Select(g => g.Name));
        Assert.Equal(new ProcessGroup("Chrome", 2, 500, 20), groups[0]);
        Assert.Equal(new ProcessGroup("notepad", 1, 50, 0), groups[1]);
    }

    [Fact]
    public void The_largest_memory_user_comes_first_whatever_the_processor_use()
    {
        var groups = Processes.Group([new("small", 10, 900), new("large", 1000, 1)], processorMs: 1000);
        Assert.Equal(["large", "small"], groups.Select(g => g.Name));
    }

    [Fact]
    public void A_reading_that_makes_no_sense_does_not_take_processor_use_below_zero_or_divide_by_nothing()
    {
        var groups = Processes.Group([new("odd", 10, -50), new("odd", 10, 30)], processorMs: 0);
        Assert.Equal(20, Assert.Single(groups).PrivateBytes);
        Assert.True(double.IsFinite(groups[0].CpuPct) && groups[0].CpuPct >= 0);
    }
}

public class ProbeRunnerTests
{
    sealed record Facts(string Value);

    static readonly string[] Order = ["first", "second", "third"];

    [Fact]
    public async Task Runs_are_listed_in_the_order_given_not_the_order_they_finish_in()
    {
        var run = new ProbeRunner(Order, limit: 3);
        using var release = new ManualResetEventSlim();

        var slow = run.Start("Slow", "device", "first", "First", () => { release.Wait(TimeSpan.FromSeconds(10)); return new Facts("slow"); });
        var quick = run.Start("Quick", "device", "third", "Third", () => new Facts("quick"));
        Assert.Equal("quick", (await quick)!.Value);
        var middle = run.Start("Middle", "device", "second", "Second", () => new Facts("middle"));
        Assert.Equal("middle", (await middle)!.Value);
        release.Set();
        Assert.Equal("slow", (await slow)!.Value);

        Assert.Equal(Order, run.Runs.Select(r => r.Id));
        Assert.All(run.Runs, r => Assert.True(r.Ok));
        Assert.Empty(run.Failures);
    }

    [Fact]
    public async Task A_probe_that_breaks_becomes_a_not_checked_entry_and_the_others_still_run()
    {
        var run = new ProbeRunner(Order, limit: 2);

        var broken = run.Start<Facts>("Breaking", "security", "second", "Second thing", () => throw new InvalidOperationException("no such class"));
        var fine = run.Start("Working", "device", "first", "First thing", () => new Facts("fine"));

        Assert.Null(await broken);
        Assert.Equal("fine", (await fine)!.Value);

        Assert.Equal(["first", "second"], run.Runs.Select(r => r.Id));
        Assert.Equal(new ProbeRun("second", run.Runs[1].Milliseconds, false, "InvalidOperationException"), run.Runs[1]);

        var failure = Assert.Single(run.Failures);
        Assert.Equal("second", failure.Id);
        Assert.Equal("Second thing", failure.Title);
        Assert.Equal(Severity.NotChecked, failure.Severity);
        Assert.Equal("security", failure.Category);
        Assert.Equal(["InvalidOperationException: no such class"], failure.Raw);
    }

    [Fact]
    public void Failures_are_listed_in_the_order_given_too()
    {
        var run = new ProbeRunner(Order, limit: 1);
        Assert.Null(run.Step<Facts>("C", "device", "third", "Third", () => throw new IOException("c")));
        Assert.Null(run.Step<Facts>("A", "device", "first", "First", () => throw new IOException("a")));
        Assert.Equal(["first", "third"], run.Failures.Select(f => f.Id));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    public async Task No_more_probes_run_at_the_same_moment_than_the_limit_allows(int limit)
    {
        var ids = Enumerable.Range(0, 12).Select(i => $"probe{i}").ToArray();
        var run = new ProbeRunner(ids, limit);
        int now = 0, most = 0;

        var tasks = ids.Select(id => run.Start(id, "device", id, id, () =>
        {
            var mine = Interlocked.Increment(ref now);
            int seen;
            while (mine > (seen = Volatile.Read(ref most)) && Interlocked.CompareExchange(ref most, mine, seen) != seen) { }
            Thread.Sleep(20);
            Interlocked.Decrement(ref now);
            return new Facts(id);
        })).ToArray();
        await Task.WhenAll(tasks);

        Assert.InRange(most, 1, limit);
        Assert.Equal(ids, run.Runs.Select(r => r.Id));
    }

    [Fact]
    public async Task With_room_for_several_probes_they_do_run_at_the_same_moment()
    {
        var ids = Enumerable.Range(0, 4).Select(i => $"probe{i}").ToArray();
        var run = new ProbeRunner(ids, limit: 4);
        using var all = new Barrier(4);

        // Each probe waits until all four are inside. One after another, they would never meet.
        var tasks = ids.Select(id => run.Start(id, "device", id, id, () => new Facts(all.SignalAndWait(TimeSpan.FromSeconds(10)) ? "met" : "alone"))).ToArray();
        Assert.All(await Task.WhenAll(tasks), facts => Assert.Equal("met", facts!.Value));
    }

    [Fact]
    public async Task Progress_names_the_probe_that_has_been_running_longest_and_moves_on_when_it_ends()
    {
        var shown = new List<string>();
        var run = new ProbeRunner(Order, limit: 2, label => shown.Add(label));
        using var firstIn = new ManualResetEventSlim();
        using var secondIn = new ManualResetEventSlim();
        using var endFirst = new ManualResetEventSlim();
        using var endSecond = new ManualResetEventSlim();

        var first = run.Start("Reading the first thing", "device", "first", "First", () => { firstIn.Set(); endFirst.Wait(TimeSpan.FromSeconds(10)); return new Facts("1"); });
        Assert.True(firstIn.Wait(TimeSpan.FromSeconds(10)));
        var second = run.Start("Reading the second thing", "device", "second", "Second", () => { secondIn.Set(); endSecond.Wait(TimeSpan.FromSeconds(10)); return new Facts("2"); });
        Assert.True(secondIn.Wait(TimeSpan.FromSeconds(10)));

        // Two are running: the line still names the one that started first.
        Assert.Equal(["Reading the first thing"], shown);

        endFirst.Set();
        await first;
        Assert.Equal(["Reading the first thing", "Reading the second thing"], shown);

        endSecond.Set();
        await second;
        Assert.Equal(2, shown.Count);
    }

    [Fact]
    public void The_default_limit_stays_small_on_any_pc()
    {
        Assert.InRange(ProbeRunner.DefaultLimit, 2, 6);
    }
}
