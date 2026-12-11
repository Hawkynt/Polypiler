using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.IR;
using Polypiler.Core.Optimize;
using Polypiler.Core.Optimize.Cost;
using Polypiler.Core.Verification.Proofs;
using Polypiler.Prototypes.EGraph;

// The harness of the spike #2228: both prototypes over the prototype fixtures, measured in work units.
// usage: dotnet run -- <repository root> <output folder>
var root = args.Length > 0 ? args[0] : Directory.GetCurrentDirectory();
var output = args.Length > 1 ? args[1] : Path.Combine(root, "egraph-out");
Directory.CreateDirectory(output);

string[] fixtures = [
  "Adler32", "Arrays", "Crc32", "Fnv1a", "Numbers", "Operators", "Statements",
  "wide/BinarySearch", "wide/BubbleSort", "wide/Conversions", "wide/Crc16", "wide/Crc32Table", "wide/DigitSum", "wide/Fir",
  "wide/Fletcher16", "wide/Fnv1a64", "wide/Horner", "wide/Library", "wide/OperatorsWide", "wide/RunLength", "wide/SplitMix64",
  "wide/StatementsWide", "wide/Tables", "wide/Xorshift64",
  "recognize/RecognizeRotate", "recognize/RecognizePopCountSwar", "recognize/RecognizeMultiply", "bits/XxHash32", "bits/SipHash24"
];
var profiles = new (string Name, string Path)[] {
  ("wide", Path.Combine(root, "tests/fixtures/optimize/cost/wide.yaml")),
  ("narrow", Path.Combine(root, "tests/fixtures/optimize/cost/narrow.yaml")),
  ("slowmul", Path.Combine(root, "docs/adr/evidence/0302/slowmul.yaml"))
};
var pricings = profiles.Select(p => (p.Name, Price: new Pricing(new CostModel(TargetCostProfile.Load(p.Path))))).ToList();
var rules = RuleSet.All();
const int Runs = 20;
const int NodeLimit = 10_000;
const int IterationLimit = 30;

var perFixture = new StringBuilder();
perFixture.AppendLine("| Fixture | Roots | Term nodes | Engine | Stop | E-nodes | Classes/values | Work units | Iterations | Hashes over 20 runs | Mismatches (IrInterpreter) |");
perFixture.AppendLine("| --- | ---: | ---: | --- | --- | ---: | ---: | ---: | ---: | ---: | ---: |");
var costs = new StringBuilder();
costs.AppendLine("| Fixture | Profile | Original | Greedy fixpoint (O0001, O0100, O0102, O0125, ... at default) | egg-style | aegraph |");
costs.AppendLine("| --- | --- | ---: | ---: | ---: | ---: |");
var recog = new StringBuilder();
recog.AppendLine("| Fixture | Form | Original | Greedy | egg-style | aegraph |");
recog.AppendLine("| --- | --- | ---: | ---: | ---: | ---: |");
var largest = ("", 0, (IrModule?)null);
var random = new Random(2228);

foreach (var fixture in fixtures) {
  var name = fixture[(fixture.LastIndexOf('/') + 1)..];
  var source = File.ReadAllText(Path.Combine(root, "tests/fixtures/prototype", fixture + ".cs"));
  var module = CSharpFrontend.Import(name + ".cs", source).Module ?? throw new InvalidOperationException(fixture);
  var greedy = Optimizer.Run(module, new OptimizerOptions {
    Prover = new SmtRecognitionProver(),
    Disabled = new HashSet<string> { "O0006", "O0023", "O0463", "O0381", "O0383", "O0002", "O0464" }
  }).Module;

  var regions = module.Functions.Select(Regions.Of).ToList();
  var greedyRegions = greedy.Functions.Select(Regions.Of).ToList();
  var termNodes = regions.Sum(r => r.Roots.Sum(t => t.Size()));
  var rootCount = regions.Sum(r => r.Roots.Count);
  if (termNodes > largest.Item2)
    largest = (fixture, termNodes, module);

  // egg-style
  var eggHashes = new HashSet<string>(StringComparer.Ordinal);
  var aegHashes = new HashSet<string>(StringComparer.Ordinal);
  (Stop Stop, int Nodes, int Classes, long Work, int Iterations) eggStats = default;
  (bool Exhausted, int Nodes, int Values, long Work) aegStats = default;
  List<(EggGraph G, List<int> Roots, Regions R)> eggs = [];
  List<(AcyclicGraph G, List<int> Roots, Regions R)> aegs = [];
  for (var run = 0; run < Runs; ++run) {
    eggs = [];
    aegs = [];
    eggStats = (Stop.Saturated, 0, 0, 0, 0);
    aegStats = (false, 0, 0, 0);
    foreach (var r in regions) {
      long budget = 64L * r.Roots.Sum(t => t.Size()) + 10_000; // PIPELINE.md: 64 units per node of the function, plus 10 000
      var g = new EggGraph();
      var ids = r.Roots.Select(g.AddTerm).ToList();
      g.Rebuild();
      var stop = g.Run(rules, budget, NodeLimit, IterationLimit);
      eggStats = (stop != Stop.Saturated ? stop : eggStats.Stop, eggStats.Nodes + g.NodeCount, eggStats.Classes + g.ClassCount, eggStats.Work + g.Work, Math.Max(eggStats.Iterations, g.Iterations));
      eggs.Add((g, ids, r));

      var a = new AcyclicGraph(rules, budget);
      var vids = r.Roots.Select(t => a.InsertTerm(t)).ToList();
      aegStats = (aegStats.Exhausted || a.BudgetExhausted, aegStats.Nodes + a.NodeCount, aegStats.Values + a.ValueCount, aegStats.Work + a.Work);
      aegs.Add((a, vids, r));
    }
    eggHashes.Add(Hash(eggs.Select(e => Extract.FromEgg(e.G, e.Roots, pricings[0].Price)).SelectMany(x => x.Roots).Select(t => t.ToString()), eggStats.ToString()));
    aegHashes.Add(Hash(aegs.Select(e => Extract.FromAcyclic(e.G, e.Roots, pricings[0].Price)).SelectMany(x => x.Roots).Select(t => t.ToString()), aegStats.ToString()));
  }

  // correctness: every extracted root against its original under the interpreter, 16 random inputs each
  var eggMismatch = 0;
  var aegMismatch = 0;
  foreach (var (pname, price) in pricings) {
    for (var i = 0; i < regions.Count; ++i) {
      var ex = Extract.FromEgg(eggs[i].G, eggs[i].Roots, price);
      var ax = Extract.FromAcyclic(aegs[i].G, aegs[i].Roots, price);
      for (var j = 0; j < regions[i].Roots.Count; ++j) {
        eggMismatch += Check(regions[i], regions[i].Roots[j], ex.Roots[j], random);
        aegMismatch += Check(regions[i], regions[i].Roots[j], ax.Roots[j], random);
      }
    }
  }

  perFixture.AppendLine($"| {fixture} | {rootCount} | {termNodes} | egg-style | {eggStats.Stop} | {eggStats.Nodes} | {eggStats.Classes} | {eggStats.Work} | {eggStats.Iterations} | {eggHashes.Count} | {eggMismatch} |");
  perFixture.AppendLine($"| {fixture} | | | aegraph | {(aegStats.Exhausted ? "WorkBudget" : "Single pass")} | {aegStats.Nodes} | {aegStats.Values} | {aegStats.Work} | 1 | {aegHashes.Count} | {aegMismatch} |");

  foreach (var (pname, price) in pricings) {
    var original = DagCost(regions, price);
    var greedyCost = DagCost(greedyRegions, price);
    var eggCost = eggs.Sum(e => Extract.FromEgg(e.G, e.Roots, price).DagCost);
    var aegCost = aegs.Sum(e => Extract.FromAcyclic(e.G, e.Roots, price).DagCost);
    costs.AppendLine($"| {fixture} | {pname} | {original} | {greedyCost} | {eggCost} | {aegCost} |");
  }

  foreach (var form in new[] { "RotateLeft", "RotateRight", "PopCount", "Multiply", "ShiftLeft" }) {
    int Count(IEnumerable<Term> ts) => ts.Sum(t => t.Count(form));
    var o = Count(regions.SelectMany(r => r.Roots));
    var gr = Count(greedyRegions.SelectMany(r => r.Roots));
    var e = Count(eggs.SelectMany(x => Extract.FromEgg(x.G, x.Roots, pricings[0].Price).Roots));
    var a = Count(aegs.SelectMany(x => Extract.FromAcyclic(x.G, x.Roots, pricings[0].Price).Roots));
    if (o + gr + e + a > 0)
      recog.AppendLine($"| {fixture} | {form} | {o} | {gr} | {e} | {a} |");
  }
  Console.Error.WriteLine($"{fixture}: egg {eggStats} aeg {aegStats}");
}

// the boundary of the budget on the largest fixture: once saturated (or stopped by the node limit) with a large budget, once exhausted
var boundary = new StringBuilder();
boundary.AppendLine("| Fixture | Budget (work units) | egg-style stop | egg-style work | aegraph stop | aegraph work | egg DAG cost (wide) | aegraph DAG cost (wide) |");
boundary.AppendLine("| --- | ---: | --- | ---: | --- | ---: | ---: | ---: |");
foreach (var b in new long[] { 2_000, 64L * largest.Item2 + 10_000, 50_000_000 }) { // per function, as the standard budget is
  var regions = largest.Item3!.Functions.Select(Regions.Of).ToList();
  Stop worst = Stop.Saturated;
  long ew = 0, aw = 0, ec = 0, ac = 0;
  var exhausted = false;
  foreach (var r in regions) {
    var g = new EggGraph();
    var ids = r.Roots.Select(g.AddTerm).ToList();
    var s = g.Run(rules, b, b >= 50_000_000 ? 200_000 : NodeLimit, b >= 50_000_000 ? 200 : IterationLimit);
    if (s != Stop.Saturated) worst = s;
    ew += g.Work;
    ec += Extract.FromEgg(g, ids, pricings[0].Price).DagCost;
    var a = new AcyclicGraph(rules, b);
    var v = r.Roots.Select(t => a.InsertTerm(t)).ToList();
    exhausted |= a.BudgetExhausted;
    aw += a.Work;
    ac += Extract.FromAcyclic(a, v, pricings[0].Price).DagCost;
  }
  boundary.AppendLine($"| {largest.Item1} | {b} | {worst} | {ew} | {(exhausted ? "WorkBudget" : "Single pass")} | {aw} | {ec} | {ac} |");
}

// algebra off: the rules alone, without commutativity and associativity, to show what they cost
var noAlgebra = new StringBuilder();
noAlgebra.AppendLine("| Fixture | egg-style work with algebra | without | egg DAG cost (wide) with | without |");
noAlgebra.AppendLine("| --- | ---: | ---: | ---: | ---: |");
foreach (var fixture in new[] { "recognize/RecognizeRotate", "recognize/RecognizeMultiply", "recognize/RecognizePopCountSwar", "bits/XxHash32" }) {
  var name = fixture[(fixture.LastIndexOf('/') + 1)..];
  var module = CSharpFrontend.Import(name + ".cs", File.ReadAllText(Path.Combine(root, "tests/fixtures/prototype", fixture + ".cs"))).Module!;
  long w1 = 0, w2 = 0, c1 = 0, c2 = 0;
  foreach (var r in module.Functions.Select(Regions.Of)) {
    long budget = 64L * r.Roots.Sum(t => t.Size()) + 10_000;
    foreach (var (set, isWith) in new[] { (rules, true), (RuleSet.All(algebra: false), false) }) {
      var g = new EggGraph();
      var ids = r.Roots.Select(g.AddTerm).ToList();
      g.Run(set, budget, NodeLimit, IterationLimit);
      var c = Extract.FromEgg(g, ids, pricings[0].Price).DagCost;
      if (isWith) { w1 += g.Work; c1 += c; } else { w2 += g.Work; c2 += c; }
    }
  }
  noAlgebra.AppendLine($"| {fixture} | {w1} | {w2} | {c1} | {c2} |");
}

File.WriteAllText(Path.Combine(output, "saturation.md"), perFixture.ToString());
File.WriteAllText(Path.Combine(output, "extraction-cost.md"), costs.ToString());
File.WriteAllText(Path.Combine(output, "recognized-forms.md"), recog.ToString());
File.WriteAllText(Path.Combine(output, "budget-boundary.md"), boundary.ToString());
File.WriteAllText(Path.Combine(output, "algebra.md"), noAlgebra.ToString());
Console.WriteLine(perFixture);
Console.WriteLine(costs);
Console.WriteLine(recog);
Console.WriteLine(boundary);
Console.WriteLine(noAlgebra);
return 0;

static string Hash(IEnumerable<string> lines, string stats)
  => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("\n", lines) + "\n" + stats)));

static long DagCost(IReadOnlyList<Regions> regions, Pricing price) {
  long total = 0;
  foreach (var r in regions) {
    var g = new EggGraph();
    var ids = r.Roots.Select(g.AddTerm).ToList();
    total += Extract.FromEgg(g, ids, price).DagCost;
  }
  return total;
}

static int Check(Regions region, Term original, Term extracted, Random random) {
  if (original.ToString() == extracted.ToString())
    return 0;
  var parameters = region.Vars.Select((v, i) => new IrLocal("v" + i.ToString(CultureInfo.InvariantCulture), v.Type))
    .Concat(region.Opaque.Select((o, i) => new IrLocal("o" + i.ToString(CultureInfo.InvariantCulture), o.Type))).ToList();
  IrFunction Fn(string n, Term t) => new(n, true, t.Type, parameters, [], new IrBlock([new IrReturn(t.ToIr(parameters, region.Vars.Count))]));
  var module = new IrModule("Check", [Fn("A", original), Fn("B", extracted)], []);
  var bad = 0;
  for (var i = 0; i < 16; ++i) {
    var argsIn = parameters.Select(p => Box(i == 0 ? 0 : i == 1 ? -1 : random.NextInt64(long.MinValue, long.MaxValue), p.Type)).ToArray();
    var a = IrInterpreter.Call(module, "A", argsIn);
    var b = IrInterpreter.Call(module, "B", argsIn);
    if (!Equals(a, b))
      ++bad;
  }
  return bad;
}

static object Box(long v, IrType t) => t.Kind switch {
  IrTypeKind.I8 => (sbyte)v, IrTypeKind.U8 => (byte)v, IrTypeKind.I16 => (short)v, IrTypeKind.U16 => (ushort)v,
  IrTypeKind.I32 => (int)v, IrTypeKind.U32 => (uint)v, IrTypeKind.I64 => v, IrTypeKind.U64 => (ulong)v,
  IrTypeKind.Bool => false,
  _ => null!
};

static class TermCount {
  public static int Count(this Term t, string op) => (t.Op == op ? 1 : 0) + t.Kids.Sum(k => k.Count(op));
}
