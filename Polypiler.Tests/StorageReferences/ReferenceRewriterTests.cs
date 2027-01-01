using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.IR;
using Polypiler.Core.Legalize;
using Polypiler.Core.Optimize;
using Polypiler.Core.Optimize.Specialize;
using Polypiler.Core.Recognize;
using static Polypiler.Tests.StorageReferences.ReferenceModules;

namespace Polypiler.Tests.StorageReferences;

/// <summary>
/// The rewriters of the tree carry references across (#1997, ADR 0013): a rewrite of the operands of a
/// statement reaches the value of a write through a reference, a renaming keeps the mode of a variable,
/// and a legalization keeps a place a place. Each module runs in the interpreter before and after.
/// </summary>
[TestFixture]
public sealed class ReferenceRewriterTests {

  private const long Steps = 100_000;

  private static readonly IrLocal _array = new("arr", IrType.Array(IrType.I32));

  /// <summary><c>int[] arr = new int[7]; ref int r = ref arr[5]; r = r + 5; Inc(ref r); return arr[5] + arr[6];</c>, which is 6.</summary>
  private static IrModule Stored(IrLocal r) => Module(Entry("F", [_array, r],
    new IrDeclare(_array, new IrNewArray(IrType.Array(IrType.I32), I32(7))),
    new IrDeclare(r, Ref(new IrArrayLoad(new IrLocalRef(_array), I32(5)))),
    new IrRefStore(r, Add(new IrRefLoad(r), I32(5))),
    Call("Inc", Forward(r)),
    new IrReturn(Add(new IrArrayLoad(new IrLocalRef(_array), I32(5)), new IrArrayLoad(new IrLocalRef(_array), I32(6))))));

  /// <summary>A prover that accepts every replacement, so the test sees where a rule reaches, not what a solver says.</summary>
  private sealed class Accepting : IRecognitionProver {
    public RecognitionProof Prove(string id, IrExpr before, IrExpr after, RuleContext context) => new(true, "accepted");
  }

  private static IrFunction F(IrModule module) => module.Functions.Single(function => function.Name.StartsWith('F'));

  /// <summary>Test design: a renaming of the functions keeps the mode of a reference local and its reads and writes through it.</summary>
  [Test]
  public void ARenaming_KeepsTheReferences() {
    var module = Stored(Reference("r", IrLocalMode.Ref));
    var renamed = IrGenerics.Rename(module, new Dictionary<string, string> { ["F"] = "F2", ["Inc"] = "Inc2" });
    Assert.That(IrVerifier.Verify(renamed), Is.Empty);
    Assert.That(F(renamed).Locals.Single(local => local.Name == "r").Mode, Is.EqualTo(IrLocalMode.Ref));
    Assert.That(IrInterpreter.Call(renamed, "F2", [], Steps), Is.EqualTo(IrInterpreter.Call(module, "F", [], Steps)).And.EqualTo(6));
  }

  /// <summary>Test design: a legalization rewrites the operands of a place and the value written through a reference, never the place itself.</summary>
  [Test]
  public void ALegalization_RewritesTheOperandsOfAPlace() {
    var module = Stored(Reference("r", IrLocalMode.Ref));
    // Every 5 becomes a 6: the place is arr[6], the value written 0 + 6, then 7, read twice; the place stays a place.
    LibraryRewrite six = (node, _) => node is IrConst { Value: 5L } ? I32(6) : null;
    var lowered = LibraryLegalization.Lower(module, () => throw new System.InvalidOperationException("no library needed"), six);
    Assert.That(IrVerifier.Verify(lowered), Is.Empty);
    Assert.That(IrInterpreter.Call(lowered, "F", [], Steps), Is.EqualTo(14));
  }

  /// <summary>Test design: the rules reach the value written through a reference: <c>r = x &lt; y ? x : y</c> becomes the minimum (O0120).</summary>
  [Test]
  public void TheRules_ReachTheValueWrittenThroughAReference() {
    var r = Reference("r", IrLocalMode.Ref);
    var (x, y) = (new IrLocal("x", IrType.I32), new IrLocal("y", IrType.I32));
    var module = Module(Entry("F", [_array, x, y, r],
      new IrDeclare(_array, new IrNewArray(IrType.Array(IrType.I32), I32(1))),
      new IrDeclare(x, I32(3)),
      new IrDeclare(y, I32(5)),
      new IrDeclare(r, Ref(new IrArrayLoad(new IrLocalRef(_array), I32(0)))),
      new IrRefStore(r, new IrConditional(new IrBinary(IrBinaryOp.Less, new IrLocalRef(x), new IrLocalRef(y)), new IrLocalRef(x), new IrLocalRef(y))),
      new IrReturn(new IrArrayLoad(new IrLocalRef(_array), I32(0)))));
    var optimized = Optimizer.Run(module, new OptimizerOptions { Level = OptimizationLevel.Default, Prover = new Accepting(), Roots = new HashSet<string> { "F" } }).Module;
    Assert.That(IrVerifier.Verify(optimized), Is.Empty);
    Assert.That(F(optimized).Body.Statements.OfType<IrRefStore>().Single().Value, Is.InstanceOf<IrIntrinsic>());
    Assert.That(IrInterpreter.Call(optimized, "F", [], Steps), Is.EqualTo(3));
  }

  /// <summary>Test design: inlining copies no helper of the libraries that takes a reference, and still copies the others.</summary>
  [Test]
  public void Inlining_LeavesAHelperThatTakesAReference() {
    var a = new IrLocal("a", IrType.I32);
    var one = new IrFunction("One", false, IrType.I32, [], [], new IrBlock([new IrReturn(I32(1))]));
    var module = Module(one, Entry("F", [a], new IrDeclare(a, new IrCall("One", IrType.I32, [])), Call("Inc", Ref(a)), new IrReturn(new IrLocalRef(a))))
      with { Implementations = [("Inc", "Library"), ("One", "Library")] };
    var inlined = new Polypiler.Core.Optimize.Passes.O0006Inlining().Run(module, _ => true, (_, _) => { });
    var calls = IrTree.Nodes(F(inlined).Body).OfType<IrCall>().Select(call => call.Function).ToList();
    Assert.That(calls, Is.EqualTo(new[] { "Inc" }));
    Assert.That(IrVerifier.Verify(inlined), Is.Empty);
    Assert.That(IrInterpreter.Call(inlined, "F", [], Steps), Is.EqualTo(2));
  }

  /// <summary>A reference local of a lambda is one of the variables no pass may treat as a value of its own.</summary>
  [Test]
  public void AReferenceLocalOfALambda_IsBound() {
    var r = Reference("r", IrLocalMode.Ref);
    var plain = new IrLocal("p", IrType.I32);
    var lambda = new IrLambda(IrType.Function(IrType.I32), [], [], [r, plain], new IrBlock([
      new IrDeclare(plain, I32(0)),
      new IrDeclare(r, Ref(plain)),
      new IrReturn(new IrRefLoad(r))
    ]));
    var function = Entry("F", [], new IrReturn(new IrInvoke(IrType.I32, lambda, [])));
    Assert.That(IrReferences.Bound(function), Is.EquivalentTo(new[] { r, plain }));
  }

  /// <summary>Test design: the specialization of Python's integers leaves a variable passed by reference the type the reference needs.</summary>
  [Test]
  public void ThePythonIntegers_KeepTheTypeOfAVariablePassedByReference() {
    // a holds 1, which alone would make it a small integer; the call makes it 2^40 + 1, and the reference to it needs the type of x.
    // c, which no reference names, is narrowed as before.
    var a = new IrLocal("a", IrType.BigInt);
    var c = new IrLocal("c", IrType.BigInt);
    var x = Reference("x", IrLocalMode.Ref, IrType.BigInt);
    var inc = new IrFunction("IncBig", false, IrType.Void, [x], [], new IrBlock([new IrRefStore(x, new IrBinary(IrBinaryOp.Add, new IrRefLoad(x), new IrBigConst(System.Numerics.BigInteger.Pow(2, 40)))), new IrReturn(null)]));
    var main = new IrFunction("F", true, IrType.BigInt, [], [a, c], new IrBlock([
      new IrDeclare(a, new IrBigConst(1)),
      new IrDeclare(c, new IrBigConst(5)),
      Call("IncBig", Ref(a)),
      new IrReturn(new IrBinary(IrBinaryOp.Add, new IrLocalRef(a), new IrLocalRef(c)))
    ]));
    var module = new IrModule("M", [inc, main]);
    var specialized = PyIntSpecialization.Run(module, (_, _, _) => { });
    Assert.That(IrVerifier.Verify(specialized), Is.Empty);
    Assert.That(F(specialized).Locals.Select(local => local.Type), Is.EqualTo(new[] { IrType.BigInt, IrType.I32 }));
    Assert.That(IrInterpreter.Call(specialized, "F", [], Steps), Is.EqualTo(System.Numerics.BigInteger.Pow(2, 40) + 6));
  }

}
