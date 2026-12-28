using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Core.Optimize;
using Polypiler.Core.Optimize.Target;
using static Polypiler.Tests.Backends.Cpp.CppTestHarness;

namespace Polypiler.Tests.Optimize;

/// <summary>
/// Whole numbers stay integers across the calls of a module (#3957). The oracle is the interpreter on the module before
/// the pass.
/// </summary>
[TestFixture]
public sealed class FloatCountersCallsTests {

  private const string Whole = "i32";
  private const string Long = "i64";
  private const string Double = "f64";

  private static readonly IrLocal _n = L("n", IrType.I32);
  private static readonly IrLocal _d = L("d", IrType.F64);
  private static readonly IrLocal _x = L("x", IrType.F64);
  private static readonly IrLocal _t = L("t", IrType.I32);

  private static IrConvert F(IrExpr value) => new(IrType.F64, value);

  private static IrConvert Int(IrExpr value) => new(IrType.I32, value, IrConversion.Saturate);

  private static IrIntrinsic Root(IrExpr value) => new(IrIntrinsicOp.Sqrt, IrType.F64, [value]);

  private static IrBinary Plus(IrExpr left, IrExpr right) => Bin(IrBinaryOp.Add, left, right);

  /// <summary>A function of the module, <c>int g(double x)</c>, called by <c>f</c>.</summary>
  private static IrFunction Own(params IrStmt[] body) => Function("g", false, IrType.I32, [_x], body);

  private static IrFunction Public(params IrStmt[] body) => Function("f", IrType.I32, [_n, _d], body);

  private static IrCall G(IrExpr argument) => new("g", IrType.I32, [argument]);

  private static IrModule Lowered(IrModule module) {
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var lowered = FloatCounters.Run(module, calls: true);
    Assert.That(IrVerifier.Verify(lowered), Is.Empty);
    foreach (var n in FloatCountersTests.Arguments)
      Assert.That(FloatCountersTests.Called(lowered, "f", n, n / 2.0), Is.EqualTo(FloatCountersTests.Called(module, "f", n, n / 2.0)), $"n = {n}");
    return lowered;
  }

  /// <summary>The types a function of the module takes and gives.</summary>
  private static string Signature(IrModule module, string name = "g")
    => module.Functions.Single(function => function.Name == name) is var function ? $"{string.Join(",", function.Parameters.Select(parameter => parameter.Type))}:{function.ReturnType}".ToLowerInvariant() : "";

  private static IrModule Script(string source) {
    var imported = JavaScriptFrontend.Import("Counted.mjs", source);
    Assert.That(imported.Module, Is.Not.Null, string.Join("; ", imported.Diagnostics.Select(diagnostic => diagnostic.Message)));
    return imported.Module! with { Name = "Counted" };
  }

  /// <summary>Test design 1: what every call passes, and what every return gives.</summary>
  [TestCase("function g(x) { let t = 0; for (let i = 0; i < x; i += 2) t = (t * 3 + (i | 0)) | 0; return t; }", "g(T.length - 1)", "i32:i32")]
  [TestCase("function g(x) { let t = 0; for (let i = 0; i < x; i += 2) t = (t * 3 + (i | 0)) | 0; return t; }", "g(4) + g(T.length / 2)", "f64:i32")]
  [TestCase("function g(x) { return T[x] | 0; }", "g(T.length - 1) + g(8)", "i32:u8")]
  [TestCase("function g(x) { x = x * 2; return T[x] | 0; }", "g(T.length - 6)", "i64:u8")]
  [TestCase("function g(x) { return x <= 0 ? 0 : (T[x] | 0) + g(x - 1); }", "g(n & 7)", "i32:f64")]
  [TestCase("function h(x) { return T[x + 1] | 0; } function g(x) { return h(x + 1); }", "g(T.length - 4)", "i32:u8")]
  [TestCase("function g(x) { return x * 2 + 1; }", "T[g(T.length - 6)]", "i32:i64")]
  [TestCase("function h(x) { return x + 1; } function g(x) { return h(x) + h(x + 1); }", "T[g(T.length - 7)]", "i32:i64")]
  // The remainder may be -0, so the result stays a double: its parameter has no use for an integer then (O0030 copies the function whole).
  [TestCase("function g(x) { return (x * 13 + 16) % 17; }", "g(n + 9)", "f64:f64")]
  public void WholeNumbers_StayIntegers(string functions, string value, string signature) {
    var lowered = Lowered(Script($"const T = [3, 1, 4, 1, 5, 9, 2, 6, 5]; {functions} export function f(n, d) {{ n = n | 0; d = +d; return ({value}) | 0; }}"));
    Assert.That(Signature(lowered), Is.EqualTo(signature));
  }

  /// <summary>Test design 2: the largest value passed decides the type, and so does the largest one returned.</summary>
  [TestCase(2147483647.0, Whole)]
  [TestCase(2147483648.0, Long)]
  [TestCase(-2147483648.0, Whole)]
  [TestCase(-2147483649.0, Long)]
  [TestCase(9007199254740991.0, Long)]
  [TestCase(9007199254740992.0, Double)]
  [TestCase(0.5, Double)]
  [TestCase(-0.0, Double)]
  [TestCase(double.NaN, Double)]
  public void TheValues_DecideTheType(double value, string type) {
    var taken = Lowered(new("Counters", [Own(new IrReturn(Int(R(_x)))), Public(new IrReturn(Bin(IrBinaryOp.Xor, G(F64(1)), G(F64(value)))))]));
    Assert.That(Signature(taken), Is.EqualTo(type + ":i32"));
    var given = Lowered(new("Counters", [
      Function("g", false, IrType.F64, [_n], new IrIf(Bin(IrBinaryOp.Less, R(_n), I(3)), Block(new IrReturn(F64(value))), null), new IrReturn(F64(1))),
      Public(new IrReturn(Int(new IrCall("g", IrType.F64, [R(_n)]))))
    ]));
    Assert.That(Signature(given), Is.EqualTo("i32:" + type));
  }

  private static IEnumerable<TestCaseData> Kept() {
    var body = new IrReturn(Int(R(_x)));
    var taken = Public(new IrReturn(G(F(R(_n)))));
    var type = IrType.Function(IrType.I32, IrType.F64);
    yield return new("a public function", new IrModule("Kept", [Own(body) with { IsPublic = true }, taken]));
    yield return new("a function with a default", new IrModule("Kept", [Own(body) with { Defaults = [F64(1)] }, taken]));
    yield return new("a function of a library", new IrModule("Kept", [Own(body), taken]) { Implementations = [("g", "Truncate")] });
    yield return new("a function value", new IrModule("Kept", [Own(body), Public(new IrReturn(Plus(G(F(R(_n))), new IrInvoke(IrType.I32, new IrFunctionRef(type, "g"), [R(_d)]))))]));
    yield return new("a call in a lambda", new IrModule("Kept", [Own(body), Public(new IrReturn(Plus(G(F(R(_n))), new IrInvoke(IrType.I32, new IrLambda(type, [], [_d], [], Block(new IrReturn(G(R(_d))))), [R(_d)]))))]));
    var global = new IrGlobal("start", IrType.I32, G(F64(0.5)));
    yield return new("a call of an initial value", new IrModule("Kept", [Own(body), taken]) { Globals = [global] });
    yield return new("a parameter only read as a double", new IrModule("Kept", [Function("g", false, IrType.F64, [_x], new IrReturn(Root(R(_x)))), Public(new IrReturn(Int(new IrCall("g", IrType.F64, [F(R(_n))]))))]));
    yield return new("a compared parameter that is also read as a double", new IrModule("Kept", [
      Own(new IrIf(Bin(IrBinaryOp.Less, R(_x), F64(5)), Block(new IrReturn(I(1))), null), new IrReturn(Int(Root(R(_x))))), taken]));
    yield return new("a parameter a reference leads to", new IrModule("Kept", [Own(new IrDeclare(L("r", IrType.F64) with { Mode = IrLocalMode.Ref }, new IrRef(R(_x))), body), taken]));
  }

  /// <summary>Test design 3: what others than the calls of the module reach stays as it is.</summary>
  [TestCaseSource(nameof(Kept))]
  public void AFunctionOthersReach_KeepsItsSignature(string _, IrModule module) => Assert.That(Signature(Lowered(module)), Does.StartWith(Double));

  /// <summary>Test design 3: a comparison alone makes a parameter, and a result, an integer where that costs no conversion.</summary>
  [Test]
  public void AComparedValue_IsAnIntegerWhereThatIsFree() {
    IrStmt[] tested = [new IrIf(Bin(IrBinaryOp.Less, R(_x), F64(5)), Block(new IrReturn(I(1))), null), new IrReturn(I(2))];
    Assert.That(Signature(Lowered(new("Free", [Own(tested), Public(new IrReturn(G(F(R(_n)))))]))), Is.EqualTo("i32:i32"));

    var given = Function("g", false, IrType.F64, [_n], new IrReturn(Plus(F(R(_n)), F64(1))));
    var call = new IrCall("g", IrType.F64, [R(_n)]);
    IrStmt compared = new IrIf(Bin(IrBinaryOp.Less, call, F64(5)), Block(new IrReturn(I(1))), null);
    Assert.That(Signature(Lowered(new("Free", [given, Public(compared, new IrReturn(I(2)))]))), Is.EqualTo("i32:i64"));
    Assert.That(Signature(Lowered(new("Free", [given, Public(compared, new IrReturn(Int(Root(call))))]))), Is.EqualTo("i32:f64"));
  }

  private static IEnumerable<TestCaseData> Ends() {
    var fails = new IrThrow(new IrNew(IrType.Object(IrExceptionClass.ArithmeticException), IrExceptionClass.Constructor(IrExceptionClass.ArithmeticException, 1), [new IrStrConst("no")]));
    yield return new("never returns", new IrModule("Ends", [Own(fails), Public(new IrExprStmt(G(F(R(_n)))), new IrReturn(I(1)))]));
    yield return new("never called by one that runs", new IrModule("Ends", [Own(new IrReturn(Int(R(_x)))), Function("h", false, IrType.I32, [_n], new IrReturn(Plus(G(F64(0.5)), new IrCall("h", IrType.I32, [R(_n)])))), Public(new IrReturn(R(_n)))]));
    yield return new("called behind the end", new IrModule("Ends", [Own(new IrReturn(Int(R(_x)))), Public(new IrIf(Bin(IrBinaryOp.Less, R(_n), I(3)), Block(new IrReturn(G(F(R(_n))))), Block(new IrReturn(I(4)))), new IrReturn(G(F64(0.5))))]));
    yield return new("gives nothing", new IrModule("Ends", [Function("g", false, IrType.Void, [_x], new IrIf(Bin(IrBinaryOp.Less, R(_x), F64(2)), Block(new IrReturn(null)), null), new IrIf(Bin(IrBinaryOp.Greater, R(_x), F64(6)), Block(fails), null)), Public(new IrExprStmt(new IrCall("g", IrType.Void, [F(R(_n))])), new IrReturn(I(1)))]));
    yield return new("grows for ever", new IrModule("Ends", [Own(new IrIf(Bin(IrBinaryOp.Greater, R(_x), F64(1000)), Block(new IrReturn(Int(R(_x)))), null), new IrReturn(G(Plus(R(_x), F64(7))))), Public(new IrReturn(G(F(R(_n)))))]));
  }

  /// <summary>Test design 4: a function that never ends, and one that never runs.</summary>
  [TestCaseSource(nameof(Ends))]
  public void TheEnds_KeepTheirValues(string _, IrModule module) => Lowered(module);

  /// <summary>Test design 3: without the calls, and switched off, every signature stays; a second run finds nothing to do.</summary>
  [Test]
  public void TheOptions_SwitchItOff() {
    var module = new IrModule("Off", [Own(new IrReturn(Int(R(_x)))), Public(new IrReturn(G(F(R(_n)))))]);
    Assert.That(FloatCounters.Run(module), Is.SameAs(module));
    Assert.That(FloatCounters.Run(module, TargetPassOptions.None, true), Is.SameAs(module));
    Assert.That(FloatCounters.Run(module, new() { Disabled = new HashSet<string> { "O0030" } }, true), Is.SameAs(module));
    var lowered = Lowered(module);
    Assert.That(Signature(lowered), Is.EqualTo("i32:i32"));
    Assert.That(FloatCounters.Run(lowered, calls: true), Is.SameAs(lowered));
  }

  /// <summary>A module of more than 2,000,000 expressions is lowered function by function, one of half as many is not.</summary>
  [TestCase(300, "i32:i32", Category = "Slow")]
  [TestCase(700, "f64:i32", Category = "Slow")]
  public void AModuleBeyondTheBudget_KeepsItsSignatures(int blocks, string signature) {
    var p = L("p", IrType.F64);
    // One block of 3,000 expressions, many times.
    var filling = Block([.. Enumerable.Repeat<IrStmt>(new IrAssign(_t, Plus(R(_t), I(1))), 1000)]);
    var large = Own([new IrDeclare(_t, I(0)), .. Enumerable.Repeat<IrStmt>(filling, blocks), new IrDeclare(p, F64(2)), new IrReturn(Plus(R(_t), Plus(Int(R(p)), Int(R(_x)))))]);
    var lowered = FloatCounters.Run(new("Large", [large, Public(new IrReturn(G(F(R(_n)))))]), calls: true);
    Assert.That(Signature(lowered), Is.EqualTo(signature));
    Assert.That(lowered.Functions[0].Locals.Single(local => local.Name == "p").Type, Is.EqualTo(IrType.I32));
  }

  /// <summary>Test design 6: modules of functions that call each other give what they gave.</summary>
  [TestCase(0, 25)]
  [TestCase(25, 100, Category = "Slow")]
  [TestCase(100, 200, Category = "Slow")]
  public void DrawnModules_KeepTheirValues(int first, int end) {
    var changed = 0;
    for (var round = first; round < end; ++round) {
      var module = new FloatCountersTests.Drawn(new Random(round), calls: true).Module();
      var lowered = Lowered(module);
      if (lowered.Functions.Zip(module.Functions).Any(pair => !pair.First.Parameters.SequenceEqual(pair.Second.Parameters) || pair.First.ReturnType != pair.Second.ReturnType))
        ++changed;
    }

    Assert.That(changed, Is.GreaterThan((end - first) / 5), "too few signatures change");
  }

}
