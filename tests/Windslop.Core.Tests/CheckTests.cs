using Windslop.Core;
using Xunit;

namespace Windslop.Core.Tests;

public class ShutdownTests
{
    static readonly DateTime Now = new(2026, 12, 29, 18, 0, 0);

    static ShutdownFacts Facts(params UncleanShutdown[] shutdowns) =>
        new(new DateTime(2026, 8, 27), shutdowns, [], [], []);

    [Fact]
    public void No_forced_shutdowns_is_healthy()
    {
        var check = Shutdowns.Check(Facts(), Now);
        Assert.Equal(Severity.Healthy, check.Severity);
        Assert.Equal("No forced shutdowns", check.Metric);
    }

    [Fact]
    public void Three_in_thirty_days_is_critical_and_blames_sleep_when_most_were_mid_transition()
    {
        var check = Shutdowns.Check(Facts(
            new UncleanShutdown(Now.AddDays(-1), 0, 4, true),
            new UncleanShutdown(Now.AddDays(-5), 0, 4, true),
            new UncleanShutdown(Now.AddDays(-9), 0x113, 0, false)), Now);
        Assert.Equal(Severity.Critical, check.Severity);
        Assert.Equal("Freezes around sleep and hibernate", check.Title);
        Assert.Contains(check.Evidence, e => e.StartsWith("2 of the 3 happened in the middle of a sleep transition"));
    }

    [Fact]
    public void An_old_one_is_only_a_warning()
    {
        var check = Shutdowns.Check(Facts(new UncleanShutdown(Now.AddDays(-60), 0, 0, false)), Now);
        Assert.Equal(Severity.Warning, check.Severity);
        Assert.Equal("Forced shutdowns", check.Title);
    }

    [Fact]
    public void Trigger_uses_the_last_sleep_event_of_the_session_that_crashed()
    {
        var crash = new UncleanShutdown(new DateTime(2026, 12, 29, 15, 8, 49), 0, 4, true);
        var facts = new ShutdownFacts(null, [crash],
            SleepEvents:
            [
                new PowerEvent(new DateTime(2026, 12, 29, 9, 0, 0), 42, 0),   // lid, earlier in the same session
                new PowerEvent(new DateTime(2026, 12, 29, 11, 10, 53), 42, 6), // sleep to hibernate, the last one
                new PowerEvent(new DateTime(2026, 12, 28, 22, 0, 0), 42, 4),  // previous session, must be ignored
            ],
            Boots: [new DateTime(2026, 12, 29, 15, 8, 36), new DateTime(2026, 12, 29, 8, 0, 0)],
            Bugchecks: []);
        Assert.Equal("hibernate", Shutdowns.Trigger(crash, facts));
    }

    [Fact]
    public void Trigger_without_a_sleep_transition_is_a_blue_screen_or_plain_use()
    {
        var facts = Facts();
        Assert.Equal("bluescreen", Shutdowns.Trigger(new UncleanShutdown(Now, 0x113, 0, false), facts));
        Assert.Equal("awake", Shutdowns.Trigger(new UncleanShutdown(Now, 0, 0, true), facts));
    }

    [Fact]
    public void Per_month_starts_at_the_log_start_and_marks_that_month_partial()
    {
        var bars = Shutdowns.PerMonth(Facts(
            new UncleanShutdown(new DateTime(2026, 8, 28), 0, 4, true),
            new UncleanShutdown(new DateTime(2026, 12, 2), 0, 4, true),
            new UncleanShutdown(new DateTime(2026, 12, 3), 0, 4, true)), Now);
        Assert.Equal(["Aug", "Sep", "Oct", "Nov", "Dec"], bars.Select(b => b.Label));
        Assert.Equal([1d, 0d, 0d, 0d, 2d], bars.Select(b => b.Value));
        Assert.True(bars[0].Partial);
        Assert.False(bars[4].Partial);
    }

    [Fact]
    public void Bugcheck_text_is_parsed_to_its_code()
    {
        var b = Shutdowns.ParseBugcheck(Now, "0x00000113 (0x0000000000000019, 0x0000000000000002, 0x00000000000010de, 0x00000000000028e1)");
        Assert.NotNull(b);
        Assert.Equal(0x113, b!.Code);
        Assert.Null(Shutdowns.ParseBugcheck(Now, ""));
    }
}

public class BatteryTests
{
    const string Report = """
        <BatteryReport xmlns="http://schemas.microsoft.com/battery/2012">
          <Batteries><Battery><Id>L23M4PK4</Id><DesignCapacity>60000</DesignCapacity><FullChargeCapacity>55420</FullChargeCapacity><CycleCount>529</CycleCount></Battery></Batteries>
          <RuntimeEstimates>
            <DesignCapacity><Capacity>60000</Capacity><ActiveRuntime>PT1H39M27S</ActiveRuntime></DesignCapacity>
            <FullChargeCapacity><Capacity>55420</Capacity><ActiveRuntime>PT1H31M51S</ActiveRuntime></FullChargeCapacity>
          </RuntimeEstimates>
        </BatteryReport>
        """;

    [Fact]
    public void Parses_capacity_cycles_and_runtime()
    {
        var f = Battery.Parse(Report);
        Assert.NotNull(f);
        Assert.Equal(60000, f!.DesignMwh);
        Assert.Equal(55420, f.FullMwh);
        Assert.Equal(529, f.Cycles);
        Assert.Equal(92, f.RuntimeMinutes);
        Assert.Equal(92.4, Battery.HealthPct(f));
        Assert.Equal(36, Battery.AvgWatts(f));
    }

    [Fact]
    public void A_report_without_a_battery_gives_nothing()
    {
        Assert.Null(Battery.Parse("""<BatteryReport xmlns="http://schemas.microsoft.com/battery/2012"><Batteries /></BatteryReport>"""));
        Assert.Null(Battery.Parse("not xml"));
    }

    [Fact]
    public void A_healthy_battery_with_a_short_runtime_is_a_drain_warning_not_a_wear_warning()
    {
        var check = Battery.Check(Battery.Parse(Report)!);
        Assert.Equal(Severity.Warning, check.Severity);
        Assert.Equal("Battery drains fast", check.Title);
        Assert.Equal("1 h 32 min per charge", check.Metric);
    }

    [Fact]
    public void A_worn_battery_is_reported_as_worn()
    {
        var check = Battery.Check(new BatteryFacts("x", 60000, 27000, 900, 200));
        Assert.Equal(Severity.Critical, check.Severity);
        Assert.Equal("Battery is worn", check.Title);
    }
}

public class GraphicsTests
{
    static readonly DateTime Now = new(2026, 12, 29, 17, 20, 0);
    static readonly DateTime Boot = new(2026, 12, 29, 17, 11, 41);

    static GpuAdapter Card(string name, bool present, DateTime? arrival = null, DateTime? removal = null) =>
        new(name, @"PCI\X", present, "1.0", null, arrival, removal);

    static GraphicsFacts Facts(IReadOnlyList<GpuAdapter> adapters, bool onBattery, IReadOnlyList<PowerChange>? power = null, IReadOnlyList<Bugcheck>? bugchecks = null) =>
        new(adapters, [], [], [], bugchecks ?? [], Boot, onBattery, power ?? []);

    [Fact]
    public void A_card_powered_down_after_switching_to_battery_is_not_a_fault()
    {
        var facts = Facts(
            [Card("Intel UHD", true, Boot), Card("RTX 4050", false, Boot.AddSeconds(2), Boot.AddSeconds(99))],
            onBattery: true,
            power: [new PowerChange(Boot.AddSeconds(23), AcOnline: false)]);
        var check = Graphics.Check(facts, Now);
        Assert.Equal(Severity.Healthy, check.Severity);
        Assert.Contains(check.Evidence, e => e.Contains("switched off right now because the PC is on battery"));
    }

    [Fact]
    public void A_card_powered_down_on_battery_is_not_a_fault_even_when_the_pc_slept_between_the_unplug_and_the_removal()
    {
        // Unplugged 79 minutes after startup and asleep seconds later: Windows only removed the card when it next ran, 20 minutes on.
        var facts = Facts(
            [Card("Intel UHD", true, Boot), Card("RTX 4050", false, Boot.AddMinutes(25), Boot.AddMinutes(99))],
            onBattery: true,
            power: [new PowerChange(Boot.AddSeconds(23), false), new PowerChange(Boot.AddMinutes(25), true), new PowerChange(Boot.AddMinutes(79), false)]);
        var check = Graphics.Check(facts, Boot.AddHours(16));
        Assert.NotEqual("Graphics card not detected", check.Title);
        Assert.Contains(check.Evidence, e => e.Contains("because the PC is on battery"));
    }

    [Fact]
    public void A_card_that_vanished_while_on_the_charger_stays_flagged_even_if_the_pc_was_unplugged_later()
    {
        var facts = Facts(
            [Card("Intel UHD", true, Boot), Card("RTX 4050", false, Boot.AddSeconds(2), Boot.AddMinutes(30))],
            onBattery: true,
            power: [new PowerChange(Boot.AddSeconds(20), true), new PowerChange(Boot.AddMinutes(60), false)]);
        Assert.Equal("Graphics card not detected", Graphics.Check(facts, Boot.AddHours(2)).Title);
    }

    [Fact]
    public void A_card_that_vanishes_on_mains_power_is_flagged_as_not_detected()
    {
        var facts = Facts([Card("Intel UHD", true, Boot), Card("RTX 4050", false, Boot.AddSeconds(2), Boot.AddSeconds(99))], onBattery: false);
        var check = Graphics.Check(facts, Now);
        Assert.Equal(Severity.Warning, check.Severity);
        Assert.Equal("Graphics card not detected", check.Title);
    }

    [Fact]
    public void A_recent_graphics_blue_screen_is_critical()
    {
        var facts = Facts([Card("RTX 4050", true, Boot)], onBattery: false, bugchecks: [new Bugcheck(Now.AddDays(-2), 0x113, "0x00000113 (...)")]);
        var check = Graphics.Check(facts, Now);
        Assert.Equal(Severity.Critical, check.Severity);
        Assert.Equal("Graphics driver trouble", check.Title);
    }

    [Fact]
    public void A_card_removed_in_an_earlier_session_is_ignored()
    {
        var facts = Facts([Card("Intel UHD", true, Boot), Card("Old eGPU", false, Boot.AddDays(-40), Boot.AddDays(-39))], onBattery: false);
        Assert.Equal(Severity.Healthy, Graphics.Check(facts, Now).Severity);
    }

    [Fact]
    public void A_card_the_switching_check_is_already_waiting_for_is_not_reported_twice()
    {
        // Removed on battery, charger plugged in since, still away. On its own this check calls that "not detected".
        var facts = Facts(
            [Card("Intel UHD", true, Boot), Card("RTX 4050", false, Boot.AddSeconds(2), Boot.AddMinutes(30))],
            onBattery: false,
            power: [new PowerChange(Boot.AddMinutes(20), false), new PowerChange(Boot.AddMinutes(60), true)]);
        Assert.Equal("Graphics card not detected", Graphics.Check(facts, Boot.AddHours(2)).Title);

        var check = Graphics.Check(facts, Boot.AddHours(2), switchedOff: true);
        Assert.Equal(Severity.Healthy, check.Severity);
        Assert.Contains(check.Evidence, e => e.Contains("has not come back since the charger was plugged in"));
    }
}

public class GpuSwitchingTests
{
    static readonly DateTime Day = new(2026, 12, 29);
    static DateTime At(string time, int addDays = 0) => Day.AddDays(addDays) + TimeSpan.Parse(time, System.Globalization.CultureInfo.InvariantCulture);
    static SwitchEvent E(string time, SwitchKind kind, int addDays = 0) => new(At(time, addDays), kind);

    static SwitchFacts Facts(IEnumerable<SwitchEvent> events, bool cardPresent = true, bool onBattery = false) =>
        new("RTX 4050", "0x0001.0x00.0x00", cardPresent, onBattery, events.ToList());

    [Fact]
    public void The_registry_location_and_the_log_lines_of_a_slot_are_matched_up()
    {
        Assert.Equal("0x0001.0x00.0x00", GpuSwitching.Slot(@"@System32\drivers\pci.sys,#65536;PCI bus %1, device %2, function %3;(1,0,0)"));
        Assert.Equal("0x0000.0x1c.0x07", GpuSwitching.Slot("(0,28,7)"));
        Assert.Null(GpuSwitching.Slot("somewhere else"));
        Assert.Null(GpuSwitching.Slot(null));

        Assert.Equal(("0x0001.0x00.0x00", true), GpuSwitching.ParseSlotChange("[PDO] (0x0001.0x00.0x00): Finish state transition to STARTED"));
        Assert.Equal(("0x0000.0x1c.0x07", false), GpuSwitching.ParseSlotChange("[PDO] (0x0000.0x1C.0x07): Finish state transition to REMOVED"));
        Assert.Equal(("0x0001.0x00.0x00", false), GpuSwitching.ParseSlotChange("[PDO] (0x0001.0x00.0x00): Finish state transition to UNINITIALIZED"));
        // The matching "Begin" line would count every change twice.
        Assert.Null(GpuSwitching.ParseSlotChange("[PDO] (0x0001.0x00.0x00): Begin state transition from UNINITIALIZED to STARTED"));
    }

    [Fact]
    public void Plugging_back_in_without_hibernating_counts_as_the_same_session()
    {
        var stats = GpuSwitching.Analyze(Facts([
            E("17:12:04", SwitchKind.Unplug), E("17:13:20", SwitchKind.CardOff), E("17:36:18", SwitchKind.Plug), E("17:36:27", SwitchKind.CardOn)]));
        var r = Assert.Single(stats.Returns);
        Assert.Equal(ReturnSituation.SameSession, r.Situation);
        Assert.Equal(9, r.Seconds);
        Assert.Null(stats.Waiting);
    }

    [Fact]
    public void Waking_from_hibernate_with_the_charger_in_is_its_own_situation()
    {
        // The charger went in while the laptop was hibernated, so Windows logs it in the same second as the resume.
        var stats = GpuSwitching.Analyze(Facts([
            E("22:00:12", SwitchKind.Unplug), E("22:00:12", SwitchKind.Sleep), E("22:20:35", SwitchKind.CardOff), E("22:20:36", SwitchKind.Hibernate),
            E("09:58:32", SwitchKind.Plug, 1), E("09:58:32", SwitchKind.ResumeFromHibernate, 1), E("10:03:36", SwitchKind.CardOn, 1)]));
        var r = Assert.Single(stats.Returns);
        Assert.Equal(ReturnSituation.ResumedOnCharger, r.Situation);
        Assert.Equal(304, r.Seconds);
        Assert.Equal(1, stats.Removals);
        Assert.Equal(1, stats.RemovalsAtHibernate);
    }

    [Fact]
    public void A_removal_that_hibernate_cut_short_and_finished_at_the_resume_is_still_counted()
    {
        var stats = GpuSwitching.Analyze(Facts([
            E("15:00:00", SwitchKind.CardOn), E("17:15:19", SwitchKind.Hibernate),
            E("20:25:16", SwitchKind.Plug), E("20:25:17", SwitchKind.ResumeFromHibernate), E("20:25:17", SwitchKind.CardOff), E("20:26:47", SwitchKind.CardOn)]));
        var r = Assert.Single(stats.Returns);
        Assert.Equal(ReturnSituation.ResumedOnCharger, r.Situation);
        Assert.Equal(91, r.Seconds);
    }

    [Fact]
    public void Waking_on_battery_and_plugging_in_later_with_no_card_since_is_the_open_wait()
    {
        var events = new[] {
            E("18:30:20", SwitchKind.Unplug), E("18:30:24", SwitchKind.Sleep), E("18:50:41", SwitchKind.CardOff), E("18:50:42", SwitchKind.Hibernate),
            E("09:10:19", SwitchKind.ResumeFromHibernate, 1), E("09:39:09", SwitchKind.Plug, 1) };
        var stats = GpuSwitching.Analyze(Facts(events, cardPresent: false));
        var r = Assert.Single(stats.Returns);
        Assert.Equal(ReturnSituation.ResumedOnBattery, r.Situation);
        Assert.Null(r.Seconds);
        Assert.True(r.Open);
        Assert.Same(r, stats.Waiting);

        // Unplugged again since, or the card is present after all: nothing is being waited for.
        Assert.Null(GpuSwitching.Analyze(Facts(events, cardPresent: false, onBattery: true)).Waiting);
        Assert.Null(GpuSwitching.Analyze(Facts(events, cardPresent: true)).Waiting);
    }

    [Fact]
    public void A_card_that_was_not_back_before_the_next_unplug_is_closed_as_never_back()
    {
        var stats = GpuSwitching.Analyze(Facts([
            E("08:40:00", SwitchKind.CardOff), E("08:40:01", SwitchKind.Hibernate), E("09:12:00", SwitchKind.ResumeFromHibernate),
            E("09:25:50", SwitchKind.Plug), E("09:38:30", SwitchKind.Unplug), E("11:00:00", SwitchKind.CardOn)]));
        var r = Assert.Single(stats.Returns);
        Assert.Null(r.Seconds);
        Assert.False(r.Open);
    }

    [Fact]
    public void Plugging_in_while_the_card_is_present_or_after_a_restart_is_not_a_return()
    {
        Assert.Empty(GpuSwitching.Analyze(Facts([E("10:00:00", SwitchKind.CardOn), E("11:00:00", SwitchKind.Unplug), E("11:00:20", SwitchKind.Plug)])).Returns);
        Assert.Empty(GpuSwitching.Analyze(Facts([
            E("10:00:00", SwitchKind.CardOff), E("12:00:00", SwitchKind.Boot), E("12:00:30", SwitchKind.CardOn), E("12:05:00", SwitchKind.Plug)])).Returns);
    }

    /// <summary>n removals at hibernate, each followed by a resume on battery and a charger m seconds later, with the card back after the given wait.</summary>
    static List<SwitchEvent> AfterHibernate(int n, int? secondsToBack, int startDay = -30)
    {
        var list = new List<SwitchEvent>();
        for (var i = 0; i < n; i++)
        {
            var d = startDay + i;
            list.AddRange([E("08:00:00", SwitchKind.CardOn, d), E("20:00:00", SwitchKind.Unplug, d), E("20:20:00", SwitchKind.CardOff, d), E("20:20:01", SwitchKind.Hibernate, d),
                E("22:00:00", SwitchKind.ResumeFromHibernate, d), E("22:30:00", SwitchKind.Plug, d)]);
            if (secondsToBack is int s) list.Add(new SwitchEvent(At("22:30:00", d).AddSeconds(s), SwitchKind.CardOn));
            list.Add(E("23:50:00", SwitchKind.Unplug, d));
        }
        return list;
    }

    static List<SwitchEvent> SameSession(int n, int secondsToBack, int startDay = -30)
    {
        var list = new List<SwitchEvent>();
        for (var i = 0; i < n; i++)
        {
            var d = startDay + i;
            list.AddRange([E("12:00:00", SwitchKind.Unplug, d), E("12:01:16", SwitchKind.CardOff, d), E("12:40:00", SwitchKind.Plug, d),
                new SwitchEvent(At("12:40:00", d).AddSeconds(secondsToBack), SwitchKind.CardOn)]);
        }
        return list;
    }

    [Fact]
    public void A_card_still_away_minutes_after_the_charger_went_in_is_flagged_with_the_history_behind_it()
    {
        var events = SameSession(6, 3).Concat(AfterHibernate(5, 900)).Concat([
            E("18:50:41", SwitchKind.CardOff), E("18:50:42", SwitchKind.Hibernate), E("09:10:19", SwitchKind.ResumeFromHibernate, 1), E("09:39:09", SwitchKind.Plug, 1)]);
        var facts = Facts(events, cardPresent: false);
        var check = GpuSwitching.Check(facts, GpuSwitching.Analyze(facts), At("09:54:00", 1))!;

        Assert.Equal(GpuSwitching.StuckTitle, check.Title);
        Assert.Equal(Severity.Warning, check.Severity);
        Assert.Equal("Off for 14 min on the charger", check.Metric);
        Assert.Contains(check.Evidence, e => e.Contains("plugged in at 09:39") && e.Contains("14 minutes later"));
        Assert.Contains(check.Evidence, e => e.StartsWith("Charger plugged back in, no hibernate in between") && e.Contains("6 of 6"));
        Assert.Contains(check.Evidence, e => e.StartsWith("Woke from hibernate on battery, charger plugged in later") && e.Contains("0 of 6"));
        Assert.Contains("Restarting", check.Next);
    }

    [Fact]
    public void A_wait_of_under_two_minutes_is_too_early_to_call()
    {
        var events = SameSession(6, 3).Concat([E("18:50:41", SwitchKind.CardOff), E("09:39:09", SwitchKind.Plug, 1)]);
        var facts = Facts(events, cardPresent: false);
        var check = GpuSwitching.Check(facts, GpuSwitching.Analyze(facts), At("09:39:50", 1))!;
        Assert.Equal(Severity.Healthy, check.Severity);
        Assert.Equal("Graphics card switching", check.Title);
    }

    [Fact]
    public void Slow_returns_after_hibernate_are_a_warning_even_when_the_card_is_present_now()
    {
        var facts = Facts(SameSession(6, 3).Concat(AfterHibernate(6, 1500)));
        var check = GpuSwitching.Check(facts, GpuSwitching.Analyze(facts), At("12:00:00", 1))!;
        Assert.Equal(Severity.Warning, check.Severity);
        Assert.Equal("Graphics card is slow to return after hibernate", check.Title);
        Assert.Contains(check.Evidence, e => e.Contains("6 of 12 times the card was switched off in the same seconds as Windows went into hibernate"));
    }

    [Fact]
    public void Reliable_switching_is_healthy_and_a_pc_whose_card_never_switches_gets_no_check()
    {
        var facts = Facts(SameSession(8, 4));
        var check = GpuSwitching.Check(facts, GpuSwitching.Analyze(facts), At("12:00:00", 1))!;
        Assert.Equal(Severity.Healthy, check.Severity);
        Assert.Equal("8 of 8 returns within a minute", check.Metric);

        var desktop = Facts([E("08:00:00", SwitchKind.Boot), E("08:00:20", SwitchKind.CardOn)]);
        Assert.Null(GpuSwitching.Check(desktop, GpuSwitching.Analyze(desktop), At("12:00:00")));
        Assert.Null(GpuSwitching.Graph(desktop, GpuSwitching.Analyze(desktop), At("12:00:00")));
    }

    [Fact]
    public void The_graph_has_one_row_per_situation_split_into_quick_late_and_never()
    {
        var facts = Facts(SameSession(6, 3).Concat(AfterHibernate(4, 900)).Concat(AfterHibernate(2, null, startDay: -10)));
        var graph = GpuSwitching.Graph(facts, GpuSwitching.Analyze(facts), At("12:00:00", 1))!;
        Assert.Equal(3, graph.Rows.Count);
        Assert.Equal((6, 0, 0), (graph.Rows[0].Quick, graph.Rows[0].Late, graph.Rows[0].Never));
        Assert.Equal((0, 0, 0), (graph.Rows[1].Quick, graph.Rows[1].Late, graph.Rows[1].Never));
        Assert.Equal((0, 4, 2), (graph.Rows[2].Quick, graph.Rows[2].Late, graph.Rows[2].Never));
    }
}

public class SecurityAndNetworkTests
{
    static readonly BackgroundFacts NoBackground = new(100, [], [], [], 0, 0, [], []);

    [Fact]
    public void Defender_alone_is_healthy()
    {
        var check = Security.Check(new SecurityFacts(true, [new AntivirusProduct("Windows Defender", true)], []), NoBackground);
        Assert.Equal(Severity.Healthy, check.Severity);
    }

    [Fact]
    public void Nothing_switched_on_is_critical()
    {
        var check = Security.Check(new SecurityFacts(true, [new AntivirusProduct("Windows Defender", false)], []), NoBackground);
        Assert.Equal(Severity.Critical, check.Severity);
    }

    [Fact]
    public void An_unreadable_security_center_is_not_checked_rather_than_guessed()
    {
        Assert.Equal(Severity.NotChecked, Security.Check(new SecurityFacts(false, [], []), NoBackground).Severity);
    }

    [Fact]
    public void A_well_behaved_third_party_antivirus_is_healthy()
    {
        var facts = new SecurityFacts(true, [new AntivirusProduct("Windows Defender", false), new AntivirusProduct("Acme Shield", true)], []);
        Assert.Equal(Severity.Healthy, Security.Check(facts, NoBackground).Severity);
    }

    [Fact]
    public void A_third_party_antivirus_whose_driver_blocks_fast_storage_is_a_warning()
    {
        var background = NoBackground with { Drivers = [new DriverInfo("acmeflt", "Acme Corp", true)] };
        var facts = new SecurityFacts(true, [new AntivirusProduct("Windows Defender", false), new AntivirusProduct("Acme Shield", true)], ["acmeflt"]);
        var check = Security.Check(facts, background);
        Assert.Equal(Severity.Warning, check.Severity);
        Assert.Equal("Third-party antivirus replaced Defender", check.Title);
    }

    [Fact]
    public void Port_exhaustion_on_three_recent_days_is_a_warning_and_less_is_not()
    {
        var now = new DateTime(2026, 12, 29, 18, 0, 0);
        var threeDays = new NetworkFacts([now.AddDays(-1), now.AddDays(-2), now.AddDays(-3)], 20, 50);
        var oneDay = new NetworkFacts([now.AddDays(-1), now.AddDays(-1).AddHours(-2)], 20, 50);
        Assert.Equal(Severity.Warning, Network.Check(threeDays, now).Severity);
        Assert.Equal(Severity.Healthy, Network.Check(oneDay, now).Severity);
    }
}

public class PathTests
{
    [Theory]
    [InlineData("\"C:\\Program Files\\App\\svc.exe\" --service", @"C:\Program Files\App\svc.exe")]
    [InlineData(@"C:\WINDOWS\System32\svchost.exe -k netsvcs -p", @"C:\WINDOWS\System32\svchost.exe")]
    [InlineData(@"C:\WINDOWS\SysWOW64\XtuService.exe", @"C:\WINDOWS\SysWOW64\XtuService.exe")]
    public void Exe_path_is_pulled_out_of_a_command_line(string commandLine, string expected) =>
        Assert.Equal(expected, Files.ExePath(commandLine));

    [Fact]
    public void Driver_paths_are_normalised()
    {
        var win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        Assert.Equal(Path.Combine(win, @"System32\drivers\vgk.sys"), Files.DriverPath(@"\SystemRoot\System32\drivers\vgk.sys"));
        Assert.Equal(@"C:\Program Files\X\y.sys", Files.DriverPath(@"\??\C:\Program Files\X\y.sys"));
        Assert.Equal(Path.Combine(win, @"System32\drivers\npcap.sys"), Files.DriverPath(@"System32\drivers\npcap.sys"));
    }

    [Fact]
    public void Durations_read_naturally()
    {
        Assert.Equal("45 min", Fmt.Duration(45));
        Assert.Equal("2 h", Fmt.Duration(120));
        Assert.Equal("1 h 32 min", Fmt.Duration(92));
    }
}

public class BeforeShutdownTests
{
    [Fact]
    public void Each_group_carries_its_trigger_key_so_the_chart_colour_stays_with_the_trigger()
    {
        var now = new DateTime(2026, 12, 29, 18, 0, 0);
        var facts = new ShutdownFacts(null,
            [new UncleanShutdown(now.AddDays(-1), 0x113, 0, false), new UncleanShutdown(now.AddDays(-2), 0, 0, true), new UncleanShutdown(now.AddDays(-3), 0, 0, true)],
            [], [], []);
        var groups = Shutdowns.BeforeShutdown(facts, now, 60);
        Assert.Equal(["awake", "bluescreen"], groups.Select(g => g.Key));
        Assert.Equal([2d, 1d], groups.Select(g => g.Value));
        Assert.Equal("While the PC was in use", groups[0].Label);
    }
}

public class HardeningTests
{
    static readonly DateTime Now = new(2026, 12, 29, 18, 0, 0);

    [Fact]
    public void Firewall_on_everywhere_is_healthy_and_off_on_public_networks_is_critical()
    {
        Assert.Equal(Severity.Healthy, Firewall.Check(new FirewallFacts(true, true, true, true, [])).Severity);
        var publicOff = Firewall.Check(new FirewallFacts(true, true, false, true, []));
        Assert.Equal(Severity.Critical, publicOff.Severity);
        Assert.Equal("Off for public networks", publicOff.Metric);
        Assert.Equal(Severity.Warning, Firewall.Check(new FirewallFacts(true, false, true, true, [])).Severity);
    }

    [Fact]
    public void Firewall_counts_as_off_when_its_service_is_stopped_even_if_the_settings_say_on()
    {
        Assert.Equal(Severity.Critical, Firewall.Check(new FirewallFacts(true, true, true, ServiceRunning: false, [])).Severity);
    }

    [Fact]
    public void A_third_party_firewall_covers_for_the_windows_one_and_unreadable_settings_are_not_guessed()
    {
        Assert.Equal(Severity.Healthy, Firewall.Check(new FirewallFacts(false, false, false, true, ["Acme Firewall"])).Severity);
        Assert.Equal(Severity.NotChecked, Firewall.Check(new FirewallFacts(null, null, null, null, [])).Severity);
    }

    [Fact]
    public void Updates_are_healthy_when_recent_and_flagged_when_old_failing_or_on_windows_10()
    {
        var recent = new UpdateFacts(Now.AddDays(-1), Now.AddDays(-12), 0, [], false, 26300);
        Assert.Equal(Severity.Healthy, Updates.Check(recent, Now).Severity);
        Assert.Equal("Last update 12 days ago", Updates.Check(recent, Now).Metric);

        Assert.Equal("Windows updates are behind", Updates.Check(recent with { LastWindowsUpdate = Now.AddDays(-90) }, Now).Title);
        Assert.Equal("Updates keep failing", Updates.Check(recent with { Failures30 = 30, Failed = [new FailedUpdate("Some app", 9)] }, Now).Title);
        Assert.Equal("Windows 10 is out of support", Updates.Check(recent with { Build = 19045 }, Now).Title);
        Assert.Equal(Severity.NotChecked, Updates.Check(new UpdateFacts(null, null, 0, [], false, 26300), Now).Severity);
    }

    [Theory]
    [InlineData("2026-12 Cumulative Update for Windows 11 (KB5143579)", true)]
    [InlineData("Security Intelligence Update for Microsoft Defender Antivirus - KB2267602 (Version 1.1)", false)]
    [InlineData("9MV0B5HZVK9Z-Microsoft.GamingApp", false)]
    public void Only_numbered_windows_updates_count_as_windows_updates(string title, bool expected) =>
        Assert.Equal(expected, Updates.IsWindowsUpdate(title));

    [Fact]
    public void Platform_flags_secure_boot_off_and_treats_uac_off_as_critical()
    {
        var allOn = new PlatformFacts(true, 2, true, true, 5, true);
        Assert.Equal(Severity.Healthy, Platform.Check(allOn).Severity);
        Assert.Equal("All 5 protections on", Platform.Check(allOn).Metric);

        var noSecureBoot = Platform.Check(allOn with { SecureBoot = false });
        Assert.Equal(Severity.Warning, noSecureBoot.Severity);
        Assert.Equal("Secure Boot is off", noSecureBoot.Title);

        Assert.Equal(Severity.Critical, Platform.Check(allOn with { Uac = false }).Severity);
        Assert.Equal("User Account Control never asks", Platform.Check(allOn with { UacPrompt = 0 }).Title);
        Assert.Equal("No security chip (TPM)", Platform.Check(allOn with { TpmVersion = 0 }).Title);
    }

    [Fact]
    public void Memory_integrity_off_is_reported_but_is_not_a_warning_by_itself()
    {
        var check = Platform.Check(new PlatformFacts(true, 2, false, true, 5, true));
        Assert.Equal(Severity.Healthy, check.Severity);
        Assert.Equal("1 of 5 protections off", check.Metric);
    }

    [Fact]
    public void An_unencrypted_drive_is_a_warning_on_a_laptop_but_not_on_a_desktop()
    {
        Assert.Equal(Severity.Warning, Encryption.Check(2, "C:", portable: true).Severity);
        Assert.Equal(Severity.Healthy, Encryption.Check(2, "C:", portable: false).Severity);
        Assert.Equal(Severity.Healthy, Encryption.Check(1, "C:", portable: true).Severity);
        Assert.Equal("Drive encryption is paused", Encryption.Check(5, "C:", portable: true).Title);
        Assert.Equal(Severity.NotChecked, Encryption.Check(null, "C:", portable: true).Severity);
    }

    [Fact]
    public void Accounts_flag_guest_builtin_admin_and_a_stored_sign_in_password()
    {
        var fine = new AccountFacts(true, 1, false, false, 1, false, false, true);
        Assert.Equal(Severity.Healthy, Accounts.Check(fine).Severity);
        Assert.Equal("Guest account is on", Accounts.Check(fine with { GuestEnabled = true }).Title);
        Assert.Equal("Built-in Administrator is on", Accounts.Check(fine with { BuiltInAdminEnabled = true }).Title);
        Assert.Equal("Sign-in password is stored on the PC", Accounts.Check(fine with { AutoSignIn = true, AutoSignInPasswordStored = true }).Title);
        // A leftover password value without automatic sign-in switched on is not in use.
        Assert.Equal(Severity.Healthy, Accounts.Check(fine with { AutoSignInPasswordStored = true }).Severity);
        Assert.Equal(Severity.NotChecked, Accounts.Check(fine with { Readable = false }).Severity);
    }

    [Fact]
    public void Remote_desktop_smb1_and_risky_ports_are_warnings_while_a_database_port_is_only_mentioned()
    {
        var quiet = new ExposureFacts(false, false, [135, 445, 5432], [], false, false);
        var check = Exposure.Check(quiet);
        Assert.Equal(Severity.Healthy, check.Severity);
        Assert.Contains(check.Evidence, e => e.Contains("PostgreSQL (5432)"));

        Assert.Equal("Remote Desktop is on", Exposure.Check(quiet with { RemoteDesktop = true, OpenPorts = [3389] }).Title);
        Assert.Equal("Old file sharing (SMB1) is on", Exposure.Check(quiet with { Smb1 = true }).Title);
        Assert.Equal("A risky port is open", Exposure.Check(quiet with { OpenPorts = [23] }).Title);
    }

    [Fact]
    public void Hosts_file_parsing_skips_comments_and_localhost()
    {
        var names = Exposure.ParseHosts(["# comment", "127.0.0.1 localhost", "", "192.168.1.5 host.docker.internal # added by Docker", "0.0.0.0 ads.example tracker.example", "::1 localhost"]);
        Assert.Equal(["host.docker.internal", "ads.example", "tracker.example"], names);
    }

    [Fact]
    public void Out_of_date_antivirus_definitions_are_a_warning()
    {
        var background = new BackgroundFacts(100, [], [], [], 0, 0, [], []);
        var check = Security.Check(new SecurityFacts(true, [new AntivirusProduct("Windows Defender", true, UpToDate: false)], []), background);
        Assert.Equal(Severity.Warning, check.Severity);
        Assert.Equal("Antivirus is out of date", check.Title);
    }
}

public class DeviceAndLogTests
{
    static readonly DateTime Now = new(2026, 12, 29, 18, 0, 0);

    static DeviceFacts Device(IReadOnlyList<DeviceProblem> problems, IReadOnlyList<DegradedDevice>? degraded = null) =>
        new(problems, degraded ?? [], 200, [], 0, 8, 16, null, null, null, [], [], []);

    [Fact]
    public void A_failed_device_is_a_warning_but_a_device_the_user_switched_off_is_not()
    {
        var failed = Devices.Check(Device([new DeviceProblem("USB Camera", "Camera", 43)]));
        Assert.Equal(Severity.Warning, failed.Severity);
        Assert.Contains("USB Camera stopped after reporting a problem.", failed.Evidence);

        var switchedOff = Devices.Check(Device([new DeviceProblem("Bluetooth", "Bluetooth", 22)]));
        Assert.Equal(Severity.Healthy, switchedOff.Severity);
        Assert.Equal("No failed devices", switchedOff.Metric);
    }

    [Fact]
    public void Degraded_software_components_are_mentioned_without_raising_the_severity()
    {
        var check = Devices.Check(Device([], [new DegradedDevice("Tuning Component", 20)]));
        Assert.Equal(Severity.Healthy, check.Severity);
        Assert.Contains(check.Evidence, e => e.Contains("Tuning Component (20)"));
    }

    [Fact]
    public void Hardware_errors_rank_from_memory_faults_down_to_a_noisy_security_chip()
    {
        Assert.Equal(Severity.Healthy, Hardware.Check(new HardwareFacts(0, 0, null, 0, 0, 0, 0)).Severity);
        Assert.Equal(Severity.Critical, Hardware.Check(new HardwareFacts(0, 0, null, 0, 0, 0, MemoryTestFailures: 1)).Severity);
        Assert.Equal(Severity.Critical, Hardware.Check(new HardwareFacts(2, 0, Now, 0, 0, 0, 0)).Severity);
        Assert.Equal("Hardware is correcting errors", Hardware.Check(new HardwareFacts(0, 4, Now, 0, 0, 0, 0)).Title);
        Assert.Equal("Processor is being slowed down", Hardware.Check(new HardwareFacts(0, 0, null, 9, 0, 0, 0)).Title);

        var tpm = Hardware.Check(new HardwareFacts(0, 0, null, 0, 20, 19, 0));
        Assert.Equal(Severity.Warning, tpm.Severity);
        Assert.Equal("Security chip (TPM) errors", tpm.Title);
        Assert.Contains(tpm.Evidence, e => e.Contains("19 of them within two minutes of waking from sleep"));
        // One or two stray errors are not worth a warning.
        Assert.Equal(Severity.Healthy, Hardware.Check(new HardwareFacts(0, 0, null, 0, 2, 0, 0)).Severity);
    }

    static LogFacts LogFacts(IReadOnlyList<LogGroup> groups, IReadOnlyList<AppFault>? apps = null, IReadOnlyList<DateTime>? cleared = null) =>
        new(30, groups, [], [new LogInfo("System", Now.AddDays(-120), 10, 100), new LogInfo("Application", Now.AddDays(-100), 10, 100)], cleared ?? [], apps ?? []);

    [Fact]
    public void A_few_scattered_log_errors_are_normal_but_one_source_repeating_is_flagged()
    {
        var scattered = Logs.Check(LogFacts([new LogGroup("System", "Service Control Manager", 7023, false, 12, Now, ""), new LogGroup("Application", "VSS", 8193, false, 1, Now, "")]), Now);
        Assert.Equal(Severity.Healthy, scattered.Severity);
        Assert.Equal("13 errors in 30 days", scattered.Metric);

        var repeating = Logs.Check(LogFacts([new LogGroup("Application", "Microsoft-Windows-Something", 7, false, 111, Now, "")]), Now);
        Assert.Equal(Severity.Warning, repeating.Severity);
        Assert.Equal("The same errors keep repeating", repeating.Title);
        Assert.Contains(repeating.Evidence, e => e.StartsWith("Something logged the same error 111 times"));
    }

    [Fact]
    public void A_recently_cleared_log_is_flagged_and_an_unreadable_log_is_not_guessed()
    {
        Assert.Equal("A Windows log was cleared", Logs.Check(LogFacts([], cleared: [Now.AddDays(-3)]), Now).Title);
        Assert.Equal(Severity.Healthy, Logs.Check(LogFacts([], cleared: [Now.AddDays(-200)]), Now).Severity);
        var unreadable = new LogFacts(30, [], [], [new LogInfo("System", null, 0, 0)], [], []);
        Assert.Equal(Severity.NotChecked, Logs.Check(unreadable, Now).Severity);
    }

    [Fact]
    public void Common_log_errors_get_a_plain_explanation_and_unknown_ones_get_none()
    {
        Assert.StartsWith("A service stopped unexpectedly", Logs.Hint("Service Control Manager", 7034));
        Assert.Contains("security chip", Logs.Hint("TPM", 15));
        Assert.Equal("", Logs.Hint("SomeVendorService", 0));
    }

    [Fact]
    public void An_app_that_crashes_five_times_is_flagged_and_occasional_crashes_are_not()
    {
        var noisy = Logs.CheckApps(LogFacts([], [new AppFault("game.exe", 10, 0, Now), new AppFault("tool.exe", 0, 3, Now)]));
        Assert.Equal(Severity.Warning, noisy.Severity);
        Assert.Equal("10 crashes, 3 freezes", noisy.Metric);
        Assert.Equal("game.exe: 10 crashes, last on 29 Dec.", noisy.Evidence[0]);

        Assert.Equal(Severity.Healthy, Logs.CheckApps(LogFacts([], [new AppFault("tool.exe", 1, 1, Now)])).Severity);
        Assert.Equal("None", Logs.CheckApps(LogFacts([])).Metric);
    }
}

public class CrossCheckTests
{
    static readonly HardwareFacts Quiet = new(0, 0, null, 0, 0, 0, 0);
    static readonly HardwareFacts ChipErrors = new(0, 0, null, 0, TpmErrors30: 20, TpmErrorsAfterWake: 19, 0);
    static readonly PlatformFacts AllOn = new(true, 2, true, true, 5, true);

    /// <summary>Runs the three checks the rules are about, then the cross-check step, the way the scanner does.</summary>
    static Dictionary<string, CheckResult> Scan(int? encryption, HardwareFacts hardware, PlatformFacts? platform = null)
    {
        platform ??= AllOn;
        var checks = new List<CheckResult> { Encryption.Check(encryption, "C:", portable: true), Hardware.Check(hardware), Platform.Check(platform) };
        return CrossChecks.Apply(checks, new CrossFacts("C:", encryption, platform, hardware)).ToDictionary(c => c.Id);
    }

    [Fact]
    public void Advice_to_encrypt_is_held_back_while_the_security_chip_reports_errors()
    {
        var scan = Scan(encryption: 2, ChipErrors);
        var caution = Assert.Single(scan["encryption"].Cautions);
        Assert.Equal("hardware", caution.See);
        Assert.Contains("20 times in 30 days", caution.Text);
        Assert.Contains("recovery key", caution.Text);
        Assert.StartsWith("Not yet.", scan["encryption"].Next);
        // The finding itself does not change: the drive is still unencrypted, and that is still a warning.
        Assert.Equal(Severity.Warning, scan["encryption"].Severity);
        Assert.Empty(scan["hardware"].Cautions);
    }

    [Fact]
    public void Advice_to_encrypt_stands_when_nothing_else_argues_against_it()
    {
        var alone = Encryption.Check(2, "C:", portable: true);
        var scan = Scan(encryption: 2, Quiet);
        Assert.Empty(scan["encryption"].Cautions);
        Assert.Equal(alone.Next, scan["encryption"].Next);
        // One or two stray chip errors do not hold the advice back either.
        Assert.Empty(Scan(encryption: 2, new HardwareFacts(0, 0, null, 0, 2, 0, 0))["encryption"].Cautions);
    }

    [Fact]
    public void An_encrypted_drive_with_a_failing_security_chip_points_at_the_recovery_key()
    {
        var scan = Scan(encryption: 1, ChipErrors);
        Assert.Equal("hardware", Assert.Single(scan["encryption"].Cautions).See);
        Assert.Contains("recovery key", scan["encryption"].Next);
        // The hardware check advises a firmware update, which can lock an encrypted drive until the key is typed in.
        var hardware = Assert.Single(scan["hardware"].Cautions);
        Assert.Equal("encryption", hardware.See);
        Assert.Contains("firmware (BIOS) update", hardware.Text);
        Assert.StartsWith("First make sure the recovery key", scan["hardware"].Next);
    }

    [Fact]
    public void Secure_boot_comes_before_encryption_and_is_cautioned_once_the_drive_is_encrypted()
    {
        var secureBootOff = AllOn with { SecureBoot = false };

        var before = Scan(encryption: 2, Quiet, secureBootOff);
        Assert.Equal("platform", Assert.Single(before["encryption"].Cautions).See);
        Assert.StartsWith("Turn Secure Boot on first", before["encryption"].Next);
        Assert.Empty(before["platform"].Cautions);

        var after = Scan(encryption: 1, Quiet, secureBootOff);
        Assert.Equal("encryption", Assert.Single(after["platform"].Cautions).See);
        Assert.Contains("recovery key", after["platform"].Cautions[0].Text);
        Assert.Empty(after["encryption"].Cautions);
    }

    [Fact]
    public void Faulty_memory_and_a_missing_security_chip_also_hold_encryption_back()
    {
        var memory = Scan(encryption: 2, new HardwareFacts(0, 0, null, 0, 0, 0, MemoryTestFailures: 1));
        Assert.Contains("memory test", Assert.Single(memory["encryption"].Cautions).Text);
        Assert.StartsWith("Not yet.", memory["encryption"].Next);

        var noChip = Scan(encryption: 2, Quiet, AllOn with { TpmVersion = 0 });
        Assert.Equal("platform", Assert.Single(noChip["encryption"].Cautions).See);
    }

    [Fact]
    public void Nothing_is_added_when_the_encryption_state_or_the_other_facts_are_unknown()
    {
        Assert.All(Scan(encryption: null, ChipErrors, AllOn with { SecureBoot = false }).Values, c => Assert.Empty(c.Cautions));

        var checks = new List<CheckResult> { Encryption.Check(2, "C:", portable: true) };
        var result = CrossChecks.Apply(checks, new CrossFacts("C:", 2, Platform: null, Hardware: null));
        Assert.Empty(result[0].Cautions);
        Assert.Equal(checks[0].Next, result[0].Next);
    }
}

public class AppVersionTests
{
    [Fact]
    public void The_commit_id_is_cut_to_seven_characters()
    {
        Assert.Equal("0.1.0+ff66a3a", AppVersion.Short("0.1.0+ff66a3a0c1d2e3f4a5b6c7d8e9f0a1b2c3d4e5f6"));
    }

    [Fact]
    public void A_version_without_a_commit_id_is_kept_as_it_is()
    {
        Assert.Equal("1.2.3", AppVersion.Short("1.2.3"));
        Assert.Equal("1.2.3-beta.1", AppVersion.Short("1.2.3-beta.1"));
    }

    [Fact]
    public void A_missing_version_says_so()
    {
        Assert.Equal("unknown", AppVersion.Short(null));
        Assert.Equal("unknown", AppVersion.Short(" "));
    }

    [Fact]
    public void The_scanner_reports_a_version()
    {
        Assert.Matches(@"^\d+\.\d+\.\d+", Scanner.ToolVersion);
    }
}

public sealed class ScanOutputTests : IDisposable
{
    readonly string _folder = Directory.CreateTempSubdirectory("windslop-tests-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public void An_elevated_scan_never_replaces_a_file_that_already_exists()
    {
        var file = Path.Combine(_folder, "important.txt");
        File.WriteAllText(file, "keep me");

        Assert.Throws<IOException>(() => ScanOutput.Write(file, "{}", elevated: true));
        Assert.Equal("keep me", File.ReadAllText(file));
    }

    [Fact]
    public void An_elevated_scan_writes_a_new_file()
    {
        var file = Path.Combine(_folder, "scan.json");

        ScanOutput.Write(file, "{\"checks\":[]}", elevated: true);

        Assert.Equal("{\"checks\":[]}", File.ReadAllText(file));
    }

    [Fact]
    public void A_standard_scan_may_replace_its_own_earlier_result()
    {
        var file = Path.Combine(_folder, "scan.json");
        File.WriteAllText(file, "an older and much longer result");

        ScanOutput.Write(file, "{}", elevated: false);

        Assert.Equal("{}", File.ReadAllText(file));
    }

    [Fact]
    public void The_file_has_no_byte_order_mark()
    {
        var file = Path.Combine(_folder, "scan.json");

        ScanOutput.Write(file, "{}", elevated: true);

        Assert.Equal([(byte)'{', (byte)'}'], File.ReadAllBytes(file));
    }
}

public sealed class CrashLogTests : IDisposable
{
    readonly string _folder = Path.Combine(Directory.CreateTempSubdirectory("windslop-tests-").FullName, "logs");

    public void Dispose() => Directory.Delete(Path.GetDirectoryName(_folder)!, recursive: true);

    static Exception Thrown()
    {
        try { throw new InvalidOperationException("The scan helper did not start."); }
        catch (Exception e) { return e; }
    }

    [Fact]
    public void A_crash_is_written_to_a_file_named_after_the_time()
    {
        var file = CrashLog.Write(Thrown(), _folder, "0.1.0+ff66a3a", new DateTime(2026, 12, 30, 9, 39, 9));

        Assert.Equal(Path.Combine(_folder, "crash-20261230-093909.txt"), file);
        Assert.True(File.Exists(file));
    }

    [Fact]
    public void The_file_holds_the_version_and_the_whole_error()
    {
        var file = CrashLog.Write(Thrown(), _folder, "0.1.0+ff66a3a", new DateTime(2026, 12, 30, 9, 39, 9));

        var text = File.ReadAllText(file);
        Assert.Contains("Windslop 0.1.0+ff66a3a", text);
        Assert.Contains("System.InvalidOperationException: The scan helper did not start.", text);
        Assert.Contains(nameof(Thrown), text); // the stack trace
    }

    [Fact]
    public void A_folder_that_cannot_be_written_gives_no_file_and_no_second_crash()
    {
        var blocked = Path.Combine(_folder, "crash<>|.txt", "logs");

        Assert.Equal("", CrashLog.Write(Thrown(), blocked, "0.1.0", new DateTime(2026, 12, 30)));
    }
}
