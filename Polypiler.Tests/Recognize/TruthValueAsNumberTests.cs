using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.Backends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Core.Optimize;
using Polypiler.Core.Recognize;
using Polypiler.Core.Verification.Proofs;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Recognize;

/// <summary>
/// O0632 (#4631): a choice between two numbers a constant apart becomes a sum with the truth value; the oracle is the
/// interpreter's run of the function as it was.
/// </summary>
[TestFixture]
public sealed class TruthValueAsNumberTests {

  private static readonly TruthValueForm _words = new(32, true);
  private static readonly TruthValueForm _sums = new(64, false);

  private static readonly int[] _edges = [int.MinValue, int.MinValue + 1, -9, -8, -1, 0, 1, 2, 3, 4, 7, 8, int.MaxValue - 1, int.MaxValue];

  private static OptimizationResult Run(IrModule module, TruthValueForm? form) => Optimizer.Run(module, new OptimizerOptions {
    Prover = new SmtRecognitionProver(), Verify = true, Disabled = RuleTable.Default.Ids.Where(id => id != "O0632").ToHashSet(),
    Target = RuleTarget.Neutral with { TruthValues = form }
  });

  private static IrModule Import(string source) => PrototypeFixture.Import("F.cs", PrototypeFixture.Wrap("public static " + source));

  private static bool Chooses(IrModule module) => module.Functions.Any(function => IrTree.Nodes(function.Body).Any(node => node is IrConditional) || IrBodies.Statements(function.Body).Any(statement => statement is IrIf));

  private static void AssertSame(IrModule before, IrModule after, params object[] arguments)
    => Assert.That(IrInterpreter.Call(after, "F", arguments), Is.EqualTo(IrInterpreter.Call(before, "F", arguments)), string.Join(", ", arguments));

  /// <summary>Every distance a target that scales takes, either branch, both forms of the choice, and the wrap at the ends of the type.</summary>
  [TestCase("int F(int x, int n) => x > 3 ? n + 1 : n;")]
  [TestCase("int F(int x, int n) => x > 3 ? n - 1 : n;")]
  [TestCase("int F(int x, int n) => x > 3 ? n + 8 : n;")]
  [TestCase("int F(int x, int n) => x > 3 ? n : n - 8;")]
  [TestCase("int F(int x, int n) => x >= 3 ? n : n + 1;")]
  [TestCase("int F(int x, int n) => x <= 3 ? n : n + 1;")]
  [TestCase("int F(int x, int n) => x < 3 ? n : n + 1;")]
  [TestCase("int F(int x, int n) => x == 3 ? n : n + 1;")]
  [TestCase("int F(int x, int n) => x != 3 ? n : n + 1;")]
  [TestCase("int F(int x, int n) => x > 3 ? n + int.MinValue : n;")]
  [TestCase("int F(int x, int n) { if (x > n) n = n + 1; return n; }")]
  [TestCase("int F(int x, int n) { if (x > 3) n--; else { } return n; }")]
  [TestCase("int F(int x, int n) { var c = x > 3; if (c) ++n; return n; }")]
  [TestCase("int F(int x, int n) { var c = x > 3; if (!c) ++n; return n; }")]
  [TestCase("int F(int x, int n) => n + (x > 3 ? 1 : 0);")]
  [TestCase("int F(int x, int n) => (x > 3 ? 0 : 4) - n;")]
  [TestCase("int F(int x, int n) => n & (x > 3 ? -1 : 0);")]
  [TestCase("int F(int x, int n) => n ^ (x > 3 ? 16 : 0);")]
  [TestCase("int F(int x, int n) => n | (x > 3 ? 0 : -2);")]
  public void AChoice_IsASum(string source) {
    var before = Import(source);
    var after = Run(before, _words);
    Assert.That((after.Applications.Count, Chooses(after.Module)), Is.EqualTo((1, false)), string.Join("; ", after.Notes));
    Assert.That(after.Notes, Has.Some.Contains("smt-bitvector"));
    foreach (var x in _edges)
      foreach (var n in _edges)
        AssertSame(before, after.Module, x, n);
  }

  /// <summary>A target that only sums takes one and nothing else, in a variable that keeps the sum, of 32 or 64 bits.</summary>
  [TestCase("int F(int x, int n) { if (x > 3) ++n; return n; }", 1)]
  [TestCase("int F(int x, int n) { n = x > 3 ? n + 1 : n; return n; }", 1)]
  [TestCase("int F(int x, int n) { n += x > 3 ? 1 : 0; return n; }", 1)]
  [TestCase("int F(int x, int n) { n -= x > 3 ? 1 : 0; return n; }", 1)]
  [TestCase("int F(int x, int n) { long s = n; if (x > 3) ++s; return (int)s; }", 1)]
  [TestCase("int F(int x, int n) { if (x > 3) n += 8; return n; }", 0)]
  [TestCase("int F(int x, int n) => x > 3 ? n + 1 : n;", 0)]
  [TestCase("int F(int x, int n) => n + (x > 3 ? 1 : 0);", 0)]
  [TestCase("int F(int x, int n) { var y = 0; y = n + (x > 3 ? 1 : 0); return y; }", 0)]
  public void ATargetThatOnlySums_KeepsTheOtherChoices(string source, int applications) {
    var before = Import(source);
    var after = Run(before, _sums);
    Assert.That(after.Applications, Has.Count.EqualTo(applications), string.Join("; ", after.Notes));
    foreach (var x in _edges)
      foreach (var n in _edges)
        AssertSame(before, after.Module, x, n);
  }

  /// <summary>What stays, with the reason where the shape was the one of the rule.</summary>
  [TestCase("int F(int x, int n) => x > 3 ? n + 3 : n;", "the values are 3 apart")]
  [TestCase("int F(int x, int n) => n + (x > 3 ? 7 : 0);", "the values are 7 apart")]
  [TestCase("long F(int x, long n) => x > 3 ? n + 1 : n;", "no conversion of a truth value to i64")]
  [TestCase("int F(int x, int n) => x > 3 && n > 3 ? n + 1 : n;", "the condition is more than one comparison")]
  [TestCase("int F(int x, int n) => x++ > 3 ? n + 1 : n;", "the condition has effects")]
  [TestCase("int F(int x, int n) => n + (x > 3 ? 5 : 4);", null)]
  [TestCase("int F(int x, int n) => x > 3 ? x + 1 : n;", null)]
  [TestCase("int F(int x, int n) => n * (x > 3 ? 1 : 0);", null)]
  [TestCase("int F(int x, int n) => x > 3 ? 1 : 0;", null)]
  [TestCase("double F(int x, double n) => x > 3 ? n + 1 : n;", null)]
  [TestCase("int F(int x, int n) { if (x > 3) ++n; else --n; return n; }", null)]
  [TestCase("int F(int x, int n) { if (x > 3) { ++n; ++x; } return n + x; }", null)]
  [TestCase("int F(int x, int n) => checked(x > 3 ? n + 1 : n);", null)]
  public void AnotherShape_Stays(string source, string? reason) {
    var after = Run(Import(source), _words);
    Assert.That(after.Applications, Is.Empty);
    Assert.That(after.Notes, reason is null ? Is.Empty : Has.Some.Contains(reason));
  }

  /// <summary>The arm that calls runs for its condition alone.</summary>
  [Test]
  public void AnArmWithACall_Stays() {
    var before = PrototypeFixture.Import("F.cs", PrototypeFixture.Wrap("static int s; static int Next() => ++s; public static int F(int x) { var n = 5; n = x > 3 ? n + 1 : Next(); return n * 10 + s; }"));
    var after = Run(before, _words);
    Assert.That(after.Applications, Is.Empty);
    Assert.That((IrInterpreter.Call(after.Module, "F", [4]), IrInterpreter.Call(after.Module, "F", [3])), Is.EqualTo((60, 11)));
  }

  /// <summary>A condition that traps does so before the number changes, and still does.</summary>
  [Test]
  public void ATrapInTheCondition_StaysWhereItIs() {
    var before = Import("int F(int[] a, int i, int n) { if (a[i] > 0) ++n; return n; }");
    var after = Run(before, _words);
    Assert.That(after.Applications, Has.Count.EqualTo(1));
    Assert.That(IrInterpreter.Call(after.Module, "F", [new[] { 5, -5 }, 0, 7]), Is.EqualTo(8));
    Assert.That(IrInterpreter.Call(after.Module, "F", [new[] { 5, -5 }, 1, 7]), Is.EqualTo(7));
    Assert.That(() => IrInterpreter.Call(after.Module, "F", [new[] { 5, -5 }, 2, 7]), Throws.InstanceOf<IrTrapException>());
  }

  /// <summary>The comparison of a NaN is false, and so is its opposite.</summary>
  [TestCase("int F(double x, int n) { if (x > 3) ++n; return n; }")]
  [TestCase("int F(double x, int n) => x > 3 ? n : n + 1;")]
  public void AComparisonOfFloats_KeepsItsNaN(string source) {
    var before = Import(source);
    var after = Run(before, _words);
    Assert.That(after.Applications, Has.Count.EqualTo(1));
    foreach (var x in new[] { double.NaN, 2.5, 3.0, 3.5, double.PositiveInfinity })
      AssertSame(before, after.Module, x, 7);
  }

  /// <summary>A target that asks for loops alone keeps the choice that runs once.</summary>
  [TestCase("int F(int x, int n) { if (x > 3) ++n; return n; }", 0)]
  [TestCase("int F(int x, int n) { while (x > 3) { x /= 2; if (x > 3) ++n; } return n; }", 1)]
  [TestCase("int F(int x, int n) { do { x /= 2; n = n + (x > 3 ? 1 : 0); } while (x > 3); return n; }", 1)]
  public void AChoiceThatRunsOnce_StaysWhereOnlyLoopsAreAsked(string source, int applications) {
    var before = Import(source);
    var after = Run(before, _words with { OnlyInLoops = true });
    Assert.That(after.Applications, Has.Count.EqualTo(applications));
    Assert.That(after.Notes, applications == 0 ? Has.Some.Contains("outside a loop") : Is.Not.Empty);
    foreach (var x in _edges)
      AssertSame(before, after.Module, x, 7);
  }

  [Test]
  public void ATargetThatDoesNotAsk_KeepsTheChoice() => Assert.That(Run(Import("int F(int x, int n) => x > 3 ? n + 1 : n;"), null).Applications, Is.Empty);

  /// <summary>Without a prover nothing is accepted.</summary>
  [Test]
  public void WithoutAProof_TheChoiceStays() => Assert.That(Optimizer.Run(Import("int F(int x, int n) => x > 3 ? n + 1 : n;"), new OptimizerOptions {
    Disabled = RuleTable.Default.Ids.Where(id => id != "O0632").ToHashSet(), Target = RuleTarget.Neutral with { TruthValues = _words }
  }).Applications, Is.Empty);

  [Test]
  public void RandomFunctions_KeepTheirResults() => AssertRandom(25);

  [Test, Category("Slow")]
  public void FiveThousandRandomFunctions_KeepTheirResults() => AssertRandom(5_000);

  /// <summary>Functions of one to four choices over two variables, run on 32 pairs of edge values and random ones with and without the rule.</summary>
  private static void AssertRandom(int functions) {
    var random = new Random(632);
    var rewritten = 0;
    int[] distances = [1, -1, 2, 8, -16, 3, int.MinValue];
    string[] comparisons = ["<", "<=", ">", ">=", "==", "!="];
    string Pick(IReadOnlyList<string> texts) => texts[random.Next(texts.Count)];
    for (var number = 0; number < functions; ++number) {
      var lines = Enumerable.Range(0, random.Next(1, 5)).Select(_ => {
        var condition = $"{Pick(["x", "n"])} {Pick(comparisons)} {Pick(["x", "n", "0", "3", "-7"])}";
        var (target, k) = (Pick(["x", "n"]), distances[random.Next(distances.Length)]);
        return random.Next(4) switch {
          0 => $"if ({condition}) {target} += {k};",
          1 => $"{target} = {condition} ? {target} + {k} : {target};",
          2 => $"{target} = {condition} ? {target} : {target} - 1;",
          _ => $"{target} {Pick(["+=", "-=", "^=", "&=", "|="])} {condition} ? {k} : 0;"
        };
      });
      var source = $"int F(int x, int n) {{ {string.Join(" ", lines)} return x * 31 + n; }}";
      var before = Import(source);
      var after = Run(before, _words);
      rewritten += after.Applications.Count;
      for (var run = 0; run < 32; ++run) {
        object[] arguments = [run < 14 ? _edges[run] : random.Next(int.MinValue, int.MaxValue), run % 3 == 0 ? _edges[random.Next(_edges.Length)] : random.Next(-10, 10)];
        if (!Equals(IrInterpreter.Call(after.Module, "F", arguments), IrInterpreter.Call(before, "F", arguments)))
          Assert.Fail($"{source} differs for {string.Join(", ", arguments)}");
      }
    }

    Assert.That(rewritten, Is.GreaterThan(functions / 2));
  }

  /// <summary>The conversion of a truth value the rule writes: 1 or 0 of an integer type, wrapping, and nothing else.</summary>
  [Test]
  public void ATruthValue_ConvertsToAnIntegerAlone() {
    IrModule Module(IrType type, IrConversion contract) {
      var truth = new IrLocal("c", IrType.Bool);
      return new("M", [new IrFunction("F", true, type, [truth], [], new IrBlock([new IrReturn(new IrConvert(type, new IrLocalRef(truth), contract))]))]);
    }

    Assert.That(IrVerifier.Verify(Module(IrType.I32, IrConversion.Wrap)), Is.Empty);
    Assert.That((IrInterpreter.Call(Module(IrType.I32, IrConversion.Wrap), "F", [true]), IrInterpreter.Call(Module(IrType.I32, IrConversion.Wrap), "F", [false])), Is.EqualTo((1, 0)));
    Assert.That(IrInterpreter.Call(Module(IrType.U64, IrConversion.Wrap), "F", [true]), Is.EqualTo(1UL));
    Assert.That(IrVerifier.Verify(Module(IrType.I32, IrConversion.Trap)), Is.Not.Empty);
    Assert.That(IrVerifier.Verify(Module(IrType.F64, IrConversion.Wrap)), Is.Not.Empty);
  }

  /// <summary>C++ adds the comparison itself, and as an unsigned number where the signed sum might overflow.</summary>
  [TestCase("uint", "n += x > 3;")]
  [TestCase("ulong", "n += x > 3;")]
  [TestCase("int", "n += static_cast<std::uint32_t>(x > 3);")]
  [TestCase("long", "n += static_cast<std::uint64_t>(x > 3);")]
  public void Cpp_AddsTheComparison(string type, string sum) {
    var module = Run(Import($"{type} F(int x, {type} n) {{ if (x > 3) ++n; return n; }}"), _sums).Module;
    Assert.That(CppEmitter.Emit(module, CppProfile.Cpp20).Single(file => file.Path.EndsWith(".cpp", StringComparison.Ordinal)).Content, Does.Contain(sum));
  }

  /// <summary>JavaScript converts with Number, and never into a BigInt.</summary>
  [Test]
  public void JavaScript_ConvertsIntoANumberAlone() {
    var profile = JavaScriptProfile.Parse("es2022", "esm");
    var module = Run(Import("int F(int x, int n) { if (x > 3) ++n; return n; }"), _words).Module;
    Assert.That(JavaScriptEmitter.Emit(module, profile).Single().Content, Does.Contain("n = (n + Number(x > 3)) | 0;"));
    var wide = Run(Import("long F(int x, long n) { if (x > 3) ++n; return n; }"), _sums).Module;
    Assert.That(() => JavaScriptEmitter.Emit(wide, profile), Throws.Exception.With.Message.Contains("conversion of a truth value"));
  }

}
