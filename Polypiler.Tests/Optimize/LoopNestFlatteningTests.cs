using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.IR;
using Polypiler.Core.Optimize;
using Polypiler.Core.Optimize.Passes;
using Polypiler.Core.Recognize;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Optimize;

/// <summary>
/// O0623 (#4623): a nest over the elements <c>y * w + x</c> is one loop over their number; any other nest stays,
/// with the first check that refused it in the report.
/// </summary>
[TestFixture]
public sealed class LoopNestFlatteningTests {

  private static readonly RuleTarget _flat = RuleTarget.Neutral with { FlatLoopNests = true };

  private static IrModule Import(string members) => PrototypeFixture.Import("F.cs", "using System; " + PrototypeFixture.Wrap(members));

  private static OptimizationResult Only(IrModule module, params string[] disabled) => Optimizer.Run(module, new OptimizerOptions {
    Target = _flat, Verify = true, Disabled = RuleTable.Default.Ids.Concat(disabled).ToHashSet()
  });

  private static int Loops(IrModule module) => module.Functions.Sum(function => IrBodies.Statements(function.Body).Count(statement => statement is IrFor or IrWhile));

  private static bool Multiplies(IrModule module) => module.Functions.Any(function => IrTree.Nodes(function.Body).Any(node => node is IrBinary { Op: IrBinaryOp.Multiply or IrBinaryOp.MultiplyChecked }));

  private static string Outcome(IrModule module, int length, params object[] arguments) {
    var elements = Enumerable.Range(0, length).Select(index => index * 3).ToArray();
    try {
      return $"{IrInterpreter.Call(module, "F", [elements, .. arguments])} | {string.Join(",", elements)}";
    } catch (Exception exception) {
      return $"{exception.GetType().Name} | {string.Join(",", elements)}";
    }
  }

  private static OptimizationResult Flat(string members, string count) {
    var result = Only(Import(members));
    Assert.That(result.Remarks.OfType<AppliedRemark>().Select(remark => remark.Detail), Is.EqualTo(new[] { $"one loop over {count} elements" }), string.Join("\n", result.Remarks));
    Assert.That(Loops(result.Module), Is.EqualTo(1), IrText.Of(result.Module));
    return result;
  }

  private static RefusedRemark Refused(string members) {
    var module = Import(members);
    var result = Only(module);
    Assert.That(IrText.Of(result.Module), Is.EqualTo(IrText.Of(module)));
    Assert.That(result.Applications, Is.Empty);
    return result.Remarks.OfType<RefusedRemark>().Single();
  }

  private static string Nest(string h, string w, string body, string parameters = "int[] p, int h, int w", string type = "int")
    => $"public static void F({parameters}) {{ for ({type} y = 0; y < {h}; y++) for ({type} x = 0; x < {w}; x++) {body} }}";

  [Test]
  public void AnImage_IsClearedByOneLoopWithoutAProduct() {
    var after = Flat(Nest("480", "640", "p[y * 640 + x] = 0;", "int[] p"), "307200").Module;
    Assert.That(Multiplies(after), Is.False);
    Assert.That(Outcome(after, 307200), Is.EqualTo(" | " + string.Join(",", Enumerable.Repeat(0, 307200))));
  }

  /// <summary>Two variables of one name are one local of the function, which stays for the loops that go on counting with it.</summary>
  [Test]
  public void OtherLoops_KeepTheirCounters() {
    var before = Import("public static int F(int[] p) { for (var y = 0; y < 3; y++) for (var x = 0; x < 4; x++) p[y * 4 + x] = 1; var s = 0; for (var y = 0; y < 5; y++) s += p[y] * y; for (var x = 0; x < 9; x++) s += p[x] * x; return s; }");
    var after = Only(before);
    Assert.That(after.Applications, Has.Count.EqualTo(1));
    Assert.That(Loops(after.Module), Is.EqualTo(3));
    Assert.That(Outcome(after.Module, 12), Is.EqualTo(Outcome(before, 12)));
  }

  /// <summary>The forms of a nest, each against the interpreter before the pass, for arrays that end before, at and behind its last element.</summary>
  [TestCase("public static void F(int[] p) { for (var y = 0; y < 3; y++) for (var x = 0; x < 4; x++) p[y * 4 + x] = 1; }", "12", TestName = "ARow_AtATime")]
  [TestCase("public static void F(int[] p) { for (var y = 0; y < 3; y++) for (var x = 0; x < 4; x++) p[x + 4 * y] += x + y * 4; }", "12", TestName = "TheOperands_InAnyOrder")]
  [TestCase("public static void F(int[] p) { for (var y = 0; y < 3; y++) { for (var x = 0; x < 4; x++) { p[y * 4 + x] = p[y * 4 + x] + 1; } } }", "12", TestName = "TheIndex_Twice")]
  [TestCase("public static void F(int[] p) { for (var y = 0; y < 3; y++) for (var x = 0; x < 4; x++) { if (p[y * 4 + x] > 9) continue; p[y * 4 + x] = 7; } }", "12", TestName = "AContinue")]
  [TestCase("public static int F(int[] p) { for (var y = 0; y < 3; y++) for (var x = 0; x < 4; x++) if (p[y * 4 + x] > 9) return y * 4 + x; return -1; }", "12", TestName = "AReturn")]
  [TestCase("public static void F(int[] p) { for (var y = 0; y < 3; y++) for (var x = 0; x < 4; x++) { var k = 0; while (true) { if (k++ > 2) break; p[y * 4 + x] += k; } } }", "12", TestName = "ABreakOfALoopInTheBody")]
  [TestCase("public static void F(int[] p) { for (var y = 0; y < 0; y++) for (var x = 0; x < 4; x++) p[y * 4 + x] = 1; }", "0", TestName = "NoRow")]
  [TestCase("public static void F(int[] p) { for (var y = 0; y < -3; y++) for (var x = 0; x < -4; x++) p[y * -4 + x] = 1; }", "0", TestName = "BoundsBelowZero")]
  [TestCase("public static void F(int[] p) { checked { for (var y = 0; y < 3; y++) for (var x = 0; x < 4; x++) p[y * 4 + x] = 1; } }", "12", TestName = "CheckedArithmetic")]
  [TestCase("public static void F(int[] p) { for (var y = 0L; y < 3; y++) for (var x = 0L; x < 4; x++) p[(int)(y * 4 + x)] = 1; }", "12", TestName = "WideCounters")]
  [TestCase("public static void F(int[] p) { for (var y = 0; y < 3; y++) for (var x = 0; x < 4; x++) p[(int)((long)y * 4 + x)] = 1; }", "12", TestName = "AWiderIndex")]
  [TestCase("public static void F(int[] p) { for (var y = 0; y < 3; y++) for (var x = 0; x < 4; x++) p[(int)((double)y * 4 + x)] = 1; }", "12", TestName = "AFloatingPointIndex")]
  public void ANest_IsOneLoop(string members, string count) {
    var before = Import(members);
    var result = Only(before);
    Assert.That(result.Remarks.OfType<AppliedRemark>().Single().Detail, Is.EqualTo($"one loop over {count} elements"));
    Assert.That(Loops(result.Module), Is.EqualTo(Loops(before) - 1));
    foreach (var length in new[] { 0, 1, 5, 11, 12, 13 })
      Assert.That(Outcome(result.Module, length), Is.EqualTo(Outcome(before, length)), $"{length} elements");
  }

  /// <summary>Bounds of variables whose intervals show that the product fits; the number of elements is computed once in front of the loop.</summary>
  [TestCase("if (h < 0 || h > 46340 || w < 0 || w > 46340) return;", TestName = "BoundsTestedInFront")]
  [TestCase("h &= 255; w &= 255;", TestName = "BoundsMaskedInFront")]
  public void KnownIntervals_AreEnough(string before) {
    var source = $"public static void F(int[] p, int h, int w) {{ {before} for (var y = 0; y < h; y++) for (var x = 0; x < w; x++) p[y * w + x] = 1; }}";
    var (module, after) = (Import(source), Flat(source, "h * w").Module);
    foreach (var (h, w) in new[] { (0, 0), (0, 5), (5, 0), (1, 1), (3, 4), (4, 3), (3, 5), (-1, 5), (-2, -3), (46341, 1) })
      Assert.That(Outcome(after, 12, h, w), Is.EqualTo(Outcome(module, 12, h, w)), $"{h} x {w}");
  }

  /// <summary>The product at the limit of a counter of 32 bits without a sign, and one above it, which would be 0.</summary>
  [TestCase("65535", "65537", true)]
  [TestCase("65536", "65536", false)]
  [TestCase("4294967295", "1", true)]
  [TestCase("2147483648", "2", false)]
  public void TheProduct_HasToFitTheCounter(string h, string w, bool fits) {
    var source = Nest(h + "u", w + "u", $"p[(int)(y * {w}u + x)] = 0;", "int[] p", "uint");
    if (fits)
      Flat(source, "4294967295");
    else
      Assert.That(Refused(source).Detail, Is.EqualTo($"{h} * {w} may overflow"));
  }

  /// <summary>With a sign the limit is that of the type, too.</summary>
  [TestCase("46341", "46341", false)]
  [TestCase("46341", "46340", true)]
  public void TheProduct_HasToFitACounterWithASign(string h, string w, bool fits)
    => Assert.That(Only(Import(Nest(h, w, $"p[y * {w} + x] = 0;", "int[] p"))).Applications, Has.Count.EqualTo(fits ? 1 : 0));

  /// <summary>Each precondition with a nest that fails it, and the reason the report gives.</summary>
  [TestCase("for (var y = 0; y < h; y++) for (var x = 0; x < w; x++) p[y * w + x] = 0;", "h * w may overflow", TestName = "UnknownBounds")]
  [TestCase("if (h > 100 || w > 100) return; for (var y = 0; y < h; y++) for (var x = 0; x < w; x++) p[y * w + x] = 0;", "h may be below zero", TestName = "BoundsThatMayBeBelowZero")]
  [TestCase("if (h < 0 || h > 100 || w > 100) return; for (var y = 0; y < h; y++) for (var x = 0; x < w; x++) p[y * w + x] = 0;", "w may be below zero", TestName = "AnInnerBoundThatMayBeBelowZero")]
  [TestCase("for (var y = 0; y < 3; y++) for (var x = 0; x < 4; x++) p[y * 4 + x] = x;", "a counter alone", TestName = "TheInnerCounterAlone")]
  [TestCase("for (var y = 0; y < 3; y++) for (var x = 0; x < 4; x++) p[y * 4 + x] = y;", "a counter alone", TestName = "TheOuterCounterAlone")]
  [TestCase("for (var y = 0; y < 3; y++) { p[0]++; for (var x = 0; x < 4; x++) p[y * 4 + x] = 0; }", "between the loops", TestName = "AStatementInFrontOfTheInnerLoop")]
  [TestCase("for (var y = 0; y < 3; y++) { for (var x = 0; x < 4; x++) p[y * 4 + x] = 0; p[0]++; }", "between the loops", TestName = "AStatementBehindTheInnerLoop")]
  [TestCase("h = 3; w = 4; for (var y = 0; y < h; y++) for (var x = 0; x < w; x++) { p[y * w + x] = 0; w = 4; }", "a bound changes", TestName = "AWrittenInnerBound")]
  [TestCase("h = 3; w = 4; for (var y = 0; y < h; y++) for (var x = 0; x < w; x++) { p[y * w + x] = 0; h--; }", "a bound changes", TestName = "AWrittenOuterBound")]
  [TestCase("for (var y = 0; y < 3; y++) for (var x = 0; x < 4; x++) { if (p[y * 4 + x] > 9) break; p[y * 4 + x] = 0; }", "leave the inner loop", TestName = "ABreak")]
  [TestCase("var y = 0; while (y < 3) { for (var x = 0; x < 4; x++) p[y * 4 + x] = 0; y++; } p[0] = y;", "behind the nest", TestName = "TheCounterBehindTheNest")]
  public void AnyOtherNest_Stays(string nest, string reason) {
    var refused = Refused($"public static void F(int[] p, int h, int w) {{ {nest} }}");
    Assert.That(refused.Rule, Is.EqualTo("O0623"));
    Assert.That(refused.Detail, Does.Contain(reason));
  }

  /// <summary>Nests without the index, or of another form, are not what the report is about.</summary>
  [TestCase("for (var y = 0; y < 5; y++) for (var x = 0; x < y; x++) p[y * y + x] = 0;", TestName = "ATriangle")]
  [TestCase("for (var y = 0; y < 3; y++) for (var x = 0; x < 4; x++) p[y * 5 + x] = 0;", TestName = "RowsWithAGap")]
  [TestCase("for (var y = 1; y < 3; y++) for (var x = 0; x < 4; x++) p[y * 4 + x] = 0;", TestName = "AStartBehindZero")]
  [TestCase("for (var y = 0; y < 3; y += 2) for (var x = 0; x < 4; x++) p[y * 4 + x] = 0;", TestName = "AStepOfTwo")]
  [TestCase("for (var y = 0; y <= 2; y++) for (var x = 0; x < 4; x++) p[y * 4 + x] = 0;", TestName = "AnotherComparison")]
  [TestCase("for (var y = 0; y < 3; y++) for (var x = 0; x < 4; x++) p[0]++;", TestName = "NoIndex")]
  [TestCase("for (var y = 0; y < 3; y++) for (var x = 0; x < 4; x++) p[(int)((float)y * 4 + x)] = 0;", TestName = "AnIndexThatMayBeRounded")]
  public void AnotherNest_IsNotNamed(string nest) {
    var module = Import($"public static void F(int[] p) {{ {nest} }}");
    var result = Only(module);
    Assert.That(IrText.Of(result.Module), Is.EqualTo(IrText.Of(module)));
    Assert.That(result.Remarks.Where(remark => remark is AppliedRemark), Is.Empty);
  }

  [Test]
  public void TheReport_NamesTheNest() {
    var result = Flat(Nest("480", "640", "p[y * 640 + x] = 0;", "int[] p"), "307200");
    Assert.That(result.Applications.Single().ToString(), Does.StartWith("O0623 loop nest flattening: 'F' statement "));
    Assert.That(result.Remarks.Single().ToString(), Does.StartWith("O0623 applied: 'F' statement ").And.EndWith(": one loop over 307200 elements"));
  }

  /// <summary>The names the pass takes are new, and the counters it replaced are gone.</summary>
  [Test]
  public void Names_AreNew() {
    var after = Flat("public static void F(int[] p, int index, int count) { index &= 7; count &= 7; for (var y = 0; y < index; y++) for (var x = 0; x < count; x++) p[y * count + x] = 1; }", "index * count").Module.Functions.Single();
    var names = after.Parameters.Concat(after.Locals).Select(local => local.Name).ToList();
    Assert.That(names, Is.Unique);
    Assert.That(names, Does.Not.Contain("x").And.Not.Contain("y"));
  }

  /// <summary>Switched off, at the level <c>none</c> and for a target that says nothing: the module as it was and no entry.</summary>
  [Test]
  public void SwitchedOff_NothingHappens() {
    var module = Import(Nest("480", "640", "p[y * 640 + x] = 0;", "int[] p"));
    foreach (var options in new[] {
      new OptimizerOptions { Target = _flat, Disabled = new HashSet<string> { "O0623" } },
      new OptimizerOptions { Target = _flat, Level = OptimizationLevel.None },
      new OptimizerOptions()
    }) {
      var result = Optimizer.Run(module, options);
      Assert.That(Loops(result.Module), Is.EqualTo(2));
      Assert.That(result.Remarks.Where(remark => remark.Rule == "O0623"), Is.Empty);
    }
  }

  /// <summary>The pass through its interface, for the functions of a scope only.</summary>
  [Test]
  public void TheScope_LimitsThePass() {
    var nest = Nest("3", "4", "p[y * 4 + x] = 0;", "int[] p");
    var module = Import(nest + nest.Replace("F(", "G(", StringComparison.Ordinal));
    var applied = new List<string>();
    var result = new LoopNestFlattening().Run(module, function => function.Name == "G", (function, _) => applied.Add(function));
    Assert.That(applied, Is.EqualTo(new[] { "G" }));
    Assert.That(Loops(result), Is.EqualTo(3));
    Assert.That(new LoopNestFlattening().Run(module, _ => false, (_, _) => { }), Is.SameAs(module));
  }

  [Test]
  public void RandomNests_GiveTheSame() => AssertSame(200);

  [Test, Category("Slow")]
  public void FiveThousandRandomNests_GiveTheSame() => AssertSame(5000);

  /// <summary>Random nests, 32 inputs each: bounds around zero and at the edges of the type, and arrays that end inside the nest.</summary>
  private static void AssertSame(int functions) {
    var random = new Random(623);
    var flattened = 0;
    foreach (var batch in Enumerable.Range(0, functions).Select(_ => RandomFunction(random)).Chunk(50)) {
      var before = Import(string.Concat(batch.Select((body, number) => $"public static int F{number}(int[] p, int h, int w) {{ {body} }} ")));
      var result = Only(before);
      flattened += result.Applications.Count;
      for (var number = 0; number < batch.Length; ++number)
        for (var input = 0; input < 32; ++input) {
          int Bound() => random.Next(10) switch { 0 => int.MinValue, 1 => int.MaxValue, 2 => -1, 3 => 65536, _ => random.Next(6) };
          var (h, w, length) = (Bound(), Bound(), random.Next(20));
          var elements = Enumerable.Range(0, length).Select(_ => random.Next(-9, 10)).ToArray();
          // A nest of so many passes over nothing would run for hours; one with a pass that reads the array ends in time.
          Assert.That(Result(result.Module, number, elements, h, w), Is.EqualTo(Result(before, number, elements, h, w)), $"h = {h}, w = {w}, {length} elements: {batch[number]}");
        }
    }

    Assert.That(flattened, Is.GreaterThan(functions / 6), "the generator makes nests the pass takes");
  }

  private static string Result(IrModule module, int number, int[] given, int h, int w) {
    var elements = given.ToArray();
    try {
      return $"{IrInterpreter.Call(module, $"F{number}", [elements, h, w])} | {string.Join(",", elements)}";
    } catch (Exception exception) {
      return $"{exception.GetType().Name} | {string.Join(",", elements)}";
    }
  }

  private static string RandomFunction(Random random) {
    string Pick(params string[] choices) => choices[random.Next(choices.Length)];
    var (h, w) = (Pick("h", "3", "4", "0"), Pick("w", "4", "5", "1"));
    var front = Pick("h &= 7; w &= 7;", "h &= 7; w &= 7;", "if (h < 0 || w < 0 || h > 46340 || w > 46340) return -1;", "if (h > 9 || w > 9) return -1;", "");
    // Bounds no test in front limits need an access that ends the nest; one of no columns would count its rows only.
    if (front.Length == 0 || front.Contains("46340"))
      front += " if (w == 0 || w < 0) return -2;";
    var index = Pick($"y * {w} + x", $"x + y * {w}", $"{w} * y + x");
    var body = Pick($"s += p[{index}];", $"p[{index}] += 2; s++;", $"{{ if (p[{index}] > 5) continue; s += p[{index}]; }}", $"{{ s += p[{index}]; if (s > 30) return s; }}", $"s = s * 31 + p[{index}];",
      $"s += p[{index}] + x;", $"{{ s += p[{index}]; if (s > 20) break; }}", $"s += p[y * {w} + x + 1];");
    return $"var s = 0; {front} for (var y = {Pick("0", "0", "0", "0", "1")}; y < {h}; y++) for (var x = 0; x < {w}; x++) {(body.StartsWith('{') ? body : "{ " + body + " }")} return s;";
  }

}
