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
/// O0630 (#4609): a switch that only gives constants is a table of them, its range checked with one
/// comparison; any other switch stays, with the first check that refused it in the report.
/// </summary>
[TestFixture]
public sealed class SwitchToValueTableTests {

  private static readonly RuleTarget _tables = RuleTarget.Neutral with { ValueTables = true };

  private static IrModule Import(string members) => PrototypeFixture.Import("F.cs", PrototypeFixture.Wrap(members));

  private static OptimizationResult Only(IrModule module, params string[] disabled) => Optimizer.Run(module, new OptimizerOptions {
    Target = _tables, Verify = true, Disabled = RuleTable.Default.Ids.Concat(disabled).ToHashSet()
  });

  private static bool HasSwitch(IrModule module) => module.Functions.Any(function => IrBodies.Statements(function.Body).OfType<IrSwitch>().Any());

  /// <summary>Checks that both modules give the same for every argument, and that the second has the tables and no switch.</summary>
  private static IrModule Tabled(string members, int tables, IEnumerable<object> arguments) {
    var before = Import(members);
    var after = Only(before).Module;
    Assert.That(HasSwitch(after), Is.False, IrText.Of(after));
    Assert.That(after.Constants.Count - before.Constants.Count, Is.EqualTo(tables), IrText.Of(after));
    foreach (var argument in arguments)
      Assert.That(IrInterpreter.Call(after, "F", [argument]), Is.EqualTo(IrInterpreter.Call(before, "F", [argument])), argument.ToString());

    return after;
  }

  private static RefusedRemark Refused(IrModule module) {
    var result = Only(module);
    Assert.That(IrText.Of(result.Module), Is.EqualTo(IrText.Of(module)));
    Assert.That(result.Applications, Is.Empty);
    return result.Remarks.OfType<RefusedRemark>().Single();
  }

  private static IEnumerable<object> Edges => new[] { int.MinValue, int.MinValue + 1, -1, 0, 1, 2, 3, 4, 5, 6, 11, 12, 13, int.MaxValue }.Cast<object>();

  private const string Days = "public static int F(int m) { switch (m) { case 1: return 31; case 2: return 28; case 3: return 31; case 4: return 30; case 5: return 31; case 6: return 30; case 7: return 31; case 8: return 31; case 9: return 30; case 10: return 31; case 11: return 30; case 12: return 31; default: return 0; } }";

  [Test]
  public void DaysOfTheMonth_AreATableOfBytes() {
    var after = Tabled(Days, 1, Edges);
    Assert.That((after.Constants[^1].Name, after.Constants[^1].Type, after.Constants[^1].Values.Count), Is.EqualTo(("FValues", IrType.Array(IrType.U8), 12)));
    Assert.That(new[] { 0, 2, 12, 13 }.Select(month => IrInterpreter.Call(after, "F", [month])), Is.EqualTo(new object[] { 0, 28, 31, 0 }));
  }

  /// <summary>The forms a switch gives constants in, each against the interpreter before the pass.</summary>
  [TestCase("public static int F(int m) { switch (m) { case 1: return 3; case 2: return 4; case 3: return 5; case 4: return 9; } return 7; }", 1, TestName = "TheReturnAfterIt_IsTheDefault")]
  [TestCase("public static int F(int m) { switch (m) { case 1: return 3; case 2: return 4; case 3: return 5; case 4: return 9; } return m; }", 1, TestName = "AComputedReturnAfterIt_Stays")]
  [TestCase("public static int F(int m) { var r = 1; switch (m) { case 1: r = 3; break; case 2: r = 4; break; case 3: r = 5; break; case 5: r = 9; break; default: r = 8; break; } return r; }", 1, TestName = "AHole_IsTheDefault")]
  [TestCase("public static int F(int m) { var r = m; switch (m) { case 1: r = 3; break; case 2: r = 4; break; case 3: r = 5; break; case 4: r = 9; break; } return r; }", 1, TestName = "WithoutADefault_TheVariableStays")]
  [TestCase("public static int F(int m) { int r, q; switch (m) { case 1: r = 3; q = 300; break; case 2: q = 400; r = 4; break; case 3: r = 5; q = 2; break; case 4: r = 9; q = 1; break; default: r = 0; q = 70000; break; } return r * q; }", 2, TestName = "TwoVariables_AreTwoTables")]
  [TestCase("public static int F(int m) { int r, q; switch (m) { case 1: r = 3; q = 3; break; case 2: q = 4; r = 4; break; case 3: r = 5; q = 5; break; case 4: r = 9; q = 9; break; default: r = 0; q = 0; break; } return r * q; }", 1, TestName = "EqualTables_AreOne")]
  [TestCase("public static int F(int m) { switch (m) { case -2: return 3; case -1: return 4; case 0: return 5; case 1: return 9; default: return 0; } }", 1, TestName = "NegativeLabels")]
  [TestCase("public static int F(int m) { switch (m) { case int.MinValue: return 3; case int.MinValue + 1: return 4; case int.MinValue + 2: return 5; case int.MinValue + 3: return 9; default: return 0; } }", 1, TestName = "LabelsAtTheStartOfTheType")]
  [TestCase("public static int F(int m) { switch (m) { case int.MaxValue: return 3; case int.MaxValue - 1: return 4; case int.MaxValue - 2: return 5; case int.MaxValue - 3: return 9; default: return 0; } }", 1, TestName = "LabelsAtTheEndOfTheType")]
  [TestCase("public static int F(int m) { switch (m) { case 1: case 2: case 3: return 3; case 4: case 5: return 4; default: return 0; } }", 1, TestName = "SeveralLabelsOfASection")]
  [TestCase("public static bool F(int m) { switch (m) { case 1: return true; case 2: return false; case 3: return true; case 4: return true; default: return false; } }", 1, TestName = "TruthValues")]
  [TestCase("public static string F(int m) { switch (m) { case 0: return \"zero\"; case 1: return \"one\"; case 2: return \"\"; case 3: return \"three\"; default: return \"?\"; } }", 1, TestName = "Texts")]
  [TestCase("public static double F(int m) { switch (m) { case 0: return 0.5; case 1: return -0.0; case 2: return double.NaN; case 3: return 1e300; default: return -1; } }", 1, TestName = "Floats")]
  [TestCase("public static long F(int m) { switch (m) { case 0: return 1; case 1: return long.MinValue; case 2: return 3; case 3: return long.MaxValue; default: return -1; } }", 1, TestName = "WideConstants")]
  [TestCase("public static int F(int m) { var s = 0; for (var i = 0; i < 9; i++) { int r; switch (i) { case 1: r = 3; break; case 2: r = 4; break; case 3: r = 5; break; case 4: r = 9; break; default: r = 1; break; } s += r; } return s + m; }", 1, TestName = "InALoop")]
  public void ASwitchOfConstants_IsATable(string members, int tables) => Tabled(members, tables, Edges);

  [Test]
  public void TheKey_IsComputedOnce() {
    var after = Tabled("static int count; static int Next(int m) { count++; return m; } public static int F(int m) { int r; switch (Next(m)) { case 1: r = 3; break; case 2: r = 4; break; case 3: r = 5; break; case 4: r = 9; break; default: r = 0; break; } return r + count * 100; }", 1, [2]);
    Assert.That(IrInterpreter.Call(after, "F", [2]), Is.EqualTo(104));
  }

  /// <summary>The element type is the narrowest that holds the constants, the unsigned one of two of a width.</summary>
  [TestCase("0", "255", "U8")]
  [TestCase("-1", "127", "I8")]
  [TestCase("-1", "128", "I16")]
  [TestCase("0", "65535", "U16")]
  [TestCase("-1", "65535", "I32")]
  [TestCase("0", "65536", "I32")]
  public void TheElementType_IsTheNarrowest(string low, string high, string kind) {
    var after = Tabled($"public static int F(int m) {{ switch (m) {{ case 1: return {low}; case 2: return {high}; case 3: return 1; case 4: return 2; default: return 0; }} }}", 1, Edges);
    Assert.That(after.Constants[^1].Type.Element!.Kind.ToString(), Is.EqualTo(kind));
  }

  /// <summary>A key whose every value has a label needs no comparison; one value more keeps it.</summary>
  [TestCase("x & 3", false)]
  [TestCase("3 & x", false)]
  [TestCase("x & 7", true)]
  [TestCase("x", true)]
  public void TheComparison_GoesWhereEveryValueHasALabel(string key, bool compared) {
    var after = Tabled($"public static int F(int x) {{ switch ({key}) {{ case 0: return 10; case 1: return 20; case 2: return 30; case 3: return 40; default: return 50; }} }}", 1, Edges);
    Assert.That(IrTree.Nodes(after.Functions.Single().Body).OfType<IrConditional>().Any(), Is.EqualTo(compared));
  }

  [Test]
  public void AnUnsignedRemainder_NeedsNoComparison() {
    var after = Tabled("public static int F(uint x) { switch (x % 4) { case 0: return 10; case 1: return 20; case 2: return 30; case 3: return 40; default: return 50; } }", 1, [0u, 1u, 2u, 3u, 4u, uint.MaxValue]);
    Assert.That(IrTree.Nodes(after.Functions.Single().Body).OfType<IrConditional>(), Is.Empty);
  }

  /// <summary>Each precondition with a switch that fails it, and the reason the report gives.</summary>
  [TestCase("static int log; static void Log() { log++; } public static int F(int m) { switch (m) { case 1: Log(); return 3; case 2: return 4; case 3: return 5; case 4: return 9; default: return 0; } }", RefusalReason.Effects, "does more than give constants", TestName = "ACallInASection")]
  [TestCase("public static int F(int m) { switch (m) { case 1: return m; case 2: return 4; case 3: return 5; case 4: return 9; default: return 0; } }", RefusalReason.Effects, "does more than give constants", TestName = "AComputedValue")]
  [TestCase("public static int F(int m) { var r = 0; switch (m) { case 1: r = 1; r = 2; break; case 2: r = 4; break; case 3: r = 5; break; case 4: r = 9; break; } return r; }", RefusalReason.Effects, "does more than give constants", TestName = "AVariableWrittenTwice")]
  [TestCase("public static int F(int m) { var r = 0; switch (m) { case 1: break; case 2: r = 4; break; case 3: r = 5; break; case 4: r = 9; break; } return r; }", RefusalReason.Effects, "does more than give constants", TestName = "AnEmptySection")]
  [TestCase("public static int F(int m) { int r = 0, q = 0; switch (m) { case 1: r = 1; q = 2; break; case 2: r = 4; break; case 3: r = 5; break; case 4: r = 9; break; } return r + q; }", RefusalReason.Shape, "the same variables", TestName = "ASecondVariableInOneSection")]
  [TestCase("public static int F(int m) { var r = 0; switch (m) { case 1: return 1; case 2: r = 4; break; case 3: r = 5; break; case 4: r = 9; break; } return r; }", RefusalReason.Shape, "the same variables", TestName = "AReturnAmongAssignments")]
  [TestCase("public static int F(long m) { switch (m) { case 1: return 1; case 2: return 4; case 3: return 5; case 4: return 9; default: return 0; } }", RefusalReason.Shape, "up to 32 bits", TestName = "AKeyOf64Bits")]
  [TestCase("public static int F(int m) { switch (m) { case 1: return 1; case 2: return 4; case 4: return 5; case 5: return 9; } return m; }", RefusalReason.Shape, "no default", TestName = "AHoleWithoutADefault")]
  [TestCase("public static int F(int m) { switch (m) { case 1: return 1; case 2: return 4; case 3: return 5; default: return 0; } }", RefusalReason.Profitability, "3 labels", TestName = "ThreeLabels")]
  [TestCase("public static int F(int m) { switch (m) { case 1: return 1; case 2: return 4; case 3: return 5; case 1000000: return 9; default: return 0; } }", RefusalReason.Profitability, "a table of 1000000 elements for 4 labels", TestName = "DistantLabels")]
  [TestCase("public static int F(int m) { switch (m) { case 0: return 1; case 2: return 4; case 3: return 5; case 10: return 9; default: return 0; } }", RefusalReason.Profitability, "a table of 11 elements for 4 labels", TestName = "JustTooSparse")]
  public void AnyOtherSwitch_Stays(string members, RefusalReason reason, string detail) {
    var refused = Refused(Import(members));
    Assert.That((refused.Rule, refused.Reason), Is.EqualTo(("O0630", reason)), refused.Detail);
    Assert.That(refused.Detail, Does.Contain(detail));
  }

  [Test]
  public void FortyPercentLabels_AreDenseEnough()
    => Tabled("public static int F(int m) { switch (m) { case 0: return 1; case 2: return 4; case 3: return 5; case 9: return 9; default: return 0; } }", 1, Edges);

  /// <summary>A table has at most <see cref="SwitchToValueTable.MaximumElements"/> elements; one more keeps the switch.</summary>
  [TestCase(SwitchToValueTable.MaximumElements, false)]
  [TestCase(SwitchToValueTable.MaximumElements + 1, true)]
  public void TheSizeOfATable_HasALimit(int labels, bool stays) {
    var key = new IrLocal("m", IrType.I32);
    var sections = Enumerable.Range(0, labels).Select(label => new IrSwitchSection([label], false, new IrBlock([new IrReturn(new IrConst(IrType.I32, label % 7))])))
      .Append(new IrSwitchSection([], true, new IrBlock([new IrReturn(new IrConst(IrType.I32, 0))]))).ToList();
    var module = new IrModule("M", [new IrFunction("F", true, IrType.I32, [key], [], new IrBlock([new IrSwitch(new IrLocalRef(key), sections)]))], []);
    Assert.That(HasSwitch(Only(module).Module), Is.EqualTo(stays));
  }

  /// <summary>A name the module or the function has is not taken again.</summary>
  [Test]
  public void Names_AreNew() {
    var after = Tabled("const int FValues = 5; public static int F(int index) { var index2 = index + FValues - 5; switch (index2) { case 1: return 1; case 2: return 4; case 3: return 5; case 4: return 9; default: return 0; } }", 1, Edges);
    Assert.That(after.Constants.Select(constant => constant.Name), Is.Unique);
    Assert.That(after.Functions.Single().Parameters.Concat(after.Functions.Single().Locals).Select(local => local.Name), Is.Unique);
  }

  /// <summary>A local hides what a module names the same in many a target: neither a table nor its index takes such a name, not even one of another function, which may read the same table.</summary>
  [TestCase("public static int F(int m) { var FValues = 7; switch (m) { case 1: FValues = 3; break; case 2: FValues = 4; break; case 3: FValues = 5; break; case 4: FValues = 9; break; } return FValues; }", "FValues2", "index")]
  [TestCase("public static int F(int m) => G(m) + H(m); private static int G(int m) { switch (m) { case 1: return 3; case 2: return 4; case 3: return 5; case 4: return 9; } return 7; } private static int H(int GValues) { switch (GValues) { case 1: return 3; case 2: return 4; case 3: return 5; case 4: return 9; } return GValues; }", "GValues2", "index")]
  [TestCase("private static readonly int[] index = [2, 3, 4]; public static int F(int m) { int r; switch (m) { case 1: r = 3; break; case 2: r = 4; break; case 3: r = 5; break; case 4: r = 9; break; default: r = 1; break; } return r + index[1]; }", "FValues", "index2")]
  public void ALocalAndATable_HaveDifferentNames(string members, string table, string index) {
    var after = Tabled(members, 1, Edges);
    Assert.That(after.Constants[^1].Name, Is.EqualTo(table));
    Assert.That(after.Functions.SelectMany(function => function.Locals).Select(local => local.Name), Does.Contain(index));
  }

  [Test]
  public void TheReport_NamesTheTables() {
    var result = Only(Import(Days));
    Assert.That(result.Applications.Single().ToString(), Is.EqualTo("O0630 switch to value table: 'F' statement 1"));
    Assert.That(result.Remarks.Single().ToString(), Is.EqualTo("O0630 applied: 'F' statement 1: 1 table of 12 elements"));
  }

  /// <summary>Switched off, at the level <c>none</c> and for a target that keeps its switches: the module as it was and no entry.</summary>
  [Test]
  public void SwitchedOff_NothingHappens() {
    var module = Import(Days);
    foreach (var options in new[] {
      new OptimizerOptions { Target = _tables, Disabled = new HashSet<string> { "O0630" } },
      new OptimizerOptions { Target = _tables, Level = OptimizationLevel.None },
      new OptimizerOptions()
    }) {
      var result = Optimizer.Run(module, options);
      Assert.That(IrText.Of(result.Module), Is.EqualTo(IrText.Of(module)));
      Assert.That(result.Applications, Is.Empty);
      Assert.That(result.Remarks.Where(remark => remark.Rule == "O0630"), Is.Empty);
    }
  }

  /// <summary>The pass through its interface, for the functions of a scope only.</summary>
  [Test]
  public void TheScope_LimitsThePass() {
    var module = Import(Days + Days.Replace("F(", "G(", StringComparison.Ordinal));
    var applied = new List<string>();
    var result = new SwitchToValueTable().Run(module, function => function.Name == "G", (function, position) => applied.Add($"{function} {position}"));
    Assert.That(applied, Is.EqualTo(new[] { "G 1" }));
    Assert.That(result.Functions.Count(function => IrBodies.Statements(function.Body).OfType<IrSwitch>().Any()), Is.EqualTo(1));
    Assert.That(new SwitchToValueTable().Run(module, _ => false, (_, _) => { }), Is.SameAs(module));
  }

  [Test]
  public void RandomSwitches_GiveTheSame() => AssertSame(200);

  [Test, Category("Slow")]
  public void FiveThousandRandomSwitches_GiveTheSame() => AssertSame(5000);

  /// <summary>Random switches over every key type of up to 32 bits, 32 arguments each: the edges of the type, the labels and their neighbours, and random ones.</summary>
  private static void AssertSame(int functions) {
    var random = new Random(630);
    var tabled = 0;
    for (var number = 0; number < functions; ++number) {
      var module = RandomSwitch(random, out var labels);
      var key = module.Functions[0].Parameters[0].Type;
      var after = Only(module).Module;
      tabled += HasSwitch(after) ? 0 : 1;
      var (least, most) = ((long)IrOperators.Minimum(key), (long)IrOperators.Maximum(key));
      var arguments = new List<long> { least, least + 1, 0, most - 1, most };
      arguments.AddRange(labels.SelectMany(label => new[] { label - 1, label, label + 1 }).Where(value => value >= least && value <= most).Take(20));
      while (arguments.Count < 32)
        arguments.Add(random.NextInt64(least, most + 1));

      foreach (var argument in arguments) {
        var value = Boxed(key, argument);
        Assert.That(IrInterpreter.Call(after, "F", [value]), Is.EqualTo(IrInterpreter.Call(module, "F", [value])), $"function {number}, argument {argument}: {IrText.Of(module)}");
      }
    }

    Assert.That(tabled, Is.GreaterThan(functions / 4), "the generator makes switches the pass takes");
  }

  private static object Boxed(IrType type, long value) => type.Kind switch {
    IrTypeKind.I8 => (sbyte)value,
    IrTypeKind.U8 => (byte)value,
    IrTypeKind.I16 => (short)value,
    IrTypeKind.U16 => (ushort)value,
    IrTypeKind.U32 => (uint)value,
    _ => (int)value
  };

  /// <summary>A function with one switch: labels near each other or not, sections that return or assign one or two variables, a few of them computing, with a default or without.</summary>
  private static IrModule RandomSwitch(Random random, out List<long> labels) {
    var types = new[] { IrType.I8, IrType.U8, IrType.I16, IrType.U16, IrType.I32, IrType.U32 };
    var key = new IrLocal("m", types[random.Next(types.Length)]);
    var (r, q) = (new IrLocal("r", IrType.I32), new IrLocal("q", IrType.I32));
    var (least, most) = ((long)IrOperators.Minimum(key.Type), (long)IrOperators.Maximum(key.Type));
    var count = random.Next(1, 12);
    var spread = count + random.Next(0, count * 2);
    var first = random.Next(4) switch { 0 => least, 1 => most - spread, _ => Math.Clamp(random.Next(-20, 20), least, most - spread) };
    labels = [.. Enumerable.Range(0, spread + 1).Select(offset => first + offset).OrderBy(_ => random.Next()).Take(count)];
    var (returns, second) = (random.Next(2) == 0, random.Next(3) == 0);
    IrConst Constant() => new(IrType.I32, random.Next(3) == 0 ? random.Next() : random.Next(-130, 260));
    IrBlock Body() {
      if (returns)
        return new([new IrReturn(random.Next(60) == 0 ? new IrConvert(IrType.I32, new IrLocalRef(key)) : Constant())]);

      var statements = new List<IrStmt> { new IrAssign(r, Constant()) };
      if (second)
        statements.Insert(random.Next(2), new IrAssign(q, Constant()));
      if (random.Next(2) == 0)
        statements.Add(new IrBreak());

      return new(statements);
    }

    var sections = new List<IrSwitchSection>();
    for (var index = 0; index < labels.Count;) {
      var taken = Math.Min(random.Next(1, 4), labels.Count - index);
      sections.Add(new(labels.GetRange(index, taken), false, Body()));
      index += taken;
    }

    if (random.Next(3) > 0)
      sections.Insert(random.Next(sections.Count + 1), new([], true, Body()));

    return new("M", [new IrFunction("F", true, IrType.I32, [key], [r, q], new IrBlock([
      new IrDeclare(r, new IrConst(IrType.I32, 11)), new IrDeclare(q, new IrConst(IrType.I32, 13)),
      new IrSwitch(new IrLocalRef(key), sections),
      new IrReturn(new IrBinary(IrBinaryOp.Add, new IrLocalRef(r), new IrBinary(IrBinaryOp.Multiply, new IrLocalRef(q), new IrConst(IrType.I32, 31))))
    ]))], []);
  }

}
