using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.Jvm;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Jvm.JvmTestRunner;

namespace Polypiler.Tests.Backends.Jvm;

/// <summary>
/// The length of a new array is tested only where it may be negative (#3529). The oracles are the verifier of java and
/// the trap the IR defines; the shape of the code is the one the Java Virtual Machine Specification names.
/// </summary>
[TestFixture]
public sealed class JvmArrayLengthTests {

  private static readonly IrType _numbers = IrType.Array(IrType.I32);
  private static readonly IrLocal _n = L("n", IrType.I32);
  private static readonly IrLocal _a = L("a", _numbers);
  private static readonly IrLocal _k = L("k", IrType.I32);

  private static IrNewArray New(IrExpr length) => new(_numbers, length);

  private static IrConvert To(IrType type, IrExpr value) => new(type, value, IrConversion.Wrap);

  private static string[] Code(params IrFunction[] functions) {
    var listed = JvmMethodLengths.Instructions(new("Lengths", functions));
    return [.. functions.Select(function => string.Join(' ', listed.Single(method => method.Key.StartsWith(function.Name + "(", StringComparison.Ordinal)).Value))];
  }

  /// <summary>What functions of an <c>int</c>, named <c>F0</c> and so on, return for each number.</summary>
  private static string[] Run(IrModule module, int count, params int[] values) => RunHarness(JvmEmitter.Emit(module), $$"""
    public class Harness {
      public static void main(String[] args) throws Exception {
        for (int f = 0; f < {{count}}; f++)
          for (int value : new int[] { {{string.Join(", ", values)}} })
            System.out.println(Lengths.class.getMethod("F" + f, int.class).invoke(null, value));
      }
    }
    """).Split('\n', StringSplitOptions.TrimEntries);

  /// <summary>Test design 1: a constant length is the operand of the allocation.</summary>
  [Test]
  public void AConstantLength_IsAllocatedAtOnce()
    => Assert.That(Code(Function("F0", _numbers, [], new IrReturn(New(I(16))))), Is.EqualTo(new[] { "bipush newarray areturn" }));

  /// <summary>Test design 2: neither is any other length whose bound says that it is not negative.</summary>
  [Test]
  public void ALengthThatCannotBeNegative_IsNotTested() {
    var small = L("small", IrType.U8);
    var code = Code(
      Function("F0", _numbers, [_a], new IrReturn(New(new IrArrayLength(R(_a))))),
      Function("F1", _numbers, [small], new IrReturn(New(To(IrType.I32, R(small))))),
      Function("F2", _numbers, [_n], new IrReturn(New(Bin(IrBinaryOp.And, R(_n), I(255))))),
      Function("F3", _numbers, [_n], new IrDeclare(_k, I(4)), new IrIf(Bin(IrBinaryOp.Equal, R(_n), I(0)), Block(new IrAssign(_k, I(8))), null), new IrReturn(New(R(_k)))));
    Assert.That(code[0], Is.EqualTo("aload_0 arraylength newarray areturn"));
    Assert.That(code, Has.All.Not.Contains("athrow").And.All.Not.Contains("ifge"));
  }

  /// <summary>Test design 3: a length that may be negative has one test and no variable.</summary>
  [Test]
  public void ALengthThatMayBeNegative_IsTestedOnTheStack() {
    const string Test = " dup ifge new dup ldc invokespecial athrow newarray areturn";
    var m = L("m", IrType.I32);
    Assert.That(Code(
      Function("F0", _numbers, [_n], new IrReturn(New(R(_n)))),
      Function("F1", _numbers, [_n, m], new IrReturn(New(Bin(IrBinaryOp.Subtract, R(_n), R(m))))),
      Function("F2", _numbers, [_a], new IrReturn(New(Bin(IrBinaryOp.Add, new IrArrayLength(R(_a)), I(1)))))
    ), Is.EqualTo(new[] { "iload_0" + Test, "iload_0 iload_1 isub" + Test, "aload_0 arraylength iconst_1 iadd" + Test }));
  }

  /// <summary>Test design 4 and 5: a negative length traps, a constant one too, behind the effects of its evaluation.</summary>
  [Test]
  public void ANegativeLength_Traps() {
    var trace = new IrGlobal("trace", IrType.I32, I(0));
    IrFunction Of(string name, IrExpr length) => Function(name, IrType.I32, [_n],
      new IrGlobalAssign(trace, I(0)),
      new IrTry(Block(new IrReturn(Bin(IrBinaryOp.Add, new IrArrayLength(New(length)), Bin(IrBinaryOp.Multiply, new IrGlobalRef(trace), I(10))))),
        [new IrCatch(IrExceptionClass.OverflowException, null, null, Block(new IrReturn(Bin(IrBinaryOp.Subtract, I(-1), Bin(IrBinaryOp.Multiply, new IrGlobalRef(trace), I(10))))))], null),
      new IrReturn(I(0)));
    var module = new IrModule("Lengths", [
      Of("F0", R(_n)), Of("F1", I(-1)), Of("F2", I(0)), Of("F3", I(1)), Of("F4", new IrCall("Counted", IrType.I32, [R(_n)])),
      Function("Counted", false, IrType.I32, [_n], new IrGlobalAssign(trace, Bin(IrBinaryOp.Add, new IrGlobalRef(trace), I(1))), new IrReturn(R(_n)))
    ]) { Globals = [trace] };
    Assert.That(Run(module, 5, int.MinValue, -1, 0, 1), Is.EqualTo(new[] { "-1", "-1", "0", "1", "-1", "-1", "-1", "-1", "0", "0", "0", "0", "1", "1", "1", "1", "-11", "-11", "10", "11" }));
  }

  /// <summary>Test design 6: the elements of every kind have their default values, whether the length is tested or not.</summary>
  [Test]
  public void TheElements_HaveTheirDefaultValues() {
    IrType[] elements = [IrType.I8, IrType.U16, IrType.I32, IrType.U64, IrType.F32, IrType.F64, IrType.Bool];
    var point = new IrStructType("Point");
    point.Define([new IrField("X", IrType.I32, false)]);
    var bodies = new List<IrFunction>();
    foreach (var element in elements)
      foreach (var length in new IrExpr[] { I(3), R(_n) }) {
        var made = L("made", IrType.Array(element));
        IrExpr last = new IrArrayLoad(R(made), Bin(IrBinaryOp.Subtract, new IrArrayLength(R(made)), I(1)));
        IrExpr isZero = element == IrType.Bool ? new IrUnary(IrUnaryOp.LogicalNot, last)
          : element.IsInteger ? Bin(IrBinaryOp.Equal, To(IrType.I64, last), I64(0)) : Bin(IrBinaryOp.Equal, last, new IrConst(element, 0));
        bodies.Add(Function("F" + bodies.Count, IrType.I32, [_n], new IrDeclare(made, new IrNewArray(made.Type, length)), new IrReturn(new IrConditional(isZero, new IrArrayLength(R(made)), I(-1)))));
      }

    foreach (var length in new IrExpr[] { I(3), R(_n) }) {
      var numbers = L("made", IrType.Array(IrType.BigInt));
      bodies.Add(Function("F" + bodies.Count, IrType.I32, [_n], new IrDeclare(numbers, new IrNewArray(numbers.Type, length)), new IrReturn(new IrConditional(Bin(IrBinaryOp.Equal, new IrArrayLoad(R(numbers), I(2)), new IrBigConst(0)), new IrArrayLength(R(numbers)), I(-1)))));
      var points = L("made", IrType.Array(IrType.Struct(point)));
      bodies.Add(Function("F" + bodies.Count, IrType.I32, [_n], new IrDeclare(points, new IrNewArray(points.Type, length)), new IrReturn(Bin(IrBinaryOp.Add, new IrFieldLoad(new IrArrayLoad(R(points), I(2)), point.Fields[0]), new IrArrayLength(R(points))))));
      var view = L("view", IrType.Span(IrType.I32));
      bodies.Add(Function("F" + bodies.Count, IrType.I32, [_n], new IrDeclare(view, new IrIntrinsic(IrIntrinsicOp.StackAlloc, view.Type, [length])),
        new IrReturn(Bin(IrBinaryOp.Add, new IrArrayLoad(R(view), I(2)), new IrIntrinsic(IrIntrinsicOp.ViewLength, IrType.I32, [R(view)])))));
    }

    Assert.That(Run(new("Lengths", bodies) { Types = [point] }, bodies.Count, 3), Is.All.EqualTo("3"));
  }

  /// <summary>Test design 3 and 6: a <c>stackalloc</c> tests its length by the same rule and traps where that is negative.</summary>
  [Test]
  public void AStackAlloc_IsTestedWhereItMayBeNegative() {
    var view = L("view", IrType.Span(IrType.I32));
    IrFunction Of(string name, IrExpr length) => Function(name, IrType.I32, [_n],
      new IrTry(Block(new IrDeclare(view, new IrIntrinsic(IrIntrinsicOp.StackAlloc, view.Type, [length])), new IrReturn(new IrIntrinsic(IrIntrinsicOp.ViewLength, IrType.I32, [R(view)]))),
        [new IrCatch(IrExceptionClass.OverflowException, null, null, Block(new IrReturn(I(-1))))], null),
      new IrReturn(I(0)));
    IrFunction[] functions = [Of("F0", I(4)), Of("F1", R(_n))];
    Assert.That(Code(functions).Select(code => code.Contains("athrow", StringComparison.Ordinal)), Is.EqualTo(new[] { false, true }));
    Assert.That(Run(new("Lengths", functions), 2, -1, 0, 2), Is.EqualTo(new[] { "4", "4", "4", "-1", "0", "2" }));
  }

}
