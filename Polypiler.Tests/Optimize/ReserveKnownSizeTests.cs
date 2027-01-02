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
/// O0648 (#4648): a new list a counted loop fills is made with the capacity it needs; any other stays, with
/// the first check that refused it in the report.
/// </summary>
[TestFixture]
public sealed class ReserveKnownSizeTests {

  private const int Cap = ReserveKnownSize.MaximumFromOutside;

  private static readonly RuleTarget _lists = RuleTarget.Neutral with { ListCapacities = true };

  private static IrModule Import(string members) => PrototypeFixture.Import("F.cs", "using System; using System.Collections.Generic; " + PrototypeFixture.Wrap(members));

  private static OptimizationResult Only(IrModule module, params string[] disabled) => Optimizer.Run(module, new OptimizerOptions {
    Target = _lists, Verify = true, Disabled = RuleTable.Default.Ids.Concat(disabled).ToHashSet()
  });

  private static IEnumerable<IrCollection> Lists(IrModule module) => module.Functions.SelectMany(function => IrTree.Nodes(function.Body)).OfType<IrCollection>().Where(list => list.Op == IrCollectionOp.ListNew);

  /// <summary>The module after the pass, whose first list has the capacity of a text.</summary>
  private static IrModule Reserved(string members, string capacity) {
    var result = Only(Import(members));
    Assert.That(result.Remarks.OfType<AppliedRemark>().Select(remark => remark.Rule), Is.EqualTo(new[] { "O0648" }), string.Join("\n", result.Remarks));
    Assert.That(result.Remarks.OfType<AppliedRemark>().Single().Detail, Does.EndWith($"is made with room for {capacity} elements"));
    Assert.That(Lists(result.Module).First().Arguments, Has.Count.EqualTo(1));
    return result.Module;
  }

  private const string Squares = "public static int[] F(int n) { var l = new List<int>(); for (var i = 0; i < n; i++) l.Add(i * i); return l.ToArray(); } ";

  [TestCase(int.MinValue, 0)]
  [TestCase(-1, 0)]
  [TestCase(0, 0)]
  [TestCase(1, 1)]
  [TestCase(5, 5)]
  public void Squares_HaveRoomForEachOfThem(int n, int count) {
    var after = Reserved(Squares, "max(n, 0)");
    Assert.That(IrInterpreter.Call(after, "F", [n]), Is.EqualTo(Enumerable.Range(0, count).Select(i => i * i).ToArray()));
  }

  /// <summary>The ends a loop may have, and the room each gives.</summary>
  [TestCase("public static int[] F(int[] a) { var l = new List<int>(); for (var i = 0; i < a.Length; i++) l.Add(a[i]); return l.ToArray(); }", "a.length", TestName = "ALength")]
  [TestCase("public static int[] F(int[] a) { var l = new List<int>(); for (var i = 0; i < a.Length; i++) { l.Add(a[i]); l.Add(i); } return l.ToArray(); }", "min(a.length, 65536) * 2", TestName = "TwoAppends_OfALength")]
  [TestCase("public static int[] F(int[] a) { var l = new List<int>(); for (var i = 0; i < a.Length; i += 3) l.Add(a[i]); return l.ToArray(); }", "a.length / 3 + 1", TestName = "AStep")]
  [TestCase("public static int[] F(int[] a) { var l = new List<int>(); for (var i = 0; i < 5; i++) l.Add(a[i]); return l.ToArray(); }", "5", TestName = "FiveElements")]
  [TestCase("public static int[] F(int[] a) { var l = new List<int>(); for (var i = 9; i >= 0; i -= 2) l.Add(i); return l.ToArray(); }", "5", TestName = "DownByTwo")]
  [TestCase("public static int[] F(int[] a) { var l = new List<int>(); for (var i = 0; i < 65536; i++) l.Add(a[i]); return l.ToArray(); }", "65536", TestName = "TheGreatestConstant")]
  [TestCase("public static int[] F(int[] a) { var l = new List<int>(); var n = a.Length; for (var i = 0; i < n; i++) l.Add(a[i]); return l.ToArray(); }", null, TestName = "ALengthInAVariableMadeAfterIt")]
  [TestCase("public static int[] F(int[] a) { var n = a.Length; var l = new List<int>(); for (var i = 0; i < n; i++) l.Add(a[i]); return l.ToArray(); }", "n", TestName = "ALengthInAVariableMadeBeforeIt")]
  [TestCase("public static int[] F(int[] a) { var l = new List<int>(); for (var i = 0; i < a.Length; i++) if (a[i] > 2) l.Add(1); else l.Add(2); return l.ToArray(); }", "a.length", TestName = "BothBranches")]
  [TestCase("public static int[] F(int[] a) { var l = new List<int>(); for (var i = 0; i < a.Length; i++) for (var k = 0; k < 4; k++) l.Add(k); return l.ToArray(); }", "min(a.length, 65536) * 4", TestName = "ALoopBetweenConstantsInIt")]
  public void TheEnd_GivesTheRoom(string members, string? capacity) {
    var before = Import(members);
    var after = capacity is null ? Only(before).Module : Reserved(members, capacity);
    Assert.That(Lists(after).Single().Arguments, Has.Count.EqualTo(capacity is null ? 0 : 1));
    foreach (var length in new[] { 0, 1, 2, 3, 4, 5, 6, 7, 20 })
      AssertSame(before, after, Enumerable.Range(0, length).ToArray());
  }

  /// <summary>The same result, or the same exception.</summary>
  private static void AssertSame(IrModule before, IrModule after, params object[] arguments)
    => Assert.That(Outcome(after, arguments), Is.EqualTo(Outcome(before, arguments)), () => IrText.Of(before));

  private static object? Outcome(IrModule module, object[] arguments) {
    try {
      var result = IrInterpreter.Call(module, "F", [.. arguments.Select(argument => argument is int[] numbers ? numbers.ToArray() : argument)]);
      return result is int[] elements ? string.Join(",", elements) : result;
    } catch (Exception exception) {
      return exception.GetType().Name + exception.Message;
    }
  }

  private const string FromOutside = "public static int[] F(int n, int[] a) { var l = new List<int>(); for (var i = 0; i < n; i++) l.Add(a[i]); return l.ToArray(); }";

  /// <summary>A number from outside is asked for up to the limit: where the input ends before it, so does the program.</summary>
  [TestCase(0, 0)]
  [TestCase(1, 1)]
  [TestCase(Cap, Cap)]
  [TestCase(Cap + 1, Cap)]
  [TestCase(int.MaxValue, Cap)]
  [TestCase(-5, 0)]
  public void ANumberFromOutside_IsAskedForUpToTheLimit(int n, int room) {
    var after = Reserved(FromOutside, "min(max(n, 0), 65536)");
    var capacity = Lists(after).Single().Arguments[0];
    var asked = after with { Functions = [new IrFunction("G", true, IrType.I32, [after.Functions[0].Parameters[0]], [], new IrBlock([new IrReturn(capacity)]))] };
    Assert.That(IrInterpreter.Call(asked, "G", [n]), Is.EqualTo(room));
    AssertSame(Import(FromOutside), after, n, new[] { 1, 2, 3 });
  }

  /// <summary>Each precondition with a loop that fails it, and the reason the report gives.</summary>
  [TestCase("for (var i = 0; i < n; i++) { if (i > 2) continue; l.Add(i); }", "a pass may end before it adds an element", TestName = "AContinue")]
  [TestCase("for (var i = 0; i < n; i++) { if (i > 2) break; l.Add(i); }", "a pass may end before it adds an element", TestName = "ABreak")]
  [TestCase("for (var i = 0; i < n; i++) if (i > 2) l.Add(i);", "not every pass adds an element", TestName = "ABranchThatAddsNothing")]
  [TestCase("for (var i = 0; i < a.Length; i++) if (i > 2) l.Add(i);", "not every pass adds an element", TestName = "ABranchThatAddsNothing_OfALength")]
  [TestCase("for (var i = n; i < a.Length; i++) l.Add(i);", "the number of passes is not known", TestName = "AnUnknownStart")]
  [TestCase("for (var i = 0; i * i < n; i++) l.Add(i);", "the number of passes is not known", TestName = "AnUnknownCondition")]
  [TestCase("for (var i = 0; i < n; i++) { l.Add(a[i]); n--; }", "the number of passes is not known", TestName = "AnEndTheLoopWrites")]
  [TestCase("for (var i = 0; i < a.Length; i++) { l.Add(a[i]); l.Clear(); }", "does more with the list", TestName = "AListTheLoopClears")]
  [TestCase("for (var i = 0; i < a.Length; i++) { l.Add(a[i]); l = new List<int>(); }", "does more with the list", TestName = "AListTheLoopReplaces")]
  [TestCase("n = a[0]; for (var i = 0; i < n; i++) l.Add(i);", "not known where the list is made", TestName = "AnEndWrittenAfterTheList")]
  [TestCase("a[0] = 7; for (var i = 0; i < a.Length; i++) l.Add(i);", "not known where the list is made", TestName = "ALengthBehindAnEffect")]
  [TestCase("for (var i = 0; i < 4; i++) l.Add(i);", "at most 4 elements", TestName = "FourElements")]
  [TestCase("for (var i = 0; i < a.Length; i++) for (var k = 0; k < 257; k++) l.Add(k);", "257 elements in every pass", TestName = "ManyInAPass")]
  public void AnyOtherLoop_KeepsTheList(string loop, string reason) {
    var module = Import($"public static int[] F(int n, int[] a) {{ var l = new List<int>(); {loop} return l.ToArray(); }}");
    var result = Only(module);
    Assert.That(IrText.Of(result.Module), Is.EqualTo(IrText.Of(module)));
    Assert.That(result.Applications, Is.Empty);
    Assert.That(result.Remarks.OfType<RefusedRemark>().Select(remark => remark.Rule).Distinct(), Is.EqualTo(new[] { "O0648" }));
    Assert.That(result.Remarks.OfType<RefusedRemark>().First().Detail, Does.StartWith("'l': ").And.Contain(reason));
  }

  [Test]
  public void ManyInAPass_AtTheLimit()
    => Reserved("public static int[] F(int[] a) { var l = new List<int>(); for (var i = 0; i < a.Length; i++) for (var k = 0; k < 256; k++) l.Add(k); return l.ToArray(); }", "min(a.length, 65536) * 256");

  /// <summary>An end of more bits than a size has is cut before it is converted.</summary>
  [TestCase("uint", "(i32)min(n, 65536)")]
  [TestCase("long", "(i32)min(max(n, 0), 65536)")]
  [TestCase("byte", "(i32)n")]
  public void AnEndOfAnotherType_IsConverted(string type, string capacity) {
    var members = $"public static int[] F({type} n) {{ var l = new List<int>(); for ({type} i = 0; i < n; i++) l.Add(1); return l.ToArray(); }}";
    var after = Reserved(members, capacity);
    AssertSame(Import(members), after, type switch { "uint" => 7u, "long" => 7L, _ => (object)(byte)7 });
  }

  [Test]
  public void AListOfAnInnerBlock_IsMadeInEveryPass()
    => Reserved("public static int F(int[] a) { var s = 0; for (var k = 0; k < 3; k++) { var l = new List<int>(); for (var i = 0; i < a.Length; i++) l.Add(a[i] + k); s += l.Count; } return s; }", "a.length");

  [Test]
  public void ALambdaThatHoldsTheList_KeepsIt() {
    var result = Only(Import("public static int F(int[] a) { var l = new List<int>(); for (var i = 0; i < a.Length; i++) l.Add(a[i]); Func<int> f = () => l.Count; return f(); }"));
    Assert.That(result.Remarks.OfType<RefusedRemark>().Single().Detail, Does.Contain("a lambda holds the list"));
    Assert.That(Lists(result.Module).Single().Arguments, Is.Empty);
  }

  [Test]
  public void TheReport_NamesTheRoom() {
    var result = Only(Import(Squares));
    Assert.That(result.Applications.Single().ToString(), Does.StartWith("O0648 reserve known size: 'F' statement "));
    Assert.That(result.Remarks.Single().ToString(), Does.StartWith("O0648 applied: 'F' statement ").And.EndWith(": 'l' is made with room for max(n, 0) elements"));
  }

  /// <summary>A second run finds the capacity and leaves it.</summary>
  [Test]
  public void ASecondRun_ChangesNothing() {
    var once = Only(Import(Squares)).Module;
    var twice = Only(once);
    Assert.That(IrText.Of(twice.Module), Is.EqualTo(IrText.Of(once)));
    Assert.That(twice.Remarks, Is.Empty);
  }

  /// <summary>Switched off, at the level <c>none</c> and for a target whose lists take no capacity: the module as it was and no entry.</summary>
  [Test]
  public void SwitchedOff_NothingHappens() {
    var module = Import(Squares);
    foreach (var options in new[] {
      new OptimizerOptions { Target = _lists, Disabled = new HashSet<string> { "O0648" } },
      new OptimizerOptions { Target = _lists, Level = OptimizationLevel.None },
      new OptimizerOptions()
    }) {
      var result = Optimizer.Run(module, options);
      Assert.That(Lists(result.Module).Single().Arguments, Is.Empty);
      Assert.That(result.Applications.Where(application => application.ToString().StartsWith("O0648", StringComparison.Ordinal)), Is.Empty);
      Assert.That(result.Remarks.Where(remark => remark.Rule == "O0648"), Is.Empty);
    }
  }

  /// <summary>The pass through its interface, for the functions of a scope only.</summary>
  [Test]
  public void TheScope_LimitsThePass() {
    var module = Import(Squares + Squares.Replace("F(", "G(", StringComparison.Ordinal));
    var applied = new List<string>();
    var result = new ReserveKnownSize().Run(module, function => function.Name == "G", (function, _) => applied.Add(function));
    Assert.That(applied, Is.EqualTo(new[] { "G" }));
    Assert.That(Lists(result).Count(list => list.Arguments.Count == 1), Is.EqualTo(1));
    Assert.That(new ReserveKnownSize().Run(module, _ => false, (_, _) => { }), Is.SameAs(module));
  }

  /// <summary>A capacity below zero is an error of the one who asks for it.</summary>
  [TestCase(0, false)]
  [TestCase(-1, true)]
  public void TheInterpreter_TakesNoCapacityBelowZero(int capacity, bool throws) {
    var list = new IrCollection(IrCollectionOp.ListNew, IrType.List(IrType.I32), [new IrConst(IrType.I32, capacity)]);
    var module = new IrModule("M", [new IrFunction("F", true, IrType.I32, [], [], new IrBlock([new IrReturn(new IrCollection(IrCollectionOp.ListCount, IrType.I32, [list]))]))], []);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    if (throws)
      Assert.That(() => IrInterpreter.Call(module, "F", []), Throws.InstanceOf<ArgumentOutOfRangeException>());
    else
      Assert.That(IrInterpreter.Call(module, "F", []), Is.Zero);
  }

  [Test]
  public void TheVerifier_TakesOneNumberAsACapacity() {
    IrModule Of(params IrExpr[] arguments) => new("M", [new IrFunction("F", true, IrType.List(IrType.I32), [], [], new IrBlock([new IrReturn(new IrCollection(IrCollectionOp.ListNew, IrType.List(IrType.I32), arguments))]))], []);
    Assert.That(IrVerifier.Verify(Of()), Is.Empty);
    Assert.That(IrVerifier.Verify(Of(new IrConst(IrType.I64, 1))), Is.Not.Empty);
    Assert.That(IrVerifier.Verify(Of(new IrConst(IrType.I32, 1), new IrConst(IrType.I32, 1))), Is.Not.Empty);
  }

  [Test]
  public void RandomLoops_GiveTheSame() => AssertSame(200);

  [Test, Category("Slow")]
  public void FiveThousandRandomLoops_GiveTheSame() => AssertSame(5000);

  /// <summary>Random loops that fill a list, 32 arguments each: lengths from 0 to 9 and ends around them and at the edges of the type.</summary>
  private static void AssertSame(int functions) {
    var random = new Random(648);
    var reserved = 0;
    foreach (var batch in Enumerable.Range(0, functions).Select(_ => RandomFunction(random)).Chunk(50)) {
      var module = Import(string.Concat(batch.Select((body, number) => $"public static int[] F{number}(int n, int[] a) {{ {body} }} ")));
      var after = Only(module).Module;
      for (var number = 0; number < batch.Length; ++number) {
        reserved += Lists(after with { Functions = [after.Functions.Single(function => function.Name == $"F{number}")] }).Any(list => list.Arguments.Count > 0) ? 1 : 0;
        for (var input = 0; input < 32; ++input) {
          var numbers = Enumerable.Range(0, random.Next(10)).Select(_ => random.Next(-5, 12)).ToArray();
          var n = random.Next(8) switch { 0 => int.MinValue, 1 => int.MaxValue, 2 => -1, 3 => 0, _ => random.Next(12) };
          Assert.That(Result(after, number, n, numbers), Is.EqualTo(Result(module, number, n, numbers)), $"n = {n}, a = {string.Join(",", numbers)}: {batch[number]}");
        }
      }
    }

    Assert.That(reserved, Is.GreaterThan(functions / 6), "the generator makes loops the pass takes");
  }

  private static string Result(IrModule module, int number, int n, int[] numbers) {
    var given = numbers.ToArray();
    try {
      return $"{string.Join(",", (int[])IrInterpreter.Call(module, $"F{number}", [n, given])!)} | {string.Join(",", given)}";
    } catch (Exception exception) {
      return $"{exception.GetType().Name} | {string.Join(",", given)}";
    }
  }

  private static string RandomFunction(Random random) {
    string Pick(params string[] choices) => choices[random.Next(choices.Length)];
    // A loop to a number from outside always reads the array, which ends it in time.
    var end = Pick("n", "a.Length", "m", "6", "Math.Min(n, a.Length)");
    var add = end == "n" ? "l.Add(a[i]);" : Pick("l.Add(i);", "l.Add(a[i % 3]);", "l.Add(i * n);");
    var body = Pick(add, add, add + " l.Add(i);", $"if (i % 2 == 0) {{ {add} }} else {{ l.Add(a[i]); }}", $"{add} if (i > 2) l.Add(7);", $"{add} for (var k = 0; k < 3; k++) l.Add(k);",
      $"{add} if (i == 4) continue; l.Add(9);", $"{add} if (i == 4) break;", $"{add} a[i] = i;", $"{add} if (l.Count > 5) l.Clear();");
    var between = Pick("", "", "", "var q = n;", "a[0] = 3;", "n = Math.Min(n, 5);");
    return $"var m = a.Length; var l = new List<int>(); {between} for (var i = {Pick("0", "0", "0", "1")}; i {Pick("<", "<", "<", "<=")} {end}; i += {Pick("1", "1", "2", "3")}) {{ {body} }} return l.ToArray();";
  }

}
