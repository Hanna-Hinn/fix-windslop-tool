using System.Globalization;
using System.Text.RegularExpressions;

namespace Windslop.Core;

public enum SwitchKind { CardOn, CardOff, Plug, Unplug, Sleep, Hibernate, Boot, ResumeFromHibernate }

public sealed record SwitchEvent(DateTime Time, SwitchKind Kind);

/// <summary>The on/off history of the graphics card a laptop switches to save power, next to charger, sleep and startup events.</summary>
/// <param name="Card">Empty when no graphics card on this PC was ever switched off in the log.</param>
/// <param name="Location">The card's slot as the PCI log writes it, such as 0x0001.0x00.0x00.</param>
public sealed record SwitchFacts(string Card, string Location, bool CardPresent, bool OnBattery, IReadOnlyList<SwitchEvent> Events);

public enum ReturnSituation { SameSession, ResumedOnCharger, ResumedOnBattery }

/// <summary>One time the charger was plugged in while the card was away.</summary>
/// <param name="Seconds">Seconds until the card was back. Null when it was not back before the next unplug, sleep or restart.</param>
/// <param name="Open">Nothing has happened since: the wait is still running.</param>
public sealed record CardReturn(DateTime Plugged, ReturnSituation Situation, int? Seconds, bool Open);

/// <param name="Waiting">The return that is overdue right now: the PC is on the charger and the card is still away.</param>
public sealed record SwitchStats(IReadOnlyList<CardReturn> Returns, int Removals, int RemovalsAtHibernate, CardReturn? Waiting);

/// <summary>
/// Some laptops disconnect the second graphics card on battery and reconnect it on the charger.
/// This check measures, from the log of the card's slot, whether the reconnect actually happens.
/// </summary>
public static partial class GpuSwitching
{
    public const string Id = "gpu-switching";
    public const string StuckTitle = "Graphics card did not come back";

    const string Log = "Microsoft-Windows-PCI/Operational";
    const int HistoryDays = 90;
    const int QuickSeconds = 60;
    /// <summary>A healthy return takes seconds. After this long on the charger the card counts as not back.</summary>
    static readonly TimeSpan StuckAfter = TimeSpan.FromMinutes(2);

    [GeneratedRegex(@"^\[PDO\] \((0x[0-9a-fA-F]{4}\.0x[0-9a-fA-F]{2}\.0x[0-9a-fA-F]{2})\): Finish state transition to (STARTED|REMOVED|UNINITIALIZED)")]
    private static partial Regex SlotChange();

    [GeneratedRegex(@"\((\d+),(\d+),(\d+)\)\s*$")]
    private static partial Regex BusDeviceFunction();

    /// <summary>Turns the registry's "…;(1,0,0)" (bus, device, function) into the form the PCI log uses: 0x0001.0x00.0x00.</summary>
    public static string? Slot(string? locationInformation)
    {
        var m = BusDeviceFunction().Match(locationInformation ?? "");
        if (!m.Success) return null;
        int N(int i) => int.Parse(m.Groups[i].Value, CultureInfo.InvariantCulture);
        return string.Create(CultureInfo.InvariantCulture, $"0x{N(1):x4}.0x{N(2):x2}.0x{N(3):x2}");
    }

    /// <summary>Reads one PCI log line: which slot it is about and whether the device in it finished starting (true) or stopping (false).</summary>
    public static (string Slot, bool On)? ParseSlotChange(string message)
    {
        var m = SlotChange().Match(message);
        return m.Success ? (m.Groups[1].Value.ToLowerInvariant(), m.Groups[2].Value == "STARTED") : null;
    }

    public static SwitchFacts Probe(GraphicsFacts g)
    {
        var none = new SwitchFacts("", "", true, g.OnBattery, []);
        var cards = new Dictionary<string, GpuAdapter>();
        foreach (var a in g.Adapters)
            if (Slot(Reg.Text($@"SYSTEM\CurrentControlSet\Enum\{a.DeviceId}", "LocationInformation")) is { } slot) cards[slot] = a;
        if (cards.Count == 0) return none;

        var history = cards.Keys.ToDictionary(k => k, _ => new List<SwitchEvent>());
        foreach (var e in EventLogs.Query(Log, EventLogs.Filter(["Microsoft-Windows-PCI"], [1], days: HistoryDays), max: 20_000))
            if (ParseSlotChange(e.Get("Message")) is { } change && history.TryGetValue(change.Slot, out var list))
                list.Add(new SwitchEvent(e.Time, change.On ? SwitchKind.CardOn : SwitchKind.CardOff));

        // The switched card is the one that keeps being removed. A card that is never removed has nothing to measure.
        var (location, events) = history.MaxBy(h => h.Value.Count(e => e.Kind == SwitchKind.CardOff));
        if (!events.Any(e => e.Kind == SwitchKind.CardOff)) return none;

        var start = events.Min(e => e.Time);
        foreach (var e in EventLogs.Query("System", EventLogs.Filter(["Microsoft-Windows-Kernel-Power"], [105, 42], days: HistoryDays)))
            events.Add(new SwitchEvent(e.Time, e.Id == 105
                ? (e.Get("AcOnline").Equals("true", StringComparison.OrdinalIgnoreCase) ? SwitchKind.Plug : SwitchKind.Unplug)
                : (e.GetLong("TargetState") == 5 ? SwitchKind.Hibernate : SwitchKind.Sleep)));
        foreach (var e in EventLogs.Query("System", EventLogs.Filter(["Microsoft-Windows-Kernel-General"], [12], days: HistoryDays)))
            events.Add(new SwitchEvent(e.Time, SwitchKind.Boot));
        // Kernel-Boot 27 carries the kind of startup; 2 is a resume from hibernate.
        foreach (var e in EventLogs.Query("System", EventLogs.Filter(["Microsoft-Windows-Kernel-Boot"], [27], days: HistoryDays)).Where(e => e.GetLong("BootType") == 2))
            events.Add(new SwitchEvent(e.Time, SwitchKind.ResumeFromHibernate));

        return new SwitchFacts(cards[location].Name, location, cards[location].Present, g.OnBattery, events.Where(e => e.Time >= start).OrderBy(e => e.Time).ToList());
    }

    public static SwitchStats Analyze(SwitchFacts f)
    {
        var ev = f.Events.OrderBy(e => e.Time).ToList();
        static bool Card(SwitchEvent e) => e.Kind is SwitchKind.CardOn or SwitchKind.CardOff;

        var returns = new List<CardReturn>();
        foreach (var plug in ev.Where(e => e.Kind == SwitchKind.Plug))
        {
            var before = ev.LastOrDefault(e => Card(e) && e.Time < plug.Time);
            // A removal that hibernate cut short is finished, and logged, in the first seconds after the resume.
            var offAtResume = ev.LastOrDefault(e => e.Kind == SwitchKind.CardOff && e.Time >= plug.Time && e.Time <= plug.Time.AddSeconds(8));
            if (before?.Kind != SwitchKind.CardOff && offAtResume == null) continue;   // the card was there: nothing to bring back
            var awaySince = before?.Kind == SwitchKind.CardOff ? before.Time : offAtResume!.Time;
            // After a full restart the firmware decides afresh whether the card is on. That is a different question.
            if (ev.Any(e => e.Kind == SwitchKind.Boot && e.Time > awaySince && e.Time < plug.Time)) continue;

            // When the charger went in during hibernate, Windows logs it in the same second as the resume.
            var resumedNow = ev.Any(e => e.Kind == SwitchKind.ResumeFromHibernate && Math.Abs((e.Time - plug.Time).TotalSeconds) <= 10);
            var resumedEarlier = ev.Any(e => e.Kind == SwitchKind.ResumeFromHibernate && e.Time > awaySince.AddSeconds(-5) && e.Time < plug.Time.AddSeconds(-10));
            var situation = resumedNow ? ReturnSituation.ResumedOnCharger : resumedEarlier ? ReturnSituation.ResumedOnBattery : ReturnSituation.SameSession;

            var from = offAtResume?.Time ?? plug.Time;
            var on = ev.FirstOrDefault(e => e.Kind == SwitchKind.CardOn && e.Time > from);
            var end = ev.FirstOrDefault(e => e.Time > from && e.Kind is SwitchKind.Unplug or SwitchKind.Boot or SwitchKind.Hibernate or SwitchKind.Sleep);
            var back = on != null && (end == null || on.Time < end.Time);
            returns.Add(new CardReturn(plug.Time, situation, back ? (int)(on!.Time - plug.Time).TotalSeconds : null, Open: !back && end == null));
        }

        // Stopping and removing are logged separately, so a removal is the first "off" after an "on".
        var removals = new List<DateTime>();
        SwitchEvent? previous = null;
        foreach (var e in ev.Where(Card))
        {
            if (e.Kind == SwitchKind.CardOff && previous?.Kind != SwitchKind.CardOff) removals.Add(e.Time);
            previous = e;
        }
        var hibernations = ev.Where(e => e.Kind == SwitchKind.Hibernate).Select(e => e.Time).ToList();
        var atHibernate = removals.Count(r => hibernations.Any(h => Math.Abs((h - r).TotalSeconds) <= 5));

        var waiting = !f.CardPresent && !f.OnBattery ? returns.LastOrDefault(r => r.Open) : null;
        return new SwitchStats(returns, removals.Count, atHibernate, waiting);
    }

    sealed record Tally(int Cases, int Quick, int Late, int Never, IReadOnlyList<int> Seconds);

    static readonly (ReturnSituation Situation, string Label)[] Situations =
    [
        (ReturnSituation.SameSession, "Charger plugged back in, no hibernate in between"),
        (ReturnSituation.ResumedOnCharger, "Woke from hibernate with the charger already in"),
        (ReturnSituation.ResumedOnBattery, "Woke from hibernate on battery, charger plugged in later"),
    ];

    /// <summary>A wait that is still running counts once it is overdue; before that it is too early to say anything about it.</summary>
    static Tally Count(SwitchStats s, DateTime now, Func<CardReturn, bool> which)
    {
        var rows = s.Returns.Where(r => which(r) && (!r.Open || now - r.Plugged >= StuckAfter)).ToList();
        var seconds = rows.Where(r => r.Seconds != null).Select(r => r.Seconds!.Value).Order().ToList();
        return new Tally(rows.Count, seconds.Count(x => x <= QuickSeconds), seconds.Count(x => x > QuickSeconds), rows.Count(r => r.Seconds == null), seconds);
    }

    static bool Applies(SwitchFacts f, SwitchStats s) => f.Card != "" && (s.Returns.Count > 0 || s.Removals >= 3);

    static string Wait(int seconds) => seconds < 60 ? Fmt.Plural(seconds, "second", "seconds") : Fmt.Duration(seconds / 60);

    static string HibernateLine(SwitchStats s) =>
        s.Removals >= 4 && s.RemovalsAtHibernate * 4 >= s.Removals
            ? $"{Fmt.Num(s.RemovalsAtHibernate)} of {Fmt.Num(s.Removals)} times the card was switched off in the same seconds as Windows went into hibernate." : "";

    /// <returns>Null on a PC whose graphics card is never switched off, where there is nothing to check.</returns>
    public static CheckResult? Check(SwitchFacts f, SwitchStats s, DateTime now)
    {
        if (!Applies(f, s)) return null;

        var all = Count(s, now, _ => true);
        var same = Count(s, now, r => r.Situation == ReturnSituation.SameSession);
        var afterHibernate = Count(s, now, r => r.Situation != ReturnSituation.SameSession);
        var waited = s.Waiting is { } w ? now - w.Plugged : TimeSpan.Zero;
        var stuck = waited >= StuckAfter;
        // "Slow" needs a handful of cases and most of them late, so one bad morning does not raise a warning.
        static bool Slow(Tally t) => t.Cases >= 5 && t.Quick * 2 < t.Cases;
        var slowAfterHibernate = Slow(afterHibernate);
        var slowSame = Slow(same);
        var severity = stuck || slowAfterHibernate || slowSame ? Severity.Warning : Severity.Healthy;

        var evidence = new List<string>();
        if (stuck)
        {
            var minutes = (int)waited.TotalMinutes;
            evidence.Add($"The charger was plugged in at {s.Waiting!.Plugged:HH:mm}. {(minutes < 60 ? Fmt.Plural(minutes, "minute", "minutes") : Fmt.Duration(minutes))} later the card is still off."
                + s.Waiting.Situation switch
                {
                    ReturnSituation.ResumedOnBattery => " Before that, the laptop woke from hibernate on battery with the card switched off.",
                    ReturnSituation.ResumedOnCharger => " The laptop woke from hibernate at that moment.",
                    _ => "",
                });
        }
        foreach (var (situation, label) in Situations)
        {
            var t = Count(s, now, r => r.Situation == situation);
            if (t.Cases == 0) continue;
            var quick = t.Seconds.Where(x => x <= QuickSeconds).ToList();
            evidence.Add($"{label}: back within a minute in {Fmt.Num(t.Quick)} of {Fmt.Num(t.Cases)} cases"
                + (quick.Count > 0 ? $", typically after {Wait(quick[quick.Count / 2])}" : "")
                + (t.Late > 0 ? $"; {Fmt.Num(t.Late)} took longer, up to {Wait(t.Seconds[^1])}" : "")
                + (t.Never > 0 ? $"; {Fmt.Plural(t.Never, "time", "times")} it did not come back" : "") + ".");
        }
        if (HibernateLine(s) is { Length: > 0 } line) evidence.Add(line);
        var first = f.Events.Count > 0 ? f.Events.Min(e => e.Time) : now;
        evidence.Add($"This covers {Fmt.Plural(Math.Max(1, (int)Math.Ceiling((now - first).TotalDays)), "day", "days")} of history. Windows keeps only a short log of the card's slot.");

        var raw = new List<string>
        {
            $"{f.Card} · PCI slot {f.Location} · {(f.CardPresent ? "present" : "NOT present")} · power source: {(f.OnBattery ? "battery" : "AC")}",
            $"{Log}: {f.Events.Count(e => e.Kind == SwitchKind.CardOn)} starts · {s.Removals} removals ({s.RemovalsAtHibernate} within 5 s of Kernel-Power 42 TargetState 5) · since {Fmt.Stamp(first)}",
            $"Kernel-Power 105: {f.Events.Count(e => e.Kind == SwitchKind.Plug)} plugged in, {f.Events.Count(e => e.Kind == SwitchKind.Unplug)} unplugged · Kernel-Boot 27 BootType 2: {f.Events.Count(e => e.Kind == SwitchKind.ResumeFromHibernate)}",
        };
        foreach (var (situation, label) in Situations)
        {
            var t = Count(s, now, r => r.Situation == situation);
            if (t.Cases > 0) raw.Add($"{situation}: seconds to back {string.Join(", ", t.Seconds)}{(t.Seconds.Count > 0 ? " · " : "")}never {t.Never}");
        }
        if (s.Waiting is { } open) raw.Add($"Waiting since {Fmt.Stamp(open.Plugged)} ({open.Situation})");

        const string mode = "The laptop maker's app usually has a graphics mode that keeps the card connected (in Lenovo Vantage: GPU Working Mode, Hybrid). It costs some battery life.";
        return new CheckResult(Id,
            stuck ? StuckTitle : slowAfterHibernate ? "Graphics card is slow to return after hibernate" : slowSame ? "Graphics card is slow to return on the charger" : "Graphics card switching",
            severity,
            stuck ? $"Off for {Fmt.Duration((int)waited.TotalMinutes)} on the charger"
                : all.Cases > 0 ? $"{Fmt.Num(all.Quick)} of {Fmt.Num(all.Cases)} returns within a minute" : $"Switched off {Fmt.Plural(s.Removals, "time", "times")}",
            stuck ? $"This laptop switches {f.Card} off on battery to save energy and should bring it back when the charger is plugged in. This time it has not."
                : slowAfterHibernate ? $"This laptop switches {f.Card} off on battery and back on with the charger. That works while the laptop stays awake, but after it has hibernated the card comes back late or not at all."
                : slowSame ? $"This laptop switches {f.Card} off on battery and back on with the charger, but the card often takes minutes to return."
                : $"This laptop switches {f.Card} off on battery and brings it back promptly when the charger is plugged in.",
            evidence,
            "High for the counts: they come from the Windows log of the card's slot and of the charger. Which part fails, the laptop's firmware or its maker's software, is not known.",
            stuck ? $"Restarting brings the card back. {mode} A later step can guide you through it."
                : severity == Severity.Warning ? $"{mode} A later step can guide you through it." : "Nothing needed.",
            raw);
    }

    public static SwitchGraph? Graph(SwitchFacts f, SwitchStats s, DateTime now)
    {
        if (!Applies(f, s)) return null;
        var first = f.Events.Count > 0 ? f.Events.Min(e => e.Time) : now;
        var rows = Situations.Select(x =>
        {
            var t = Count(s, now, r => r.Situation == x.Situation);
            return new SwitchRow(x.Label, t.Quick, t.Late, t.Never);
        }).ToList();
        return new SwitchGraph(f.Card, Math.Max(1, (int)Math.Ceiling((now - first).TotalDays)), rows, HibernateLine(s));
    }
}
