using Gamey.Core.Bottles;
using Gamey.Core.Testing;

namespace Gamey.Core.Tests.Testing;

public class MetricsTests
{
    private const long T0 = 1_800_000_000_000_000;

    /// <summary>1000 moves of 3 counts, one per millisecond.</summary>
    private static List<SentEvent> Sent() => Enumerable.Range(0, 1000).Select(i => new SentEvent(T0 + i * 1000L, 3, 0)).ToList();

    /// <summary>The probe receives batches every <paramref name="everyMs"/> ms, <paramref name="delayUs"/> after they were sent.</summary>
    private static ProbeOutput Batched(int everyMs, long delayUs, double ratio = 1, double lossFactor = 1)
    {
        var ev = new List<ReceivedEvent>();
        for (var start = 0; start < 1000; start += everyMs)
        {
            var end = Math.Min(start + everyMs, 1000);
            var counts = (int)Math.Round((end - start) * 3 * ratio * lossFactor);
            var lastSend = T0 + (end - 1) * 1000L;
            ev.Add(new ReceivedEvent((end - 1) * 1000L + delayUs, lastSend + delayUs, counts, 0));
        }
        return new ProbeOutput(new Dictionary<string, long>(), ev);
    }

    [Fact]
    public void Perfect_delivery_has_no_error_and_the_expected_rate()
    {
        var m = MouseMetrics.Compute(Batched(8, 4000), Sent(), inputSeconds: 1, expectedRatio: 1);
        Assert.Equal(1.0, m["received_ratio"], 3);
        Assert.Equal(0, m["delivery_error_pct"], 1);
        Assert.Equal(125, m["events_per_s"], 0);              // 1000 ms / 8 ms
        Assert.Equal(8.0, m["interval_p50_ms"], 1);
    }

    [Fact]
    public void Latency_is_how_long_after_sending_the_movement_arrives()
    {
        var m = MouseMetrics.Compute(Batched(8, 4000), Sent(), 1, 1);
        Assert.InRange(m["latency_p50_ms"], 3.5, 4.5);
    }

    [Fact]
    public void Retina_doubling_is_not_counted_as_an_error_when_expected()
    {
        var m = MouseMetrics.Compute(Batched(8, 4000, ratio: 2), Sent(), 1, expectedRatio: 2);
        Assert.Equal(2.0, m["received_ratio"], 3);
        Assert.Equal(0, m["delivery_error_pct"], 1);
    }

    [Fact]
    public void Lost_movement_shows_as_error()
    {
        var m = MouseMetrics.Compute(Batched(8, 4000, lossFactor: 0.5), Sent(), 1, 1);
        Assert.Equal(50, m["delivery_error_pct"], 0);
    }

    [Fact]
    public void Overshoot_cannot_produce_negative_latency()
    {
        // twice the movement arrives, in the same moments: matching by proportion keeps every delay >= 0
        var m = MouseMetrics.Compute(Batched(8, 4000, lossFactor: 2), Sent(), 1, 1);
        Assert.InRange(m["latency_p50_ms"], 0, 10);
    }

    [Fact]
    public void Nothing_received_is_100_percent_lost()
    {
        var m = MouseMetrics.Compute(new ProbeOutput(new Dictionary<string, long>(), []), Sent(), 1, 1);
        Assert.Equal(100, m["delivery_error_pct"], 1);
        Assert.Equal(0, m["events_per_s"]);
        Assert.False(m.ContainsKey("latency_p50_ms"));
    }

    [Fact]
    public void Nothing_sent_gives_no_metrics() =>
        Assert.Empty(MouseMetrics.Compute(Batched(8, 4000), [], 1, 1));

    [Fact]
    public void Parses_the_probe_file_and_the_injector_file()
    {
        var probe = MouseMetrics.ParseProbe("events=2\nsum_dx=9\n---\nt_us,wall_us,dx,dy\n10,1000,6,0\n20,2000,3,0\n");
        Assert.Equal(2, probe.Values["events"]);
        Assert.Equal(2, probe.Events.Count);
        Assert.Equal(new ReceivedEvent(20, 2000, 3, 0), probe.Events[1]);
        var sent = MouseMetrics.ParseSent("wall_us,dx,dy\n5,3,0\n6,3,0\n");
        Assert.Equal(2, sent.Count);
    }

    [Fact]
    public void Reads_the_patchs_own_counters_for_the_probe_process_only()
    {
        var lines = new[]
        {
            """{"exe":"mouse-probe.exe","mac_moves":10,"mac_dx":30.0,"dropped_after_warp":1}""",
            """{"exe":"mouse-probe.exe","mac_moves":5,"mac_dx":15.0,"dropped_after_warp":0}""",
            """{"exe":"explorer.exe","mac_moves":999}""",
            "{\"exe\":\"mouse-pro",   // half-written last line
        };
        var c = MouseMetrics.PatchCounters(lines, "mouse-probe.exe");
        Assert.Equal(15, c["mac_moves"]);
        Assert.Equal(45, c["mac_dx"]);
        Assert.Equal(1, c["dropped_after_warp"]);
    }
}

public class VerdictTests
{
    private static TestMetric M(string better) => new() { Name = "x", Better = better };

    [Fact]
    public void A_clear_steady_improvement_is_better()
    {
        var v = Verdicts.Compare(M("lower"), [10, 10.1, 9.9], [5, 5.1, 4.9]);
        Assert.Equal(Verdict.Better, v.Verdict);
        Assert.InRange(v.ChangePct, -52, -48);
    }

    [Fact]
    public void A_clear_regression_is_worse()
    {
        Assert.Equal(Verdict.Worse, Verdicts.Compare(M("higher"), [100, 101, 99], [50, 51, 49]).Verdict);
    }

    [Fact]
    public void A_small_change_is_the_same()
    {
        Assert.Equal(Verdict.Same, Verdicts.Compare(M("lower"), [10, 10, 10], [9.8, 9.8, 9.8]).Verdict);
    }

    [Fact]
    public void A_change_smaller_than_the_runs_disagree_is_not_trusted()
    {
        // the runs overlap (the arm's best run beats the baseline's worst, but not the reverse), so a 30% gap proves nothing
        var v = Verdicts.Compare(M("lower"), [5, 10, 15], [3.5, 7, 10.5]);
        Assert.Equal(Verdict.Same, v.Verdict);
        Assert.False(v.Separated);
    }

    [Fact]
    public void Info_metrics_never_get_a_verdict() =>
        Assert.Equal(Verdict.Info, Verdicts.Compare(M("info"), [1, 1, 1], [9, 9, 9]).Verdict);

    [Fact]
    public void Going_from_zero_to_something_is_a_real_change()
    {
        var v = Verdicts.Compare(M("higher"), [0, 0, 0], [60, 60, 60]);
        Assert.Equal(Verdict.Better, v.Verdict);
    }
}

public class DefinitionTests
{
    private static string RealTest => Path.Combine(TestPaths.RecipesRoot(), "tests", "mouse-input.yml");

    [Fact]
    public void The_shipped_mouse_test_is_valid()
    {
        var def = TestDefinition.Load(RealTest);
        Assert.DoesNotContain(def.Validate(), p => p.IsError);
        Assert.Equal("mouse-input", def.Id);
        Assert.Equal(["stock", "mouselook", "mouselook-raw"], def.Arms.Select(a => a.Name));
        Assert.True(def.Arms[2].Hardware);
        Assert.Equal("", def.Arms[0].Environment["WINEMAC_MOUSELOOK"]);
    }

    [Fact]
    public void A_test_with_one_arm_is_refused_with_a_friendly_message()
    {
        var def = TestDefinition.Parse("name: x\nprogram: |\n  int main(){}\ndriver: |\n  print(1)\narms:\n  - name: only\nmetrics:\n  - name: events_per_s\n", RealTest);
        Assert.Contains(def.Validate(), p => p.IsError && p.Message.Contains("at least two"));
    }

    [Fact]
    public void Unknown_metrics_and_bad_directions_are_named()
    {
        var def = TestDefinition.Load(RealTest);
        def.Metrics.Add(new TestMetric { Name = "fps", Better = "faster" });
        var msgs = def.Validate().Select(p => p.Message).ToList();
        Assert.Contains(msgs, m => m.Contains("Unknown metric 'fps'"));
        Assert.Contains(msgs, m => m.Contains("must be higher, lower or info"));
    }
}

public class RunnerTests
{
    private sealed class Fake(Func<string, int, RawRun> make) : IRunExecutor
    {
        public List<string> Calls { get; } = new();
        public Task<RawRun> ExecuteAsync(TestDefinition test, TestArm arm, int index, CancellationToken ct)
        {
            Calls.Add($"{arm.Name}#{index}");
            return Task.FromResult(make(arm.Name!, index));
        }
    }

    private static RawRun Run(double everyMsDelayFactor, double loss)
    {
        var t0 = 1_800_000_000_000_000L;
        var sent = "wall_us,dx,dy\n" + string.Join("\n", Enumerable.Range(0, 1000).Select(i => $"{t0 + i * 1000L},3,0")) + "\n";
        var rows = new List<string>();
        for (var s = 0; s < 1000; s += 8)
        {
            var e = Math.Min(s + 8, 1000);
            rows.Add($"{(e - 1) * 1000L + 4000},{t0 + (e - 1) * 1000L + (long)(4000 * everyMsDelayFactor)},{(int)Math.Round((e - s) * 3 * loss)},0");
        }
        return new RawRun("events=0\n---\nt_us,wall_us,dx,dy\n" + string.Join("\n", rows) + "\n", sent, []);
    }

    private static TestDefinition Def() => TestDefinition.Load(Path.Combine(TestPaths.RecipesRoot(), "tests", "mouse-input.yml"));

    [Fact]
    public async Task Runs_every_arm_the_set_number_of_times_and_skips_hardware_arms()
    {
        var fake = new Fake((_, _) => Run(1, 1));
        var report = await new TestRunner(fake).RunAsync(Def(), "b", "eng", "abcd1234ef", 1, new TestRunOptions { Runs = 2 });

        Assert.Equal(["stock#1", "stock#2", "mouselook#1", "mouselook#2"], fake.Calls);
        var raw = report.Arms.Single(a => a.Name == "mouselook-raw");
        Assert.NotNull(raw.Skipped);
        Assert.Empty(raw.Runs);
    }

    [Fact]
    public async Task Reports_the_difference_between_arms()
    {
        // stock: movement arrives late and a third is lost; mouselook: prompt and complete
        var fake = new Fake((arm, _) => arm == "stock" ? Run(3, 0.67) : Run(1, 1));
        var report = await new TestRunner(fake).RunAsync(Def(), "b", "eng", "abcd1234ef", 1);

        var cmp = Assert.Single(report.Comparisons);
        Assert.Equal("mouselook", cmp.Arm);
        Assert.Equal("stock", cmp.Baseline);
        Assert.Equal(Verdict.Better, cmp.Metrics.Single(m => m.Metric == "delivery_error_pct").Verdict);
        Assert.Equal(Verdict.Better, cmp.Metrics.Single(m => m.Metric == "latency_p50_ms").Verdict);
        Assert.Equal(Verdict.Info, cmp.Metrics.Single(m => m.Metric == "received_ratio").Verdict);
    }

    [Fact]
    public async Task The_report_survives_a_save_and_load_and_reads_as_text()
    {
        var fake = new Fake((arm, _) => arm == "stock" ? Run(3, 0.67) : Run(1, 1));
        var report = await new TestRunner(fake).RunAsync(Def(), "b", "eng", "abcd1234ef", 1);

        var again = TestReport.FromYaml(report.ToYaml());
        Assert.Equal(report.Arms.Count, again.Arms.Count);
        Assert.Equal(report.Comparisons[0].Metrics.Count, again.Comparisons[0].Metrics.Count);
        Assert.Equal(Verdict.Better, again.Comparisons[0].Metrics.First(m => m.Metric == "delivery_error_pct").Verdict);

        var md = report.ToMarkdown();
        Assert.Contains("mouselook vs stock", md);
        Assert.Contains("Better", md);
        Assert.Contains("mouselook-raw", md);   // listed as not run
    }

    [Fact]
    public async Task Nothing_sent_stops_the_test_instead_of_reporting_zeros()
    {
        var fake = new Fake((_, _) => new RawRun("events=0\n---\nt_us,wall_us,dx,dy\n", "wall_us,dx,dy\n", []));
        var ex = await Assert.ThrowsAsync<BottleException>(() => new TestRunner(fake).RunAsync(Def(), "b", null, null, 1));
        Assert.Contains("nothing was sent", ex.Message);
    }

    [Fact]
    public void Retina_bottles_expect_twice_the_counts()
    {
        var s = new BottleSettings();
        Assert.Equal(1, TestRunner.ExpectedRatio(s));
        s.Registry[@"HKCU\Software\Wine\Mac Driver"] = new() { ["RetinaMode"] = "Y" };
        Assert.Equal(2, TestRunner.ExpectedRatio(s));
    }
}

public class DebugRecipeTests
{
    [Fact]
    public void The_debug_mouse_bottle_uses_the_same_engine_as_the_game_recipes_so_nothing_is_rebuilt()
    {
        var root = TestPaths.RecipesRoot();
        string Fp(string name)
        {
            var file = Path.Combine(root, name + ".yml");
            var r = new Gamey.Core.Recipes.RecipeResolver(root).Resolve(File.ReadAllText(file), file);
            Assert.DoesNotContain(r.Diagnostics, d => d.Severity == Gamey.Core.Recipes.Severity.Error);
            return r.EngineFingerprint!;
        }
        Assert.Equal(Fp("overwatch-battlenet"), Fp("debug-mouse"));
    }
}
