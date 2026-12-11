using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.IR;

namespace DirSpike;

/// <summary>
/// The measuring harness of the spike of #2205: builds DIR in option 1 (arena) and option 3 (records) for
/// the 20 largest prototype fixtures, runs constant propagation, and reports time, allocation, retained
/// memory and agreement with IrInterpreter.
/// </summary>
public static class Program {

  private const int Runs = 10;

  public static int Main(string[] args) {
    var root = args.Length > 0 ? args[0] : ".";
    var output = args.Length > 1 ? args[1] : "dir-spike";
    Directory.CreateDirectory(output);
    var fixtures = new List<(string Name, IrModule Module, int Size)>();
    var refused = new List<string>();
    foreach (var path in Directory.GetFiles(Path.Combine(root, "tests/fixtures/prototype"), "*.cs", SearchOption.AllDirectories).Order(StringComparer.Ordinal)) {
      var name = Path.GetRelativePath(Path.Combine(root, "tests/fixtures/prototype"), path).Replace('\\', '/');
      var result = CSharpFrontend.Import(Path.GetFileName(path), File.ReadAllText(path));
      if (result.Module is null) {
        refused.Add(name);
        continue;
      }
      fixtures.Add((name, result.Module, result.Module.Functions.Sum(f => IrTree.Nodes(f.Body).Count())));
    }
    // The 20 largest, and the smallest as the other boundary.
    var chosen = fixtures.OrderByDescending(f => f.Size).ThenBy(f => f.Name, StringComparer.Ordinal).Take(20)
      .Append(fixtures.OrderBy(f => f.Size).ThenBy(f => f.Name, StringComparer.Ordinal).First()).ToList();

    var forms = new Func<IDirForm>[] { () => new Arena(), () => new Records() };
    var table = new List<string> {
      "| Fixture | Tree size | Functions converted | Blocks | Values | Option | Construction µs (median of 10) | Rewrite µs (median of 10) | Allocated KB construction | Allocated KB rewrite | Retained KB | Rewrites | Canonicalization µs (median of 10) | Canonicalized operations |",
      "| --- | ---: | ---: | ---: | ---: | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |"
    };
    var agreement = new List<string> { "| Fixture | Functions run | Vectors | Agree before propagation | Agree after (arena) | Agree after (records) | Texts identical |", "| --- | ---: | ---: | ---: | ---: | ---: | --- |" };
    var skipped = new SortedDictionary<string, int>(StringComparer.Ordinal);
    var totals = new Dictionary<string, (double Construct, double Rewrite, long AllocC, long AllocR, long Retained, double Canonical)>();

    foreach (var (name, module, size) in chosen) {
      var functions = new List<IrFunction>();
      foreach (var function in module.Functions) {
        var why = Lowering.Refusal(function);
        if (why is null) {
          try {
            Lowering.Convert(function, new Arena());
            functions.Add(function);
            continue;
          } catch (UnsupportedException exception) {
            why = exception.Message;
          }
        }
        skipped[why] = skipped.GetValueOrDefault(why) + 1;
      }

      // Correctness: both options give the same text; scalar functions agree with IrInterpreter.
      var identical = true;
      int run = 0, vectors = 0, agreeBefore = 0, agreeArena = 0, agreeRecords = 0;
      var random = new Random(2205);
      foreach (var function in functions) {
        var arena = new Arena();
        var records = new Records();
        Lowering.Convert(function, arena);
        Lowering.Convert(function, records);
        var before = Printer.Print(arena);
        identical &= before == Printer.Print(records);
        var arenaAfter = new Arena();
        Lowering.Convert(function, arenaAfter);
        Propagation.Run(arenaAfter);
        Propagation.Run(records);
        identical &= Printer.Print(arenaAfter) == Printer.Print(records);
        if (!function.Parameters.All(p => Semantics.Scalar(p.Type)) || !(Semantics.Scalar(function.ReturnType) || function.ReturnType == IrType.Void) || module.Globals.Count > 0 || before.Contains("Opaque", StringComparison.Ordinal))
          continue;
        ++run;
        for (var v = 0; v < 8; ++v) {
          var values = function.Parameters.Select(p => Sample(random, p.Type)).ToArray();
          Outcome expected;
          try {
            var result = IrInterpreter.Call(module, function.Name, [.. function.Parameters.Select((p, i) => Clr(p.Type, values[i]))], 200_000);
            expected = new Outcome(true, false, result is null ? 0 : Long(result));
          } catch (IrBudgetException) {
            continue;
          } catch (IrTrapException) {
            expected = new Outcome(true, true, 0);
          }
          ++vectors;
          agreeBefore += Interpreter.Run(arena, values, 1_000_000) == expected ? 1 : 0;
          agreeArena += Interpreter.Run(arenaAfter, values, 1_000_000) == expected ? 1 : 0;
          agreeRecords += Interpreter.Run(records, values, 1_000_000) == expected ? 1 : 0;
        }
      }
      agreement.Add($"| {name} | {run} | {vectors} | {agreeBefore} | {agreeArena} | {agreeRecords} | {(identical ? "yes" : "NO")} |");

      foreach (var make in forms) {
        // Warm-up: JIT and the folding cache.
        foreach (var function in functions) {
          var warm = make();
          Lowering.Convert(function, warm);
          Propagation.Run(warm);
        }
        var construct = new List<double>();
        var rewrite = new List<double>();
        var canonical = new List<double>();
        var canonicalCount = 0;
        long allocC = 0, allocR = 0, rewrites = 0, blocks = 0, valueCount = 0;
        string option = "";
        for (var r = 0; r < Runs; ++r) {
          var built = new List<IDirForm>();
          GC.Collect();
          var a0 = GC.GetAllocatedBytesForCurrentThread();
          var watch = Stopwatch.StartNew();
          foreach (var function in functions) {
            var form = make();
            Lowering.Convert(function, form);
            built.Add(form);
          }
          watch.Stop();
          var a1 = GC.GetAllocatedBytesForCurrentThread();
          construct.Add(watch.Elapsed.TotalMicroseconds);
          watch.Restart();
          var count = 0;
          foreach (var form in built)
            count += Propagation.Run(form);
          watch.Stop();
          var a2 = GC.GetAllocatedBytesForCurrentThread();
          rewrite.Add(watch.Elapsed.TotalMicroseconds);
          watch.Restart();
          var swapped = 0;
          foreach (var form in built)
            swapped += Propagation.Canonicalize(form);
          watch.Stop();
          canonical.Add(watch.Elapsed.TotalMicroseconds);
          canonicalCount = swapped;
          allocC = a1 - a0;
          allocR = a2 - a1;
          rewrites = count;
          blocks = built.Sum(f => f.BlockCount);
          valueCount = built.Sum(f => Enumerable.Range(0, f.BlockCount).Sum(b => f.Params(b).Count + f.InstructionCount(b)));
          option = built.FirstOrDefault()?.Name ?? make().Name;
        }
        var retained = Retained(functions, make);
        var mc = Median(construct);
        var mr = Median(rewrite);
        table.Add($"| {name} | {size} | {functions.Count}/{module.Functions.Count} | {blocks} | {valueCount} | {option} | {mc:F0} | {mr:F0} | {allocC / 1024.0:F1} | {allocR / 1024.0:F1} | {retained / 1024.0:F1} | {rewrites} | {Median(canonical):F0} | {canonicalCount} |");
        var t = totals.GetValueOrDefault(option);
        totals[option] = (t.Construct + mc, t.Rewrite + mr, t.AllocC + allocC, t.AllocR + allocR, t.Retained + retained, t.Canonical + Median(canonical));
      }
    }

    var summary = new List<string> { "| Option | Construction µs (sum of medians) | Rewrite µs (sum of medians) | Allocated KB construction | Allocated KB rewrite | Retained KB | Canonicalization µs (sum of medians) |", "| --- | ---: | ---: | ---: | ---: | ---: | ---: |" };
    foreach (var (option, t) in totals)
      summary.Add($"| {option} | {t.Construct:F0} | {t.Rewrite:F0} | {t.AllocC / 1024.0:F1} | {t.AllocR / 1024.0:F1} | {t.Retained / 1024.0:F1} | {t.Canonical:F0} |");
    var lines = new List<string> { "| File | Role | Non-blank lines |", "| --- | --- | ---: |" };
    foreach (var (file, role) in new[] { ("Arena.cs", "option 1"), ("Records.cs", "option 3"), ("Form.cs", "shared interface"), ("Lowering.cs", "shared construction"), ("Propagation.cs", "shared rewrite") })
      lines.Add($"| {file} | {role} | {File.ReadLines(Path.Combine(AppContext.BaseDirectory, "src", file)).Count(l => l.Trim().Length > 0)} |");

    File.WriteAllLines(Path.Combine(output, "measurements.md"), [
      $"Fixtures: the 20 largest of {fixtures.Count} imported prototype fixtures by expression nodes, and the smallest (last row). Runtime {Environment.Version}, {Environment.ProcessorCount} logical processors, load average {File.ReadAllText("/proc/loadavg").Split(' ')[0]} at the end of the run, {Runs} runs per fixture and option, medians.", "",
      "## Per fixture", "", .. table, "", "## Totals", "", .. summary, "", "## Agreement with IrInterpreter", "", .. agreement, "",
      "## Functions not converted (by reason)", "", .. skipped.Select(pair => $"- {pair.Key}: {pair.Value}"), "",
      "## Fixtures the C# frontend refuses", "", .. refused.Select(r => "- " + r), "", "## Lines of code", "", .. lines
    ]);
    Console.WriteLine(File.ReadAllText(Path.Combine(output, "measurements.md")));
    return 0;
  }

  private static long Retained(List<IrFunction> functions, Func<IDirForm> make) {
    GC.Collect();
    GC.WaitForPendingFinalizers();
    GC.Collect();
    var before = GC.GetTotalMemory(true);
    var built = new List<IDirForm>();
    foreach (var function in functions) {
      var form = make();
      Lowering.Convert(function, form);
      Propagation.Run(form);
      built.Add(form);
    }
    var after = GC.GetTotalMemory(true);
    GC.KeepAlive(built);
    return after - before;
  }

  private static double Median(List<double> values) {
    var sorted = values.Order().ToList();
    return sorted.Count % 2 == 1 ? sorted[sorted.Count / 2] : (sorted[sorted.Count / 2 - 1] + sorted[sorted.Count / 2]) / 2;
  }

  private static long Sample(Random random, IrType type) => type.Kind switch {
    IrTypeKind.Bool => random.Next(2),
    IrTypeKind.I8 => (sbyte)random.Next(),
    IrTypeKind.U8 => (byte)random.Next(),
    IrTypeKind.I16 => (short)random.Next(),
    IrTypeKind.U16 => (ushort)random.Next(),
    IrTypeKind.I32 => random.Next(-1000, 1000),
    IrTypeKind.U32 => (uint)random.Next(0, 1000),
    _ => random.Next(-1000, 1000)
  };

  private static object Clr(IrType type, long value) => type.Kind switch {
    IrTypeKind.Bool => value != 0,
    IrTypeKind.I8 => (sbyte)value,
    IrTypeKind.U8 => (byte)value,
    IrTypeKind.I16 => (short)value,
    IrTypeKind.U16 => (ushort)value,
    IrTypeKind.I32 => (int)value,
    IrTypeKind.U32 => (uint)value,
    IrTypeKind.I64 => value,
    _ => (ulong)value
  };

  private static long Long(object value) => value switch {
    bool truth => truth ? 1 : 0,
    ulong word => unchecked((long)word),
    _ => Convert.ToInt64(value, CultureInfo.InvariantCulture)
  };

}
