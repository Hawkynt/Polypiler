using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.Go;
using Polypiler.Core.IR;
using Polypiler.Core.Optimize;
using Polypiler.Core.Optimize.Target;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Acceptance.Infra;

namespace Polypiler.Tests.Acceptance.Go;

/// <summary>
/// Conversions of a float that a test proves to be exact (#3152), run by go: what Go makes of a number outside an
/// <c>int32</c> is up to the processor, so only a run tells whether the test catches it.
/// </summary>
[TestFixture, Layer("go")]
[Category("EndToEnd")]
public sealed class GoExactIndexTests {

  /// <summary>200 functions of tests, reads, writes and loops drawn at random (seed 3152), on every kind of number an index may be, against the interpreter.</summary>
  [Test]
  [RequiresToolchain("go")]
  public void RandomTestsAndReads_AgreeWithTheInterpreter() {
    var random = new Random(3152);
    IrLocal a = new("a", IrType.Array(IrType.I32)), x = new("x", IrType.F64), y = new("y", IrType.F64), n = new("n", IrType.I32), s = new("s", IrType.I32), t = new("t", IrType.F64), w = new("w", IrType.I64);
    double[] numbers = [double.NaN, -1, -0.5, -0.0, 0, 0.5, 3, 4, int.MinValue, int.MaxValue, 2147483648, 4294967297, -4294967295, 9007199254740993, 1e300, double.PositiveInfinity, double.NegativeInfinity];
    static IrConst Number(double value) => new(IrType.F64, BitConverter.DoubleToInt64Bits(value));
    static IrConst Int(long value) => new(IrType.I32, value);
    static IrLocalRef Of(IrLocal local) => new(local);
    static IrBinary Bin(IrBinaryOp op, IrExpr left, IrExpr right) => new(op, left, right);
    static IrBlock Block(params IrStmt[] statements) => new(statements);
    T Any<T>(params T[] of) => of[random.Next(of.Length)];
    IrExpr Clamp(IrExpr value) => new IrConvert(IrType.I32, value, IrConversion.Saturate);
    IrExpr Read(IrExpr index) => new IrArrayLoad(Of(a), new IrConvert(IrType.I32, index, Any(IrConversion.Saturate, IrConversion.Trap)));
    IrExpr Test(IrExpr index) => Bin(IrBinaryOp.LogicalAnd,
      Bin(IrBinaryOp.Greater, new IrConvert(IrType.U32, new IrArrayLength(Of(a))), new IrConvert(IrType.U32, Clamp(index))),
      Bin(IrBinaryOp.Equal, new IrConvert(IrType.F64, Clamp(index)), index));
    // The index computed in the test, and an integer O0030 compares as one.
    IrExpr Bound(IrLocal local, IrExpr value) => Bin(IrBinaryOp.LogicalAnd,
      Bin(IrBinaryOp.Greater, new IrConvert(IrType.U32, new IrArrayLength(Of(a))), new IrConvert(IrType.U32, Clamp(new IrBind(local, value)))),
      Bin(IrBinaryOp.Equal, new IrConvert(IrType.F64, Clamp(Of(local))), Of(local)));
    IrExpr Whole(IrExpr number, IrExpr whole) => Bin(IrBinaryOp.LogicalAnd,
      Bin(IrBinaryOp.Greater, new IrConvert(IrType.U32, new IrArrayLength(Of(a))), new IrConvert(IrType.U32, Clamp(number))),
      Bin(IrBinaryOp.Equal, new IrConvert(IrType.I64, Clamp(number)), whole));
    IrStmt Mix(IrExpr value) => new IrAssign(s, Bin(IrBinaryOp.Add, Bin(IrBinaryOp.Multiply, Of(s), Int(3)), value));
    IrExpr Index() => random.Next(5) switch {
      0 or 1 => Of(x),
      2 => Of(y),
      3 => Bin(IrBinaryOp.Add, Of(x), Bin(IrBinaryOp.Multiply, Number(0.5), new IrConvert(IrType.F64, Of(n)))),
      _ => Bin(IrBinaryOp.Subtract, Of(x), Of(y))
    };
    IrStmt Write() => random.Next(3) switch {
      0 => new IrAssign(n, Bin(IrBinaryOp.Add, Of(n), Int(1))),
      1 => new IrAssign(x, Number(Any(numbers))),
      _ => new IrAssign(Any(x, y), Bin(IrBinaryOp.Add, Of(x), Number(Any(0.5, 1, -1))))
    };
    IrStmt Offset(int by) {
      var number = Bin(IrBinaryOp.Add, new IrConvert(IrType.F64, Of(n)), Number(by));
      return new IrIf(Whole(number, Bin(IrBinaryOp.Add, new IrConvert(IrType.I64, Of(n)), new IrConst(IrType.I64, by))), Block(Mix(Read(number)), Write(), Mix(Read(number))), null);
    }

    // Mostly a read behind its test; sometimes a write between them, another test inside, or the read in a loop.
    IrStmt Statement(int depth) {
      var index = Index();
      var read = Mix(Read(index));
      return random.Next(depth > 0 ? 12 : 8) switch {
        0 => Write(),
        1 => new IrIf(Test(index), Block(read, Write()), Block(Mix(Int(1)))),
        2 => Mix(new IrConditional(Test(index), Read(index), Int(0))),
        3 => new IrIf(Test(index), Block(new IrStore(Of(a), Clamp(index), Of(s)), read), null),
        4 => new IrIf(Test(index), Block(new IrAssign(x, new IrConvert(IrType.F64, Read(index)))), null),
        5 => new IrIf(Bound(t, index), Block(Mix(Read(Of(t))), Write(), Mix(Read(Of(t)))), null),
        6 => Offset(Any(-1, 0, 2, int.MinValue)),
        7 => new IrIf(Whole(new IrConvert(IrType.F64, Of(w)), Of(w)), Block(Mix(Read(new IrConvert(IrType.F64, Of(w))))), null),
        8 => new IrIf(Test(index), Block(Statement(depth - 1), new IrIf(Test(index), Block(read), null)), null),
        9 => new IrIf(Test(index), Block(new IrIf(Bin(IrBinaryOp.Less, Of(n), Int(3)), Block(Write()), null), read), null),
        10 => new IrIf(Test(index), Block(new IrWhile(Bin(IrBinaryOp.Less, Of(n), Int(4)), Block(Mix(new IrConditional(Test(index), Read(index), Int(2))), Statement(0), new IrAssign(n, Bin(IrBinaryOp.Add, Of(n), Int(1)))))), null),
        _ => new IrIf(Bin(IrBinaryOp.LogicalAnd, Test(index), Bin(IrBinaryOp.Less, Read(index), Int(50))), Block(read), null)
      };
    }

    var module = new IrModule("Exact", [.. Enumerable.Range(0, 200).Select(number => new IrFunction($"R{number}", true, IrType.I32, [a, x, y, n], [s, t, w],
      new IrBlock([new IrDeclare(s, Int(number)), new IrDeclare(t, null), new IrDeclare(w, new IrConst(IrType.I64, Any(0, 2, -1, 4, 4294967297, long.MinValue))), .. Enumerable.Range(0, 4).Select(_ => Statement(2)), new IrReturn(Of(s))])))]);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var calls = module.Functions.SelectMany(function => numbers.Select((number, index) => new PrototypeCall(function.Name, [new[] { 7, 11, 13, 17 }, number, index % 3 * 1.0, index % 2]))).ToList();
    // Written as it stands: the passes of the optimizer would take the tests apart.
    var files = GoEmitter.Emit(module, GoProfile.Default, FloatMode.Accurate, null, TargetPassOptions.Default).Files;
    var text = string.Concat(files.Select(file => file.Content));
    Assert.That(text, Does.Contain("a[int32(x)]").And.Contain("plyFloatToInt32Sat("), "reads behind their test, and behind a write as well");
    var outcomes = GoDriver.Outcomes(files, GoEmitter.FunctionNames(module), calls);
    var expected = calls.Select(call => GoDifferentialTests.Interpreted(module, call)).ToList();
    Assert.That(calls.Select((call, index) => (Call: call.ToString(), Go: outcomes[index], Expected: expected[index])).Where(row => row.Go != row.Expected).Take(20), Is.Empty);
    Assert.That(expected.Distinct().Count(), Is.GreaterThan(500), "not one trap for all");
  }

}
