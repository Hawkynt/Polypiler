using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Core.Optimize.Target;
using static Polypiler.Tests.Backends.Cpp.CppTestHarness;

namespace Polypiler.Tests.Optimize;

/// <summary>
/// Whole numbers in the fields of objects (#3987), and what divides a number. The oracle is the interpreter on the module
/// before the pass.
/// </summary>
[TestFixture]
public sealed class FloatCountersFieldsTests {

  private static readonly HashSet<string> _fields = ["RATE", "WORDS"];

  private static IrModule Script(string source) {
    var imported = JavaScriptFrontend.Import("Fields.mjs", source);
    Assert.That(imported.Module, Is.Not.Null, string.Join("; ", imported.Diagnostics.Select(diagnostic => diagnostic.Message)));
    return imported.Module! with { Name = "Fields" };
  }

  private static IrModule Lowered(IrModule module, IReadOnlySet<string>? fields) {
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var lowered = FloatCounters.Run(module, calls: true, fields: fields);
    Assert.That(IrVerifier.Verify(lowered), Is.Empty);
    foreach (var n in FloatCountersTests.Arguments)
      Assert.That(FloatCountersTests.Called(lowered, "f", n), Is.EqualTo(FloatCountersTests.Called(module, "f", n)), $"n = {n}");
    return lowered;
  }

  /// <summary>The integers a method reads a field as; <c>f64</c> where some place reads it as the double it is.</summary>
  private static string Reads(IrModule module, string method, string field) {
    var body = module.Functions.Single(function => function.Name.Contains(method, StringComparison.Ordinal)).Body;
    var nodes = IrTree.Nodes(body).ToList();
    if (module.Types.SelectMany(type => type.Fields).Single(candidate => candidate.Name == field).Type is { IsInteger: true } integer)
      return $"a field of {integer}".ToLowerInvariant();
    bool IsRead(IrExpr node) => node is IrFieldLoad load && load.Field.Name == field;
    var converted = nodes.OfType<IrConvert>().Where(convert => IsRead(convert.Operand)).ToList();
    return converted.Count < nodes.Count(IsRead) ? "f64" : string.Join(" ", converted.Select(convert => convert.Type.ToString()).Distinct()).ToLowerInvariant();
  }

  private static string Sized(string constructor, string rest = "", string uses = "return 0;")
    => $"const T = [3, 1, 4, 1, 5, 9, 2, 6, 5]; class Sized {{ constructor(kind) {{ {constructor} }} {rest} "
      + "sum() { let t = 0; for (let i = 0; i < this.WORDS; ++i) t = (t * 31 + T[i]) | 0; return t; } } "
      + $"export function f(n) {{ n = n | 0; const s = new Sized(n & 1); {uses.Replace("return 0;", "")} return s.sum(); }}";

  /// <summary>Test design 1 and 2: what the stores write decides how the module reads the field.</summary>
  [TestCase("this.WORDS = kind === 0 ? 4 : 8;", "a field of i32")]
  [TestCase("this.WORDS = kind === 0 ? 16 / 4 : 8;", "i32")]
  [TestCase("this.RATE = kind === 0 ? 16 : 24; this.WORDS = this.RATE / 4;", "i32")]
  [TestCase("this.RATE = kind === 0 ? 16 : 24; this.WORDS = this.RATE / 8 / 1;", "i32")]
  [TestCase("this.RATE = kind === 0 ? 16 : 24; this.WORDS = this.RATE / 16;", "f64")]
  [TestCase("this.RATE = kind === 0 ? 16 : 18; this.WORDS = this.RATE / 4;", "f64")]
  [TestCase("this.RATE = kind === 0 ? 16 : 24; this.WORDS = this.RATE / -4;", "f64")]
  [TestCase("this.WORDS = kind === 0 ? 4 : 7.5;", "f64")]
  [TestCase("this.WORDS = 16 / 4; if (kind === 0) this.WORDS = 24 / 4;", "i32")]
  [TestCase("this.WORDS = 16 / 4; if (kind === 0) this.WORDS = 7.5;", "f64")]
  [TestCase("this.WORDS = 7.5; if (kind === 0) this.WORDS = 16 / 4;", "f64")]
  [TestCase("this.WORDS = kind !== 5 ? 6 / 2 : 9007199254740991;", "i64")]
  [TestCase("this.WORDS = kind !== 5 ? 6 / 2 : 9007199254740992;", "f64")]
  [TestCase("this.WORDS = kind === 0 ? 4 : -0;", "f64")]
  [TestCase("this.WORDS = kind === 0 ? 4 : NaN;", "f64")]
  public void TheStores_DecideHowAFieldIsRead(string constructor, string read)
    => Assert.That(Reads(Lowered(Script(Sized(constructor)), _fields), "sum", "WORDS"), Is.EqualTo(read));

  /// <summary>Test design 3: a store of another function counts as well, one that adds for ever leaves no bound, and one behind the end never runs.</summary>
  [TestCase("s.WORDS = n / 2;", "f64")]
  [TestCase("s.WORDS = 6.0;", "i32")]
  [TestCase("s.WORDS = s.WORDS + 0.5;", "f64")]
  [TestCase("s.WORDS += 1;", "f64")]
  [TestCase("if (n < 0) { throw new Error('no'); s.WORDS = 0.5; }", "i32")]
  public void EveryStore_Counts(string uses, string read)
    => Assert.That(Reads(Lowered(Script(Sized("this.WORDS = kind === 0 ? 2.0 : 6 / 2;", uses: uses)), _fields), "sum", "WORDS"), Is.EqualTo(read));

  /// <summary>Test design 3: a reference and a store in a lambda keep the double; so does a field nobody vouches for.</summary>
  [Test]
  public void WhatIsHidden_KeepsTheDouble() {
    var module = Script(Sized("this.WORDS = kind === 0 ? 4 : 16 / 2;"));
    Assert.That(Reads(Lowered(module, null), "sum", "WORDS"), Is.EqualTo("f64"));
    Assert.That(Reads(Lowered(module, new HashSet<string>()), "sum", "WORDS"), Is.EqualTo("f64"));
    Assert.That(Reads(Lowered(module, new HashSet<string> { "RATE" }), "sum", "WORDS"), Is.EqualTo("f64"));
    Assert.That(Reads(Lowered(module, _fields), "sum", "WORDS"), Is.EqualTo("i32"));

    // The same module with one more function, which nobody calls but others may.
    var field = module.Types.SelectMany(type => type.Fields).Single(candidate => candidate.Name == "WORDS");
    var self = L("self", IrTree.Nodes(module.Functions.Single(function => function.Name.Contains("sum", StringComparison.Ordinal)).Body).OfType<IrFieldLoad>().First().Target.Type);
    var place = new IrFieldLoad(R(self), field);
    IrModule With(params IrStmt[] body) => module with { Functions = [.. module.Functions, Function("others", IrType.I32, [self], [.. body, new IrReturn(I(0))])] };
    string Read(IrModule changed) => Reads(Lowered(changed, _fields), "sum", "WORDS");
    IrExprStmt Lambda(params IrStmt[] body) => new(new IrInvoke(IrType.I32, new IrLambda(IrType.Function(IrType.I32, self.Type), [], [self], [], Block(body)), [R(self)]));
    var store = new IrFieldStore(R(self), field, F64(2));
    Assert.That(Read(With(store)), Is.EqualTo("i32"));
    Assert.That(Read(With(Lambda(new IrReturn(new IrBlockValue(Block(store), I(0)))))), Is.EqualTo("f64"));
    Assert.That(Read(With(new IrDeclare(L("r", IrType.F64) with { Mode = IrLocalMode.Ref }, new IrRef(place)))), Is.EqualTo("f64"));
    Assert.That(Read(With(Lambda(store, new IrReturn(I(0))))), Is.EqualTo("f64"));
  }

  private static IrExpr P => R(L("p", IrType.F64));

  private static IEnumerable<TestCaseData> Quotients() {
    IrBinary Of(IrBinaryOp op, IrExpr left, double right) => Bin(op, left, F64(right));
    // p is 0, 4, 8 ... 60.
    yield return new("p / 1", P, 1, true);
    yield return new("p / 2", P, 2, true);
    yield return new("p / 4", P, 4, true);
    yield return new("p / 8", P, 8, false);
    yield return new("p / 3", P, 3, false);
    yield return new("p / -4, a -0", P, -4, false);
    yield return new("p / 0", P, 0, false);
    yield return new("p / 0.5", P, 0.5, false);
    yield return new("(p + 6) / 2", Of(IrBinaryOp.Add, P, 6), 2, true);
    yield return new("(p + 6) / 4", Of(IrBinaryOp.Add, P, 6), 4, false);
    yield return new("(p - 8) / 4", Of(IrBinaryOp.Subtract, P, 8), 4, true);
    yield return new("(p - 7) / 4", Of(IrBinaryOp.Subtract, P, 7), 4, false);
    yield return new("p * 3 / 12", Of(IrBinaryOp.Multiply, P, 3), 12, true);
    yield return new("p * 3 / 24", Of(IrBinaryOp.Multiply, P, 3), 24, false);
    yield return new("p % 12 / 4", Of(IrBinaryOp.Remainder, P, 12), 4, true);
    yield return new("p % 6 / 2", Of(IrBinaryOp.Remainder, P, 6), 2, true);
    yield return new("p % 6 / 4", Of(IrBinaryOp.Remainder, P, 6), 4, false);
    yield return new("min(p, 14) / 2", new IrIntrinsic(IrIntrinsicOp.Min, IrType.F64, [P, F64(14)]), 2, true);
    yield return new("min(p, 14) / 4", new IrIntrinsic(IrIntrinsicOp.Min, IrType.F64, [P, F64(14)]), 4, false);
    yield return new("max(p, 16) / 4", new IrIntrinsic(IrIntrinsicOp.Max, IrType.F64, [P, F64(16)]), 4, true);
    yield return new("max(p, 15) / 4", new IrIntrinsic(IrIntrinsicOp.Max, IrType.F64, [P, F64(15)]), 4, false);
    yield return new("-(p + 4) / 4", new IrUnary(IrUnaryOp.Negate, Of(IrBinaryOp.Add, P, 4)), 4, true);
    yield return new("-(p + 4) / 8", new IrUnary(IrUnaryOp.Negate, Of(IrBinaryOp.Add, P, 4)), 8, false);
    yield return new("p * 2^54 / 4, beyond 2^53", Of(IrBinaryOp.Multiply, P, Math.Pow(2, 52)), 4, false);
  }

  /// <summary>Test design 1 and 2: a number that divides a counter in steps of 4 divides what is computed from it, and its quotient is whole.</summary>
  [TestCaseSource(nameof(Quotients))]
  public void AQuotientWithoutARest_IsWhole(string _, IrExpr dividend, double divisor, bool isWhole) {
    var (n, p, t) = (L("n", IrType.I32), L("p", IrType.F64), L("t", IrType.I32));
    var quotient = new IrConvert(IrType.I32, Bin(IrBinaryOp.Divide, dividend, F64(divisor)), IrConversion.Saturate);
    var module = new IrModule("Fields", [Function("f", IrType.I32, [n],
      new IrDeclare(p, F64(0)), new IrDeclare(t, I(0)),
      new IrWhile(Bin(IrBinaryOp.Less, R(p), F64(64)), Block(new IrAssign(t, Bin(IrBinaryOp.Add, Bin(IrBinaryOp.Multiply, R(t), I(31)), quotient)), new IrAssign(p, Bin(IrBinaryOp.Add, R(p), F64(4))))),
      new IrReturn(Bin(IrBinaryOp.Add, R(t), R(n))))]);
    Assert.That(IrTree.Nodes(Lowered(module, null).Functions[0].Body).All(node => node.Type != IrType.F64), Is.EqualTo(isWhole));
  }

}
