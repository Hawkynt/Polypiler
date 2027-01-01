using System.Collections.Generic;
using System.Numerics;
using NUnit.Framework;
using Polypiler.Core.IR;
using Polypiler.Core.Optimize.Specialize;

namespace Polypiler.Tests.Optimize;

/// <summary>
/// O0062 sees every write of an arbitrary-precision variable, also one that is no assignment statement:
/// a binding expression, the element of a loop over a collection, a write inside a lambda that captures
/// the variable. A write it missed would leave the range of the variable too small, and the variable or
/// the result of its function narrowed to a type the value does not fit in.
/// </summary>
[TestFixture]
public sealed class PyIntHiddenWriteTests {

  private static readonly BigInteger Large = BigInteger.Pow(2, 40);

  private static readonly IrLocal _a = new("a", IrType.BigInt);

  private static readonly IrLocal _e = new("e", IrType.BigInt);

  private static IrBigConst Big(BigInteger value) => new(value);

  private static IrFunction F(IReadOnlyList<IrLocal> locals, params IrStmt[] statements) => new("F", true, IrType.BigInt, [], locals, new IrBlock(statements));

  private static IEnumerable<TestCaseData> Modules() {
    yield return new TestCaseData(F([_a], new IrDeclare(_a, Big(1)), new IrExprStmt(new IrBind(_a, Big(Large))), new IrReturn(new IrLocalRef(_a)))).SetName("ABinding");

    var list = new IrLocal("list", IrType.List(IrType.BigInt));
    yield return new TestCaseData(F([list, _a, _e],
      new IrDeclare(list, new IrCollection(IrCollectionOp.ListNew, IrType.List(IrType.BigInt), [])),
      new IrExprStmt(new IrCollection(IrCollectionOp.ListAdd, IrType.Void, [new IrLocalRef(list), Big(Large)])),
      new IrDeclare(_a, Big(0)),
      new IrForEachCollection(new IrLocalRef(list), EnumerationMode.Checked, _e, null, new IrBlock([new IrAssign(_a, new IrBinary(IrBinaryOp.Add, new IrLocalRef(_a), new IrLocalRef(_e)))])),
      new IrReturn(new IrLocalRef(_a)))).SetName("TheElementOfALoop");
    yield return new TestCaseData(F([list, _a, _e],
      new IrDeclare(list, new IrCollection(IrCollectionOp.ListNew, IrType.List(IrType.BigInt), [])),
      new IrDeclare(_a, Big(0)),
      new IrForEachCollection(new IrLocalRef(list), EnumerationMode.Checked, _e, null, new IrBlock([new IrAssign(_a, new IrBinary(IrBinaryOp.Add, new IrLocalRef(_a), new IrLocalRef(_e)))])),
      new IrReturn(new IrLocalRef(_a)))).SetName("TheElementOfALoopOverNothing");

    yield return new TestCaseData(F([list, _a, _e],
      new IrDeclare(list, new IrCollection(IrCollectionOp.ListNew, IrType.List(IrType.BigInt), [])),
      new IrExprStmt(new IrCollection(IrCollectionOp.ListAdd, IrType.Void, [new IrLocalRef(list), Big(Large)])),
      new IrDeclare(_a, Big(0)),
      new IrForEachSequence(_e, new IrSequence(IrSequenceOp.FromList, IrType.Sequence(IrType.BigInt, true), [new IrLocalRef(list)]), new IrBlock([new IrAssign(_a, new IrBinary(IrBinaryOp.Add, new IrLocalRef(_a), new IrLocalRef(_e)))])),
      new IrReturn(new IrLocalRef(_a)))).SetName("TheElementOfALoopOverASequence");

    var lambda = new IrLambda(IrType.Function(IrType.Void), [_a], [], [], new IrBlock([new IrAssign(_a, Big(Large)), new IrReturn(null)]));
    var b = new IrLocal("b", IrType.BigInt);
    yield return new TestCaseData(F([_a, b], new IrDeclare(_a, Big(1)), new IrExprStmt(new IrInvoke(IrType.Void, lambda, [])), new IrDeclare(b, new IrLocalRef(_a)),
      new IrReturn(new IrLocalRef(b)))).SetName("AWriteInALambda");

    // A lambda that reads the variable and writes one of its own leaves its range as it is.
    var own = new IrLocal("own", IrType.BigInt);
    var reading = new IrLambda(IrType.Function(IrType.Void), [_a], [], [own], new IrBlock([new IrDeclare(own, Big(0)), new IrAssign(own, new IrLocalRef(_a)), new IrReturn(null)]));
    yield return new TestCaseData(F([_a, b], new IrDeclare(_a, Big(Large)), new IrExprStmt(new IrInvoke(IrType.Void, reading, [])), new IrDeclare(b, new IrLocalRef(_a)),
      new IrReturn(new IrLocalRef(b)))).SetName("AReadInALambda");

    // The statements of a block value (#4394): a variable they declare, read outside them by its value, and one they assign that is declared before.
    yield return new TestCaseData(F([_a, b], new IrDeclare(b, new IrBlockValue(new IrBlock([new IrDeclare(_a, Big(Large))]), new IrBinary(IrBinaryOp.Add, new IrLocalRef(_a), Big(1)))),
      new IrReturn(new IrLocalRef(b)))).SetName("ADeclarationInABlockValue");
    yield return new TestCaseData(F([_a, b], new IrDeclare(_a, Big(1)), new IrDeclare(b, new IrBlockValue(new IrBlock([new IrAssign(_a, Big(Large))]), new IrLocalRef(_a))),
      new IrReturn(new IrBinary(IrBinaryOp.Add, new IrLocalRef(_a), new IrLocalRef(b))))).SetName("AWriteInABlockValue");
  }

  [TestCaseSource(nameof(Modules))]
  public void AWriteThatIsNoAssignment_WidensTheRange(IrFunction function) {
    var module = new IrModule("M", [function]);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var expected = IrInterpreter.Call(module, "F", []);
    var specialized = PyIntSpecialization.Run(module, (_, _, _) => { });
    Assert.That(IrVerifier.Verify(specialized), Is.Empty);
    Assert.That(IrInterpreter.Call(specialized, "F", []), Is.EqualTo(expected));
  }

}
