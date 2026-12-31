using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Cli;
using Polypiler.Core.Backends.Jvm;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Jvm.JvmTestRunner;

namespace Polypiler.Tests.Backends.Jvm;

/// <summary>
/// Statements inside an expression on the JVM (#2953): legalization makes them the call of a lambda where they
/// stand, and the emitter writes such a call in place, without a closure, while the operands before it wait.
/// The expected values follow from the evaluation order, left to right and each operand once.
/// </summary>
[TestFixture]
public sealed class JvmInPlaceTests {

  private static readonly IrLocal _x = L("x", IrType.I32);
  private static readonly IrLocal _s = L("s", IrType.I32);
  private static readonly IrLocal _i = L("i", IrType.I32);

  private static IrExpr Add(IrExpr left, IrExpr right) => Bin(IrBinaryOp.Add, left, right);

  private static IrExpr Times(IrExpr left, int right) => Bin(IrBinaryOp.Multiply, left, I(right));

  /// <summary>The call of a lambda without parameters where it is made.</summary>
  private static IrInvoke Here(IrType type, IrLocal[] locals, params IrStmt[] body) => new(type, IrLambda.Of([], type, locals, Block(body)), []);

  /// <summary>Counts <c>x</c> down to 0 and gives the sum of 1 to <c>x</c>.</summary>
  private static IrInvoke Summed() => Here(IrType.I32, [_s],
    new IrDeclare(_s, I(0)),
    new IrWhile(Bin(IrBinaryOp.Greater, R(_x), I(0)), Block(new IrAssign(_s, Add(R(_s), R(_x))), new IrAssign(_x, Add(R(_x), I(-1))))),
    new IrReturn(R(_s)));

  private static IrStmt Fails(string message) => new IrThrow(new IrNew(IrType.Object(IrExceptionClass.InvalidOperationException), IrExceptionClass.Constructor(IrExceptionClass.InvalidOperationException, 1), [new IrStrConst(message)]));

  private static IrFunction Of(string name, params IrStmt[] body) => Function(name, IrType.I32, [_x], body);

  private static string[] Printed(IrModule module, string profile, IEnumerable<string> calls) {
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var target = JvmProfile.Parse(profile);
    Assert.That(JvmEmitter.Check(module, target), Is.Empty);
    return RunHarness(JvmEmitter.Emit(module, target), $$"""
      public class Harness {
        interface Body { Object run(); }
        static void print(Body body) {
          try { System.out.println(body.run()); } catch (RuntimeException thrown) { System.out.println(thrown.getMessage()); }
        }
        public static void main(String[] args) {
          {{string.Join("\n    ", calls.Select(call => $"print(() -> {module.Name}.{call});"))}}
        }
      }
      """).Split('\n');
  }

  private static string[] Closures(IrModule module)
    => [.. JvmEmitter.Emit(module, JvmProfile.Default, new JvmEmitOptions { PackageFormat = JvmPackageFormat.Class }).Select(file => file.Path).Where(path => path.Contains("$Lam") || path.Contains("$Cell"))];

  /// <summary>The bodies legalization or a frontend makes, with what waits before them, all in one module.</summary>
  [TestCase("jvm/8")]
  [TestCase("jvm/17")]
  [TestCase("jvm/21")]
  public void ABodyInPlace_RunsWhereItStands_WhileTheOperandsWait(string profile) {
    var text = L("text", IrType.String);
    var numbers = L("numbers", IrType.Array(IrType.I32));
    var caught = L("caught", IrType.Object(IrExceptionClass.Exception));
    var overflow = new IrIf(Bin(IrBinaryOp.Greater, R(_x), I(5)), Block(Fails("over")), null);
    var set = Here(IrType.I32, [], new IrAssign(_x, I(7)), new IrReturn(R(_x)));
    var attempted = Here(IrType.I32, [_s, caught],
      new IrDeclare(_s, I(0)),
      new IrTry(Block(overflow, new IrAssign(_s, I(1))), [new IrCatch(IrExceptionClass.Exception, caught, null, Block(new IrAssign(_s, I(2))))], Block(new IrAssign(_x, I(3)))),
      new IrReturn(R(_s)));
    var cleaned = Here(IrType.I32, [],
      new IrTry(Block(overflow), [], Block(new IrAssign(_x, Add(R(_x), I(1))))),
      new IrReturn(R(_x)));
    var nested = Here(IrType.I32, [_i], new IrDeclare(_i, Add(Times(R(_x), 10), Summed())), new IrReturn(Add(R(_i), R(_x))));
    var positive = Here(IrType.Bool, [], new IrAssign(_x, Add(R(_x), I(1))), new IrReturn(Bin(IrBinaryOp.Greater, R(_x), I(0))));
    var module = new IrModule("InPlace", [
      Of("Before", new IrReturn(Add(Times(R(_x), 100), Add(set, R(_x))))),
      Of("Alone", new IrReturn(Summed())),
      Of("Loop", new IrReturn(Add(Times(R(_x), 100), Summed()))),
      Function("Wide", IrType.F64, [_x], new IrReturn(Bin(IrBinaryOp.Add, F64(0.5), Bin(IrBinaryOp.Multiply, F64(2), new IrConvert(IrType.F64, Summed(), IrConversion.Wrap))))),
      Function("Long", IrType.I64, [_x], new IrReturn(Bin(IrBinaryOp.Add, I64(1L << 40), Bin(IrBinaryOp.Multiply, I64(3), new IrConvert(IrType.I64, Summed(), IrConversion.Wrap))))),
      Function("Text", IrType.String, [_x], new IrDeclare(text, new IrStrConst("a")),
        new IrReturn(new IrIntrinsic(IrIntrinsicOp.StrConcat, IrType.String, [R(text), Here(IrType.String, [], new IrWhile(Bin(IrBinaryOp.Greater, R(_x), I(0)), Block(new IrAssign(text, new IrStrConst("b")), new IrAssign(_x, I(0)))), new IrReturn(R(text)))]))),
      Of("Stored", new IrDeclare(numbers, new IrNewArray(IrType.Array(IrType.I32), I(2))),
        new IrStore(R(numbers), I(1), Summed()), new IrReturn(Add(new IrArrayLoad(R(numbers), I(1)), new IrArrayLoad(R(numbers), I(0))))),
      Of("Try", new IrReturn(Add(Times(R(_x), 100), Add(Times(attempted, 10), R(_x))))),
      Of("Finally", new IrReturn(Add(Times(R(_x), 100), cleaned))),
      Of("Nested", new IrReturn(Add(Times(R(_x), 1000), nested))),
      Of("And", new IrReturn(new IrConditional(Bin(IrBinaryOp.LogicalAnd, Bin(IrBinaryOp.Greater, R(_x), I(2)), positive), R(_x), Times(R(_x), -1)))),
      Of("Or", new IrReturn(new IrConditional(Bin(IrBinaryOp.LogicalOr, Bin(IrBinaryOp.Greater, R(_x), I(2)), positive), R(_x), Times(R(_x), -1)))),
      Of("Choice", new IrReturn(Add(Times(R(_x), 100), new IrConditional(Bin(IrBinaryOp.Greater, R(_x), I(2)), Summed(), set)))),
      Of("Empty", new IrReturn(Add(Times(R(_x), 10), Here(IrType.I32, [], new IrReturn(R(_x)))))),
      Of("Throws", new IrReturn(Add(Times(R(_x), 10), Here(IrType.I32, [], new IrBlock([Fails("always")]), new IrReturn(R(_x)))))),
      Of("LoopThrows", new IrReturn(Add(Times(R(_x), 10), Here(IrType.I32, [], new IrTry(Block(Fails("always")), [], Block(new IrAssign(_x, I(1)))), new IrReturn(R(_x)))))),
      Of("NoResult", new IrExprStmt(Here(IrType.Void, [], new IrAssign(_x, Add(R(_x), I(1))))), new IrExprStmt(Here(IrType.Void, [], new IrAssign(_x, Times(R(_x), 2)), new IrReturn(null))), new IrReturn(R(_x))),
      Of("Quiet", new IrReturn(Add(Times(R(_x), 10), Here(IrType.I32, [],
        new IrExprStmt(Here(IrType.Void, [], new IrWhile(Bin(IrBinaryOp.Greater, R(_x), I(1)), Block(new IrAssign(_x, Add(R(_x), I(-1))))))),
        new IrExprStmt(Here(IrType.Void, [])),
        new IrReturn(R(_x)))))),
      Of("Do", new IrDeclare(_s, I(0)), new IrDoWhile(Block(new IrAssign(_s, Add(R(_s), I(1)))), Bin(IrBinaryOp.Greater, Here(IrType.I32, [], new IrAssign(_x, Add(R(_x), I(-1))), new IrReturn(R(_x))), I(0))), new IrReturn(R(_s)))
    ]);

    (string Call, string Expected)[] cases = [
      ("Before(3)", "314"), ("Alone(4)", "10"), ("Loop(4)", "410"), ("Loop(0)", "0"), ("Wide(4)", "20.5"), ("Long(4)", "1099511627806"),
      ("Text(1)", "ab"), ("Text(0)", "aa"), ("Stored(4)", "10"),
      ("Try(4)", "413"), ("Try(6)", "623"), ("Finally(4)", "405"), ("Finally(6)", "over"),
      ("Nested(3)", "3036"), ("And(4)", "5"), ("And(1)", "-1"), ("Or(4)", "4"), ("Or(1)", "2"), ("Or(-1)", "0"),
      ("Choice(3)", "306"), ("Choice(1)", "107"), ("Empty(3)", "33"), ("Throws(3)", "always"), ("LoopThrows(3)", "always"), ("NoResult(3)", "8"), ("Quiet(3)", "31"), ("Do(3)", "3")
    ];
    Assert.That(Printed(module, profile, cases.Select(item => item.Call)), Is.EqualTo(cases.Select(item => item.Expected)));
    Assert.That(Closures(module), Is.Empty, "no closure and no cell for what runs in place");
  }

  /// <summary>What a real closure captures keeps its cell, in place or not, and the closure sees the write in place; a body in place inside a closure writes that closure's cell.</summary>
  [TestCase("jvm/8")]
  [TestCase("jvm/21")]
  public void ACapturedVariable_IsSharedWithTheClosure(string profile) {
    var read = L("read", IrType.Function(IrType.I32));
    var own = L("own", IrType.I32);
    var inner = L("inner", IrType.Function(IrType.I32));
    var module = new IrModule("Shared", [
      Of("Seen", new IrDeclare(read, IrLambda.Of([], IrType.I32, [], Block(new IrReturn(R(_x))))),
        new IrReturn(Add(Times(R(_x), 100), Add(Here(IrType.I32, [], new IrAssign(_x, I(7)), new IrReturn(I(0))), new IrInvoke(IrType.I32, R(read), []))))),
      Of("Inside", new IrDeclare(read, IrLambda.Of([], IrType.I32, [], Block(new IrReturn(Add(Times(R(_x), 100), Summed()))))),
        new IrReturn(Add(new IrInvoke(IrType.I32, R(read), []), R(_x)))),
      Of("Own", new IrReturn(Add(Times(R(_x), 100), Here(IrType.I32, [own, inner], new IrDeclare(own, R(_x)),
        new IrDeclare(inner, IrLambda.Of([], IrType.I32, [], Block(new IrAssign(own, Add(R(own), I(1))), new IrReturn(R(own))))),
        new IrReturn(Add(new IrInvoke(IrType.I32, R(inner), []), R(own)))))))
    ]);
    Assert.That(Printed(module, profile, ["Seen(3)", "Inside(4)", "Own(3)"]), Is.EqualTo(new[] { "307", "410", "308" }));
  }

  /// <summary>The call of a lambda that is not one body with one end stays a closure's: a parameter, a return before the end or none at the end.</summary>
  [TestCase("jvm/8")]
  [TestCase("jvm/21")]
  public void AnyOtherLambdaCalledWhereItIsMade_StaysAClosure(string profile) {
    var by = L("by", IrType.I32);
    var big = Bin(IrBinaryOp.Greater, R(_x), I(2));
    IrFunction[] functions = [
      Of("Parameter", new IrReturn(new IrInvoke(IrType.I32, IrLambda.Of([by], IrType.I32, [], Block(new IrReturn(Add(R(_x), R(by))))), [I(1)]))),
      Of("Early", new IrReturn(Add(R(_x), Here(IrType.I32, [], new IrIf(big, Block(new IrReturn(I(10))), null), new IrReturn(I(20)))))),
      Of("Branches", new IrReturn(Add(R(_x), Here(IrType.I32, [], new IrIf(big, Block(new IrReturn(I(10))), Block(new IrReturn(I(20)))))))),
      Of("Leaves", new IrExprStmt(Here(IrType.Void, [], new IrIf(big, Block(new IrReturn(null)), null), new IrAssign(_x, I(9)))), new IrReturn(R(_x)))
    ];
    Assert.That(Printed(new IrModule("Kept", functions), profile, ["Parameter(5)", "Early(3)", "Early(1)", "Branches(3)", "Branches(1)", "Leaves(3)", "Leaves(1)"]),
      Is.EqualTo(new[] { "6", "13", "21", "13", "21", "3", "9" }));
    foreach (var function in functions)
      Assert.That(Closures(new IrModule("Kept", [function])).Count(path => path.Contains("$Lam")), Is.EqualTo(1), function.Name);
  }

  /// <summary>No lambda may await, so an await in a statement inside an expression is refused as before; one that runs first, and a statement without an await beside it, are written.</summary>
  [Test]
  public void AnAwaitInAStatementInsideAnExpression_StaysRefused() {
    var got = new IrAwait(new IrAsync(IrAsyncOp.FromResult, IrType.Async(IrType.I32), [Add(R(_x), I(1))]));
    IrBlockValue Value(IrExpr value) => new(Block(new IrAssign(_x, value)), R(_x));
    IrModule Legalized(IrExpr result) => JvmEmitter.Legalize(new IrModule("Later", [Function("Run", IrType.Async(IrType.I32), [_x], new IrReturn(result))]), () => PrecomputedImplementations.Module);
    var refused = IrBlockValues.Refusals(Legalized(new IrConditional(new IrBinary(IrBinaryOp.Equal, R(_x), I(0)), Value(got), I(1))), "jvm");
    Assert.That(refused.Select(refusal => refusal.Code), Is.EqualTo(new[] { "PLY0102" }));
    Assert.That(Printed(Legalized(Add(Value(got), Times(R(_x), 10))), "jvm/21", ["Run(4).join()"]), Is.EqualTo(new[] { "55" }));
    // After an operand, a temporary holds the operand and the statement runs in front (#4303).
    Assert.That(Printed(Legalized(Add(Times(R(_x), 10), Value(got))), "jvm/21", ["Run(4).join()"]), Is.EqualTo(new[] { "45" }));
    Assert.That(Printed(Legalized(Add(Times(got, 10), Value(I(3)))), "jvm/21", ["Run(4).join()"]), Is.EqualTo(new[] { "53" }));
  }

  /// <summary>The object under construction waits too: the verifier lets nobody store it before the chained constructor ran, nor loses it in a handler.</summary>
  [TestCase("jvm/8")]
  [TestCase("jvm/21")]
  public void ArgumentsOfAChainedConstructor_RunInPlace(string profile) {
    var imported = CSharpFrontend.Import("Chain.cs", """
      public class Shape { public int Size; public Shape(int size, int scale) { this.Size = size * 100 + scale; } }
      public sealed class Box : Shape { public Box(int size) : base(size, size) { } }
      public static class Chain { public static int Run(int size) => new Box(size).Size; }
      """);
    Assert.That(imported.Diagnostics, Is.Empty);
    var module = imported.Module!;
    var box = module.Functions.Single(function => function.Parameters.Any(parameter => parameter.Type.ClassType?.Name == "Box"));
    var size = box.Parameters[1];
    IrExpr[] bodies = [
      Here(IrType.I32, [_s], new IrDeclare(_s, I(0)), new IrWhile(Bin(IrBinaryOp.Greater, R(size), I(0)), Block(new IrAssign(_s, Add(R(_s), R(size))), new IrAssign(size, Add(R(size), I(-1))))), new IrReturn(R(_s))),
      Here(IrType.I32, [_s], new IrDeclare(_s, I(0)), new IrTry(Block(new IrAssign(_s, Bin(IrBinaryOp.Divide, I(8), R(size)))), [new IrCatch(IrExceptionClass.Exception, null, null, Block(new IrAssign(_s, I(9))))], null), new IrReturn(R(_s)))
    ];
    string[][] expected = [["410", "0"], ["402", "9"]];
    for (var index = 0; index < bodies.Length; ++index) {
      var chained = (IrCall)((IrExprStmt)box.Body.Statements[0]).Expression;
      var call = chained with { Arguments = [chained.Arguments[0], chained.Arguments[1], bodies[index]] };
      var written = box with { Body = box.Body with { Statements = [new IrExprStmt(call), .. box.Body.Statements.Skip(1)] } };
      Assert.That(Printed(module with { Functions = [.. module.Functions.Select(function => function == box ? written : function)] }, profile, ["Run(4)", "Run(0)"]), Is.EqualTo(expected[index]));
    }
  }

  /// <summary>A resource used in place is released, whether its body ends or throws, while an operand waits.</summary>
  [TestCase("jvm/8")]
  [TestCase("jvm/21")]
  public void AUsing_InPlace_ReleasesItsResource(string profile) {
    var imported = CSharpFrontend.Import("Used.cs", """
      using System;
      public sealed class Door : IDisposable { public static int Closed; public void Dispose() { Closed = Closed + 1; } }
      public static class Used {
        public static int Run(int x) { int r = 0; using (var door = new Door()) { if (x > 5) throw new InvalidOperationException("over"); r = x; } return r; }
        public static int Closed() => Door.Closed;
      }
      """);
    Assert.That(imported.Diagnostics, Is.Empty);
    var module = imported.Module!;
    var run = module.Functions.Single(function => function.Name == "Run");
    Assert.That(run.Body.Statements.Any(statement => statement is IrUsing || (statement is IrBlock block && block.Statements.Any(inner => inner is IrUsing))), Is.True);
    var written = run with { Locals = [], Body = Block(new IrReturn(Add(Times(R(run.Parameters[0]), 100), Here(IrType.I32, [.. run.Locals], [.. run.Body.Statements])))) };
    Assert.That(Printed(module with { Functions = [.. module.Functions.Select(function => function == run ? written : function)] }, profile, ["Run(4)", "Closed()", "Run(6)", "Closed()"]),
      Is.EqualTo(new[] { "404", "1", "over", "2" }));
  }

  /// <summary>JavaScript that assigns inside its expressions, as node computes it, through the legalization the command runs.</summary>
  [TestCase("jvm/8")]
  [TestCase("jvm/21")]
  public void JavaScript_ThatAssignsInsideAnExpression_ComputesWhatNodeComputes(string profile) {
    var imported = JavaScriptFrontend.Import("bv.mjs", """
      export function drain(n) { let i = 0; let k = 0; while ((k = i * 2) < n) { i = i + 1; } return i * 100 + k; }
      export function inCall(a) { let x = 1; return Math.max(x, (x = a, x + 1)) * 10 + x; }
      export function order(a) { let i = a; const r = i * 100 + i++ * 10 + i; return r; }
      export function steps(n) { let t = 0; let c = 0; for (let i = 0; (c = i * 2) < n; i++) t += c; return t * 100 + c; }
      export function* each(n) { let i = n; let k = 0; while ((k = i--) > 0) yield i * 10 + k; }
      export function total(n) { let t = 0; for (const v of each(n)) t += v; return t; }
      """);
    Assert.That(imported.Diagnostics, Is.Empty);
    Assert.That(imported.Module!.Functions.Any(IrBlockValues.Holds), Is.True);
    var module = JvmEmitter.Legalize(imported.Module!, () => PrecomputedImplementations.Module, JvmProfile.Parse(profile));
    Assert.That(IrBlockValues.Refusals(module, "jvm"), Is.Empty);
    Assert.That(Printed(module, profile, ["drain(7)", "drain(0)", "inCall(0)", "inCall(5)", "order(3)", "steps(7)", "total(3)"]),
      Is.EqualTo(new[] { "408.0", "0.0", "10.0", "65.0", "334.0", "1208.0", "36.0" }));
    Assert.That(Closures(module), Is.Empty);
  }

}
