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

  [Test]
  public void AFunctionThatDoesMore_ReadsAParameterTwiceOrOutOfOrder_OrMayTrap_IsNoWrapper() {
    var twice = Function("twice", new IrBinary(IrBinaryOp.Add, R(A), R(A)), A);
    var swapped = Function("swapped", new IrBinary(IrBinaryOp.Subtract, R(B), R(A)), A, B);
    var unused = Function("unused", R(A), A, B);
    var divides = Function("divides", new IrBinary(IrBinaryOp.Divide, R(A), R(B)), A, B);
    var (f, g) = (new IrLocal("f", IrType.F64), new IrLocal("g", IrType.F64));
    var floats = Function("floats", new IrBinary(IrBinaryOp.Add, R(f), R(g)), f, g);
    var checks = Function("checks", new IrConvert(IrType.U8, R(A), IrConversion.Trap), A);
    var two = new IrFunction("two", false, IrType.U32, [A], [], new IrBlock([new IrExprStmt(R(A)), new IrReturn(R(A))]));
    var none = new IrFunction("none", false, IrType.Void, [], [], new IrBlock([new IrReturn(null)]));
    foreach (var function in new[] { twice, swapped, unused, divides, floats, checks, two, none })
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
