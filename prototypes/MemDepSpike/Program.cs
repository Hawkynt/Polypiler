using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using DirSpike;
using Polypiler.Core.Analysis.Effects;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.IR;

namespace MemDepSpike;

/// <summary>
/// The measuring harness of the spike of #2215: memory dependencies on DIR as MemorySSA over effect partitions
/// (option 1) and as the hybrid of versioned observable events and MemorySSA for program memory (option 3), with
/// the construction of fully versioned resources (option 2) measured for comparison. Reports build time,
/// invalidation after a store is removed, the precision of ClobberingAccess against brute-force store
/// reachability, and the burden of a store-forwarding pass.
/// </summary>
public static class Program {

  private const int Runs = 10;

  /// <summary>The fixtures that stand in for the alias fixtures of #82, which do not exist yet: every C# prototype fixture of pointers, views, references, arrays and collections.</summary>
  private static readonly string[] AliasSet = [
    "Arrays.cs", "pointers/Pointers.cs", "pointers/Fnv1aPointer.cs", "spans/Spans.cs", "spans/Adler32Span.cs", "spans/MemoryHolder.cs",
    "references/StorageReferences.cs", "collections/Collections.cs", "collections/WordFrequency.cs", "records/Geometry.cs", "records/U128.cs"
  ];

  private sealed record Option(string Name, Func<FunctionMemory, Cfg, (MemorySsa? Ssa, string Shape)> Build);

  /// <summary>Resources that are only ever events: the console streams, the process and devices. Option 3 versions them and keeps them out of MemorySSA.</summary>
  private static bool Ordered(IrAccess access)
    => access.Target.Kind == IrPlaceKind.Resource && access.Target != IrAccess.Everything
       && IrResources.KindOf(access.Target) is IrResourceKind.ConsoleOut or IrResourceKind.ConsoleErr or IrResourceKind.ConsoleIn or IrResourceKind.Process or IrResourceKind.Device;

  private static readonly Func<MemInst, (bool, bool)> EventKey = inst => (inst.IsEvent, inst.IsEvent);

  private static readonly Option One = new("option 1", (memory, cfg) => {
    var ssa = new MemorySsa(memory, cfg, new Partitions(memory.All, events: true, _ => true));
    return (ssa, $"{ssa.Parts.Count} partitions, {ssa.NodeCount} nodes, {ssa.PhiCount} phis");
  });

  private static readonly Option Three = new("option 3", (memory, cfg) => {
    var counts = Versions.Thread(memory, cfg, [EventKey]);
    var ssa = new MemorySsa(memory, cfg, new Partitions(memory.All, events: false, access => !Ordered(access)));
    return (ssa, $"{ssa.Parts.Count} partitions, {ssa.NodeCount} nodes, {ssa.PhiCount} phis; {counts.Resources} versions, {counts.Params} params, {counts.EdgeArgs} edge args, {counts.Consumers} consumers");
  });

  private static readonly Option Two = new("option 2 (construction only)", (memory, cfg) => {
    var parts = new Partitions(memory.All, events: false, _ => true);
    var keys = new List<Func<MemInst, (bool, bool)>> { EventKey };
    var membership = memory.All.ToDictionary(i => i, parts.Membership);
    for (var p = 0; p < parts.Count; ++p) {
      var part = p;
      // A load consumes a version and makes none: loads stay unordered among themselves.
      keys.Add(inst => membership[inst].TryGetValue(part, out var def) ? (true, def) : (false, false));
    }
    var counts = Versions.Thread(memory, cfg, keys);
    return (null, $"{counts.Resources} versions, {counts.Params} params, {counts.EdgeArgs} edge args, {counts.Consumers} consumers");
  });

  public static int Main(string[] args) {
    var root = args.Length > 0 ? args[0] : ".";
    var output = args.Length > 1 ? args[1] : "memdep-spike";
    Directory.CreateDirectory(output);
    var fixtures = new List<(string Name, IrModule Module, int Size)>();
    foreach (var path in Directory.GetFiles(Path.Combine(root, "tests/fixtures/prototype"), "*.cs", SearchOption.AllDirectories).Order(StringComparer.Ordinal)) {
      var name = Path.GetRelativePath(Path.Combine(root, "tests/fixtures/prototype"), path).Replace('\\', '/');
      var result = CSharpFrontend.Import(Path.GetFileName(path), File.ReadAllText(path));
      if (result.Module is not null)
        fixtures.Add((name, result.Module, result.Module.Functions.Sum(f => IrTree.Nodes(f.Body).Count())));
    }
    // The 20 largest and the smallest, as in ADR 0100; then the alias stand-ins for precision.
    var chosen = fixtures.OrderByDescending(f => f.Size).ThenBy(f => f.Name, StringComparer.Ordinal).Take(20)
      .Append(fixtures.OrderBy(f => f.Size).ThenBy(f => f.Name, StringComparer.Ordinal).First()).ToList();
    var precisionSet = chosen.Concat(fixtures.Where(f => AliasSet.Contains(f.Name) && chosen.All(c => c.Name != f.Name))).ToList();
    var spike = Path.Combine(root, "prototypes/MemDepSpike/alias/AliasCases.cs");
    var imported = CSharpFrontend.Import("AliasCases.cs", File.ReadAllText(spike));
    if (imported.Module is { } cases)
      precisionSet.Add(("spike: alias/AliasCases.cs", cases, cases.Functions.Sum(f => IrTree.Nodes(f.Body).Count())));
    else
      throw new InvalidOperationException("the C# frontend refuses alias/AliasCases.cs: " + string.Join("; ", imported.Diagnostics));

    var timing = new List<string> {
      "| Fixture | Tree size | Functions | Memory instructions | Loads | Stores | Option | Shape | Access query µs | CFG µs | Build µs | Allocated KB | Clobber queries µs | Stores removed | µs per removal | Touched per removal | Build µs per function |",
      "| --- | ---: | ---: | ---: | ---: | ---: | --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |"
    };
    var precision = new List<string> {
      "| Fixture | Option | Load accesses | Exact | Conservative | Unsound | Answer is a phi | Walk-limit hits | Exact by the defining access alone |",
      "| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |"
    };
    var forwarding = new List<string> {
      "| Fixture | Option | Loads | Forwarded | Memory-form updates | Version updates | Oracle disagreements | µs (median of 10) |",
      "| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: |"
    };
    var skipped = new SortedDictionary<string, int>(StringComparer.Ordinal);
    var totals = new Dictionary<string, double[]>();

    foreach (var (name, module, size) in precisionSet) {
      var functions = new List<FunctionAccesses>();
      foreach (var function in module.Functions) {
        var why = Lowering.Refusal(function);
        if (why is null) {
          try {
            functions.Add(FunctionAccesses.Of(module, function));
            continue;
          } catch (UnsupportedException exception) {
            why = exception.Message;
          } catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or NotSupportedException) {
            why = "access query: " + exception.GetType().Name;
          }
        }
        skipped[why] = skipped.GetValueOrDefault(why) + 1;
      }

      FunctionMemory[] Fresh() => [.. functions.Select(f => {
        var arena = new Arena();
        Lowering.Convert(f.Function, arena);
        return f.Attach(arena);
      })];

      var sample = Fresh();
      var memoryCount = sample.Sum(m => m.All.Count);
      var loadCount = sample.Sum(m => m.All.Count(i => i.IsLoad));
      var storeCount = sample.Sum(m => m.All.Count(i => i.IsStore));

      // Precision against the oracle: options 1 and 3.
      foreach (var option in new[] { One, Three }) {
        var built = Fresh();
        int queried = 0, exact = 0, conservative = 0, unsound = 0, phis = 0, limits = 0, defining = 0;
        foreach (var memory in built) {
          var cfg = new Cfg(memory.Form);
          var ssa = option.Build(memory, cfg).Ssa!;
          foreach (var load in memory.All.Where(i => i.IsLoad && cfg.Reachable[i.Block]))
            foreach (var access in load.Accesses.Where(ssa.Parts.Include)) {
              var use = ssa.Access[(load, ssa.Parts.Of(access.Target))];
              var answer = ssa.Clobber(use, access);
              var expanded = ssa.Expand(answer, access);
              var oracle = BruteForce.Clobbers(memory, cfg, load, access);
              ++queried;
              // Without the walker: the nearest definition of the partition, which is what a version names in option 2.
              defining += Nearest(use.Def!).SetEquals(oracle) ? 1 : 0;
              phis += answer.Kind == Kind.Phi ? 1 : 0;
              if (!oracle.IsSubsetOf(expanded))
                ++unsound;
              else if (oracle.SetEquals(expanded))
                ++exact;
              else
                ++conservative;
            }
          limits += ssa.LimitHits;
        }
        precision.Add($"| {name} | {option.Name} | {queried} | {exact} | {conservative} | {unsound} | {phis} | {limits} | {defining} |");
      }

      // Store forwarding: options 1 and 3; the time of the pass with its queries, median of 10.
      foreach (var option in new[] { One, Three }) {
        var times = new List<double>();
        Forwarding.Result last = default;
        for (var r = 0; r < Runs; ++r) {
          var built = Fresh().Select(m => (Memory: m, Cfg: new Cfg(m.Form))).Select(x => (x.Memory, x.Cfg, option.Build(x.Memory, x.Cfg).Ssa!)).ToList();
          var watch = Stopwatch.StartNew();
          var sum = new Forwarding.Result();
          foreach (var (memory, cfg, ssa) in built) {
            var one = Forwarding.Run(memory, cfg, ssa);
            sum = new Forwarding.Result(sum.Loads + one.Loads, sum.Forwarded + one.Forwarded, sum.StructureUpdates + one.StructureUpdates, sum.OracleDisagreements + one.OracleDisagreements);
          }
          watch.Stop();
          times.Add(watch.Elapsed.TotalMicroseconds);
          last = sum;
        }
        forwarding.Add($"| {name} | {option.Name} | {last.Loads} | {last.Forwarded} | {last.StructureUpdates} | 0 | {last.OracleDisagreements} | {Median(times):F0} |");
      }

      if (!chosen.Any(c => c.Name == name))
        continue;

      // Timing: the shared access query and CFG, then each option's construction, queries and invalidation.
      var queryTimes = new List<double>();
      for (var r = 0; r < Runs; ++r) {
        var watch = Stopwatch.StartNew();
        foreach (var f in functions)
          FunctionAccesses.Of(module, f.Function);
        queryTimes.Add(watch.Elapsed.TotalMicroseconds);
      }
      foreach (var option in new[] { One, Three, Two }) {
        foreach (var memory in Fresh())
          option.Build(memory, new Cfg(memory.Form));
        var (cfgTimes, build, queries, removal) = (new List<double>(), new List<double>(), new List<double>(), new List<double>());
        long allocated = 0;
        int removed = 0, touched = 0;
        var shape = "";
        for (var r = 0; r < Runs; ++r) {
          var memories = Fresh();
          var watch = Stopwatch.StartNew();
          var cfgs = memories.Select(m => new Cfg(m.Form)).ToArray();
          cfgTimes.Add(watch.Elapsed.TotalMicroseconds);
          GC.Collect();
          var a0 = GC.GetAllocatedBytesForCurrentThread();
          watch.Restart();
          var results = memories.Select((m, i) => option.Build(m, cfgs[i])).ToArray();
          watch.Stop();
          allocated = GC.GetAllocatedBytesForCurrentThread() - a0;
          build.Add(watch.Elapsed.TotalMicroseconds);
          shape = Summed(results.Select(x => x.Shape));
          if (results.Any(x => x.Ssa is null)) {
            // Option 2: a store goes by aliasing the version it made to the one it consumed: one update.
            (removed, touched) = (0, 0);
            watch.Restart();
            foreach (var (memory, i) in memories.Select((m, i) => (m, i)))
              foreach (var store in memory.All.Where(s => s.IsStore && cfgs[i].Reachable[s.Block])) {
                var now = memory.Form.Instruction(store.Block, store.Pos).Args;
                if (now.Length == store.Args.Length + 1) {
                  memory.Form.ReplaceUses(store.Value, now[^1]);
                  ++removed;
                  ++touched;
                }
              }
            removal.Add(watch.Elapsed.TotalMicroseconds);
            continue;
          }
          watch.Restart();
          foreach (var (memory, i) in memories.Select((m, i) => (m, i)))
            foreach (var load in memory.All.Where(l => l.IsLoad && cfgs[i].Reachable[l.Block]))
              foreach (var access in load.Accesses.Where(results[i].Ssa!.Parts.Include))
                results[i].Ssa!.Clobber(results[i].Ssa!.Access[(load, results[i].Ssa!.Parts.Of(access.Target))], access);
          queries.Add(watch.Elapsed.TotalMicroseconds);
          // Invalidation: remove every store, one after the other, with all load clobbers cached.
          (removed, touched) = (0, 0);
          watch.Restart();
          foreach (var (memory, i) in memories.Select((m, i) => (m, i)))
            foreach (var store in memory.All.Where(s => s.IsStore && cfgs[i].Reachable[s.Block]))
              foreach (var p in Enumerable.Range(0, results[i].Ssa!.Parts.Count))
                if (results[i].Ssa!.Access.TryGetValue((store, p), out var def) && !def.Removed) {
                  touched += results[i].Ssa!.Remove(def);
                  ++removed;
                }
          removal.Add(watch.Elapsed.TotalMicroseconds);
        }
        var perFunction = functions.Count == 0 ? 0 : Median(build) / functions.Count;
        var q = queries.Count > 0 ? $"{Median(queries):F0}" : "-";
        var perRemoval = removal.Count > 0 && removed > 0 ? $"{Median(removal) / removed:F2}" : "-";
        var touchedPer = removal.Count > 0 && removed > 0 ? $"{(double)touched / removed:F2}" : "-";
        timing.Add($"| {name} | {size} | {functions.Count}/{module.Functions.Count} | {memoryCount} | {loadCount} | {storeCount} | {option.Name} | {shape} | {Median(queryTimes):F0} | {Median(cfgTimes):F0} | {Median(build):F0} | {allocated / 1024.0:F1} | {q} | {(removal.Count > 0 ? removed : 0)} | {perRemoval} | {touchedPer} | {perFunction:F1} |");
        var t = totals.GetValueOrDefault(option.Name) ?? new double[6];
        t[0] += Median(build);
        t[1] += allocated / 1024.0;
        t[2] += queries.Count > 0 ? Median(queries) : 0;
        t[3] += removal.Count > 0 ? Median(removal) : 0;
        t[4] += removed;
        t[5] += touched;
        totals[option.Name] = t;
      }
    }

    var summary = new List<string> { "| Option | Build µs (sum of medians) | Allocated KB | Clobber queries µs | Removal µs | Stores removed | µs per removal | Touched per removal |", "| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |" };
    foreach (var (option, t) in totals)
      summary.Add($"| {option} | {t[0]:F0} | {t[1]:F1} | {(t[2] > 0 ? $"{t[2]:F0}" : "-")} | {(t[4] > 0 ? $"{t[3]:F0}" : "-")} | {t[4]:F0} | {(t[4] > 0 ? $"{t[3] / t[4]:F2}" : "-")} | {(t[4] > 0 ? $"{t[5] / t[4]:F2}" : "-")} |");
    var lines = new List<string> { "| File | Role | Non-blank lines |", "| --- | --- | ---: |" };
    foreach (var (file, role) in new[] { ("Accesses.cs", "shared: the accesses of #2216 per DIR instruction"), ("Cfg.cs", "shared: dominators and frontiers"), ("MemorySsa.cs", "options 1 and 3: partitions, construction, walker, removal"), ("Versions.cs", "options 3 and 2: version threading"), ("Forwarding.cs", "the store-forwarding pass, the same for options 1 and 3"), ("BruteForce.cs", "the oracle") })
      lines.Add($"| {file} | {role} | {File.ReadLines(Path.Combine(AppContext.BaseDirectory, "src", file)).Count(l => l.Trim().Length > 0)} |");

    File.WriteAllLines(Path.Combine(output, "measurements.md"), [
      $"Fixtures: the 20 largest of {fixtures.Count} imported prototype fixtures by expression nodes and the smallest (last row) for time; those and the alias stand-ins for precision and forwarding. Runtime {Environment.Version}, {Environment.ProcessorCount} logical processors, load average {File.ReadAllText("/proc/loadavg").Split(' ')[0]} at the end of the run, {Runs} runs per fixture and option, medians. Walk limit {MemorySsa.WalkLimit} steps.", "",
      "## Construction, queries and invalidation", "", .. timing, "", "## Totals", "", .. summary, "",
      "## Precision of ClobberingAccess against brute-force store reachability", "", .. precision, "",
      "## Store forwarding", "", .. forwarding, "",
      "## Functions not converted (by reason)", "", .. skipped.Select(pair => $"- {pair.Key}: {pair.Value}"), "",
      "## Lines of code", "", .. lines
    ]);
    Console.WriteLine(File.ReadAllText(Path.Combine(output, "measurements.md")));
    return 0;
  }

  /// <summary>The definitions a defining access names without a walk: itself, or through phis the nearest definitions of every path.</summary>
  private static HashSet<object> Nearest(MA start) {
    var result = new HashSet<object>();
    var seen = new HashSet<MA>();
    var work = new Stack<MA>([start]);
    while (work.Count > 0) {
      var node = work.Pop();
      if (!seen.Add(node))
        continue;
      if (node.Kind == Kind.Phi)
        foreach (var incoming in node.Incoming)
          work.Push(incoming);
      else
        result.Add(node.Kind == Kind.LiveOnEntry ? BruteForce.Entry : node.Inst!);
    }
    return result;
  }

  /// <summary>Adds up the numbers of per-function shapes that share one text.</summary>
  private static string Summed(IEnumerable<string> shapes) {
    var list = shapes.ToList();
    if (list.Count == 0)
      return "-";
    var parts = list.Select(s => System.Text.RegularExpressions.Regex.Split(s, @"(\d+)")).ToList();
    var first = parts[0];
    for (var i = 1; i < first.Length; i += 2) {
      var index = i;
      first[i] = parts.Sum(p => p.Length > index && int.TryParse(p[index], out var n) ? n : 0).ToString(System.Globalization.CultureInfo.InvariantCulture);
    }
    return string.Concat(first);
  }

  private static double Median(List<double> values) {
    if (values.Count == 0)
      return 0;
    var sorted = values.Order().ToList();
    return sorted.Count % 2 == 1 ? sorted[sorted.Count / 2] : (sorted[sorted.Count / 2 - 1] + sorted[sorted.Count / 2]) / 2;
  }
}
