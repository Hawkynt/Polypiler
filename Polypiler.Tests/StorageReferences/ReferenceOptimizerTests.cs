using System.Collections.Generic;
using NUnit.Framework;
using Polypiler.Core.IR;
using Polypiler.Core.Optimize;
using Polypiler.Core.Optimize.Passes;
using static Polypiler.Tests.StorageReferences.ReferenceModules;

namespace Polypiler.Tests.StorageReferences;

/// <summary>
/// The audit of the passes (#1997, ADR 0013 decision 3): a call may write a variable of its caller through
/// a reference, which no call could before. Every pass that keeps a fact about a variable across a call -
/// its constant, a copy of it, its last read, its value at the next iteration - must let the call change
/// it. Each module runs in the interpreter before and after the rules and the passes, at every level,
/// with the same result.
/// </summary>
[TestFixture]
public sealed class ReferenceOptimizerTests {

  /// <summary>The budget of a run: a loop a pass broke ends the test instead of running forever.</summary>
  private const long Steps = 100_000;

  private static readonly IrLocal _a = new("a", IrType.I32);

  private static readonly IrLocal _b = new("b", IrType.I32);

  /// <summary><c>static int One() => 1;</c>, which inlining puts into the function that calls it - after which the other passes look at that function.</summary>
  private static IrFunction One() => new("One", false, IrType.I32, [], [], new IrBlock([new IrReturn(I32(1))]));

  private static IrCall OneValue() => new("One", IrType.I32, []);

  /// <summary>A module of the helpers, <c>One</c> and a function <c>F</c>.</summary>
  private static IrModule With(IrFunction main) => Module(One(), main);

  private static IEnumerable<TestCaseData> Modules() {
    // Constant propagation: a is 1 before the call and 2 after it.
    yield return new TestCaseData(With(Entry("F", [_a], new IrDeclare(_a, OneValue()), Call("Inc", Ref(_a)), new IrReturn(new IrLocalRef(_a))))).SetName("TheConstantOfAVariable_IsForgottenAtACallThatPassesIt");

    // Copy propagation: b copies a, which the call then changes.
    yield return new TestCaseData(With(Entry("F", [_a, _b], new IrDeclare(_a, OneValue()), new IrDeclare(_b, new IrLocalRef(_a)), Call("Twice", Ref(_a)),
      new IrReturn(Add(new IrBinary(IrBinaryOp.Multiply, new IrLocalRef(_b), I32(10)), new IrLocalRef(_a)))))).SetName("ACopyOfAVariable_IsNoAliasOnceACallChangesIt");

    // Dead stores: the value a holds is read by the call through in.
    yield return new TestCaseData(With(Entry("F", [_a, _b], new IrDeclare(_a, OneValue()), new IrDeclare(_b, I32(0)),
      new IrReturn(Add(new IrCall("Look", IrType.I32, [Ref(_a), Ref(_b)]), new IrLocalRef(_b))))))
      .SetName("AValueReadOnlyThroughAReference_IsNoDeadStore");

    // A value assigned before a call that writes the variable, read after it.
    yield return new TestCaseData(With(Entry("F", [_a, _b], new IrDeclare(_a, null), new IrDeclare(_b, null), new IrAssign(_a, OneValue()), Call("Inc", Ref(_a)), new IrAssign(_b, new IrLocalRef(_a)), new IrReturn(new IrLocalRef(_a)))))
      .SetName("AnAssignmentBeforeACallThatWritesTheVariable_IsKept");

    // A loop: the call writes the counter the loop tests.
    yield return new TestCaseData(With(Entry("F", [_a, _b], new IrDeclare(_a, OneValue()), new IrDeclare(_b, I32(0)),
      new IrWhile(new IrBinary(IrBinaryOp.Less, new IrLocalRef(_a), I32(4)), new IrBlock([Call("Inc", Ref(_a)), new IrAssign(_b, Add(new IrLocalRef(_b), I32(1)))])),
      new IrReturn(new IrLocalRef(_b))))).SetName("ALoopWhoseCounterACallWrites_RunsAsOften");

    // Two calls of a function that reads through in, with a write of the place between them.
    yield return new TestCaseData(With(Entry("F", [_a, _b], new IrDeclare(_a, OneValue()), new IrDeclare(_b, I32(0)),
      new IrAssign(_b, new IrCall("Look", IrType.I32, [Ref(_a), Ref(_b)])),
      Call("Inc", Ref(_a)),
      new IrReturn(Add(new IrLocalRef(_b), new IrCall("Look", IrType.I32, [Ref(_a), Ref(_b)])))))).SetName("TwoReadsThroughAReference_AreNotMergedAcrossAWrite");

    // A small function that writes through its reference, a candidate for inlining.
    yield return new TestCaseData(With(Entry("F", [_a], new IrDeclare(_a, OneValue()), Call("Inc", Ref(_a)), Call("Twice", Ref(_a)), new IrReturn(new IrLocalRef(_a)))))
      .SetName("AFunctionThatTakesAReference_IsCalledOrInlinedExactly");

    // A reference local in a loop the passes may unroll.
    var array = new IrLocal("arr", IrType.Array(IrType.I32));
    var i = new IrLocal("i", IrType.I32);
    // The sum of the elements goes through a reference bound before the loop, to the last element.
    var r = Reference("r", IrLocalMode.Ref);
    var sum = Reference("sum", IrLocalMode.Ref);
    yield return new TestCaseData(With(Entry("F", [array, i, r, sum], new IrDeclare(array, new IrNewArray(IrType.Array(IrType.I32), I32(4))),
      new IrDeclare(sum, Ref(new IrArrayLoad(new IrLocalRef(array), I32(3)))), new IrDeclare(i, new IrBinary(IrBinaryOp.Subtract, OneValue(), I32(1))),
      new IrFor(new IrBinary(IrBinaryOp.Less, new IrLocalRef(i), I32(3)), new IrBlock([
        new IrDeclare(r, Ref(new IrArrayLoad(new IrLocalRef(array), new IrLocalRef(i)))),
        new IrRefStore(r, Add(new IrRefLoad(r), new IrLocalRef(i))),
        new IrRefStore(sum, Add(new IrRefLoad(sum), new IrRefLoad(r)))
      ]), new IrBlock([new IrAssign(i, Add(new IrLocalRef(i), I32(1)))])),
      new IrReturn(Add(Add(new IrArrayLoad(new IrLocalRef(array), I32(2)), new IrArrayLoad(new IrLocalRef(array), I32(1))), new IrArrayLoad(new IrLocalRef(array), I32(3))))))).SetName("AReferenceLocalInALoop_IsBoundEveryPass");

    // A reference bound before a loop the passes may unroll, written in it.
    var t = new IrLocal("t", IrType.I32);
    var j = new IrLocal("j", IrType.I32);
    var outer = Reference("outer", IrLocalMode.Ref);
    yield return new TestCaseData(With(Entry("F", [array, j, t, outer], new IrDeclare(array, new IrNewArray(IrType.Array(IrType.I32), I32(1))),
      new IrDeclare(outer, Ref(new IrArrayLoad(new IrLocalRef(array), I32(0)))), new IrDeclare(j, new IrBinary(IrBinaryOp.Subtract, OneValue(), I32(1))),
      new IrFor(new IrBinary(IrBinaryOp.Less, new IrLocalRef(j), I32(3)), new IrBlock([
        new IrDeclare(t, Add(new IrLocalRef(j), I32(1))),
        new IrRefStore(outer, Add(new IrRefLoad(outer), new IrLocalRef(t)))
      ]), new IrBlock([new IrAssign(j, Add(new IrLocalRef(j), I32(1)))])),
      new IrReturn(new IrArrayLoad(new IrLocalRef(array), I32(0)))))).SetName("AReferenceBoundBeforeALoop_IsWrittenEveryPass");
  }

  /// <summary>Test design: a call writes a caller's variable through <c>ref</c> while a pass holds a fact about it; the result is the interpreter's.</summary>
  [TestCaseSource(nameof(Modules))]
  public void ThePasses_KeepWhatACallWritesThroughAReference(IrModule module) {
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var expected = IrInterpreter.Call(module, "F", [], Steps);
    foreach (var level in new[] { OptimizationLevel.None, OptimizationLevel.Default }) {
      var options = new OptimizerOptions { Level = level, Roots = new HashSet<string> { "F" } };
      var optimized = Optimizer.Run(module, options).Module;
      Assert.That(IrVerifier.Verify(optimized), Is.Empty, $"rules at {level}");
      Assert.That(IrInterpreter.Call(optimized, "F", [], Steps), Is.EqualTo(expected), $"rules at {level}");
      var passed = IrPassPipeline.Default.Run(optimized, options).Module;
      Assert.That(IrVerifier.Verify(passed), Is.Empty, $"passes at {level}");
      Assert.That(IrInterpreter.Call(passed, "F", [], Steps), Is.EqualTo(expected), $"passes at {level}");
    }
  }

}
