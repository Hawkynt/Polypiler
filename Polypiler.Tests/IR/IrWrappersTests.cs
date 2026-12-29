using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.IR;

namespace Polypiler.Tests.IR;

/// <summary>
/// #2558: the functions that only wrap operators, and their calls replaced by the operators, which the
/// Perl and the Python backend share: what counts as a wrapper, what does not, and what the call becomes.
/// </summary>
[TestFixture]
public sealed class IrWrappersTests {

  private static readonly IrLocal A = new("a", IrType.U32);
  private static readonly IrLocal B = new("b", IrType.U32);

  private static IrExpr R(IrLocal local) => new IrLocalRef(local);

  private static IrFunction Function(string name, IrExpr value, params IrLocal[] parameters)
    => new(name, false, value.Type, parameters, [], new IrBlock([new IrReturn(value)]));

  private static IrExpr Call(string name, params IrExpr[] arguments) => new IrCall(name, IrType.U32, arguments);

  private static IrExpr? Rewritten(IrFunction function, IrExpr call) => IrWrappers.Of(new IrModule("M", [function])).Rewrite(call);

  [Test]
  public void AWrapper_IsItsExpressionOfTheArguments() {
    // add32(a, b) = (a + b) & 0xFFFFFFFF, called as add32(7, x).
    var add = Function("add32", new IrBinary(IrBinaryOp.And, new IrBinary(IrBinaryOp.Add, R(A), R(B)), new IrConst(IrType.U32, 0xFFFFFFFF)), A, B);
    var x = new IrLocal("x", IrType.U32);
    Assert.That(Rewritten(add, Call("add32", new IrConst(IrType.U32, 7), R(x))),
      Is.EqualTo(new IrBinary(IrBinaryOp.And, new IrBinary(IrBinaryOp.Add, new IrConst(IrType.U32, 7), R(x)), new IrConst(IrType.U32, 0xFFFFFFFF))));
    var shift = Function("shl", new IrConvert(IrType.I32, new IrBinary(IrBinaryOp.ShiftLeft, R(A), R(B)), IrConversion.Wrap), A, B);
    Assert.That(Rewritten(shift, Call("shl", R(x), R(x))), Is.InstanceOf<IrConvert>());
    var big = new IrLocal("n", IrType.BigInt);
    var mul = new IrFunction("muln", false, IrType.BigInt, [big], [], new IrBlock([new IrReturn(new IrBinary(IrBinaryOp.Multiply, R(big), new IrBigConst(3)))]));
    Assert.That(IrWrappers.Of(new IrModule("M", [mul])).Rewrite(new IrCall("muln", IrType.BigInt, [new IrBigConst(2)])), Is.EqualTo(new IrBinary(IrBinaryOp.Multiply, new IrBigConst(2), new IrBigConst(3))));
  }

  /// <summary>
  /// Happy path, boundaries and equivalence classes of #3355: the complement and the wrapping negation of an integer or a BigInt are
  /// operators of a wrapper too - Cipher's OpCodes.Not32, <c>(~a) &gt;&gt;&gt; 0</c> - and the call computes what the function computed.
  /// </summary>
  [Test]
  public void AWrapperOfAUnaryOperator_IsItsExpressionOfTheArgument() {
    var a = new IrLocal("a", IrType.I32);
    var not32 = Function("not32", new IrConvert(IrType.U32, new IrUnary(IrUnaryOp.BitNot, R(a)), IrConversion.Wrap), a);
    var negate = Function("negate", new IrUnary(IrUnaryOp.Negate, R(a)), a);
    var big = new IrLocal("n", IrType.BigInt);
    var negateBig = Function("negateBig", new IrUnary(IrUnaryOp.Negate, R(big)), big);
    var x = new IrLocal("x", IrType.I32);
    Assert.That(Rewritten(not32, new IrCall("not32", IrType.U32, [R(x)])), Is.EqualTo(new IrConvert(IrType.U32, new IrUnary(IrUnaryOp.BitNot, R(x)), IrConversion.Wrap)));
    Assert.That(Rewritten(negate, new IrCall("negate", IrType.I32, [R(x)])), Is.EqualTo(new IrUnary(IrUnaryOp.Negate, R(x))));
    Assert.That(Rewritten(negateBig, new IrCall("negateBig", IrType.BigInt, [new IrBigConst(5)])), Is.EqualTo(new IrUnary(IrUnaryOp.Negate, new IrBigConst(5))));

    // The edges: ~0, ~-1, ~int.MaxValue and -int.MinValue, which wraps to itself, called and inlined.
    var y = new IrLocal("y", IrType.I32);
    foreach (var (function, type) in new[] { (not32, IrType.U32), (negate, IrType.I32) }) {
      var caller = new IrFunction("F", true, type, [y], [], new IrBlock([new IrReturn(new IrCall(function.Name, type, [R(y)]))]));
      var module = new IrModule("M", [caller, function]);
      var wrappers = IrWrappers.Of(module);
      var inlined = new IrModule("M", [caller with { Body = new IrBlock([new IrReturn(wrappers.Rewrite(new IrCall(function.Name, type, [R(y)])))]) }]);
      foreach (var value in new[] { 0, -1, 1, int.MaxValue, int.MinValue })
        Assert.That(IrInterpreter.Call(inlined, "F", [value]), Is.EqualTo(IrInterpreter.Call(module, "F", [value])), $"{function.Name}({value})");
    }
  }

  /// <summary>
  /// A complement or a negation of constant integers stays a call: O0002 puts its value there, and the passes after it look into a
  /// function because a call in it was evaluated. A wrapper of binary operators alone is inlined as ever, <c>Shl32(1, 3)</c> of a
  /// module's table included, which O0002 does not look into.
  /// </summary>
  [Test]
  public void AUnaryWrapperOfConstantIntegers_StaysForO0002_ABinaryOneDoesNot() {
    var a = new IrLocal("a", IrType.I32);
    var not32 = Function("not32", new IrConvert(IrType.U32, new IrUnary(IrUnaryOp.BitNot, R(a)), IrConversion.Wrap), a);
    var add = Function("add32", new IrBinary(IrBinaryOp.Add, R(A), R(B)), A, B);
    var andNot = Function("andNot", new IrBinary(IrBinaryOp.And, R(A), new IrUnary(IrUnaryOp.BitNot, R(B))), A, B);
    var seven = new IrConst(IrType.U32, 7);
    Assert.That(Rewritten(not32, new IrCall("not32", IrType.U32, [new IrConst(IrType.I32, 7)])), Is.Null);
    Assert.That(Rewritten(andNot, Call("andNot", seven, seven)), Is.Null);
    Assert.That(Rewritten(andNot, Call("andNot", R(A), seven)), Is.EqualTo(new IrBinary(IrBinaryOp.And, R(A), new IrUnary(IrUnaryOp.BitNot, seven))));
    Assert.That(Rewritten(add, Call("add32", seven, seven)), Is.EqualTo(new IrBinary(IrBinaryOp.Add, seven, seven)));
  }

  [Test]
  public void AFunctionThatDoesMore_ReadsAParameterTwiceOrOutOfOrder_OrMayTrap_IsNoWrapper() {
    var twice = Function("twice", new IrBinary(IrBinaryOp.Add, R(A), R(A)), A);
    var swapped = Function("swapped", new IrBinary(IrBinaryOp.Subtract, R(B), R(A)), A, B);
    var unused = Function("unused", R(A), A, B);
    var divides = Function("divides", new IrBinary(IrBinaryOp.Divide, R(A), R(B)), A, B);
    var (f, g) = (new IrLocal("f", IrType.F64), new IrLocal("g", IrType.F64));
    var floats = Function("floats", new IrBinary(IrBinaryOp.Add, R(f), R(g)), f, g);
    var checks = Function("checks", new IrConvert(IrType.U8, R(A), IrConversion.Trap), A);
    var signed = new IrLocal("s", IrType.I32);
    var negates = Function("negates", new IrUnary(IrUnaryOp.NegateChecked, R(signed)), signed);
    var flips = Function("flips", new IrUnary(IrUnaryOp.Negate, R(f)), f);
    var truth = new IrLocal("t", IrType.Bool);
    var nots = Function("nots", new IrUnary(IrUnaryOp.LogicalNot, R(truth)), truth);
    var two = new IrFunction("two", false, IrType.U32, [A], [], new IrBlock([new IrExprStmt(R(A)), new IrReturn(R(A))]));
    var none = new IrFunction("none", false, IrType.Void, [], [], new IrBlock([new IrReturn(null)]));
    foreach (var function in new[] { twice, swapped, unused, divides, floats, checks, negates, flips, nots, two, none })
      Assert.That(Rewritten(function, new IrCall(function.Name, function.ReturnType, [.. function.Parameters.Select(parameter => (IrExpr)new IrLocalRef(parameter))])), Is.Null, function.Name);
  }

  [Test]
  public void AnotherExpression_OrACallOfAnotherFunction_StaysAsItIs() {
    var add = Function("add32", new IrBinary(IrBinaryOp.Add, R(A), R(B)), A, B);
    Assert.That(Rewritten(add, R(A)), Is.Null);
    Assert.That(Rewritten(add, Call("other", R(A), R(B))), Is.Null);
    Assert.That(() => IrWrappers.Of(null!), Throws.ArgumentNullException);
  }

}
