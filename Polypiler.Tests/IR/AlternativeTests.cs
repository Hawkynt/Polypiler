using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.IR;
using Polypiler.Core.Legalize;
using Polypiler.Core.Optimize;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.IR;

/// <summary>
/// A recovered operation keeps the code it replaced (#2194, ADR 0400): the optimizer records the original
/// where it commits a rule's replacement, the verifier checks both parts, the interpreter runs the chosen
/// part and under <see cref="IrInterpreter.CheckAlternatives"/> the original as well, the module format
/// carries both, and no backend writes an alternative.
/// </summary>
[TestFixture]
public sealed class AlternativeTests {

  private static readonly OptimizerOptions _keeping = RecognitionFixtures.Options with { KeepAlternatives = true };

  private static IrModule Optimized(string methods, OptimizerOptions? options = null)
    => Optimizer.Run(PrototypeFixture.Import("Snippet.cs", PrototypeFixture.Wrap(methods)), options ?? _keeping).Module;

  private static IrFunction F(IrModule module) => module.Functions.Single(function => function.Name == "F");

  private static IrModule Module(IrType type, params IrStmt[] statements) => new("M", [new IrFunction("F", true, type, [], [], new IrBlock(statements))]);

  private const string Rotate = "public static uint F(uint x) => (x << 8) | (x >> 24);";

  private const string Kernighan = "public static int F(uint x) { int c = 0; while (x != 0) { x &= x - 1; c++; } return c; }";

  [Test]
  public void Rotate_KeepsTheShiftsAsTheOriginal() {
    var module = Optimized(Rotate);
    var alternative = IrTree.Nodes(F(module).Body).OfType<IrAlternative>().Single();
    Assert.That(alternative.Chosen, Is.InstanceOf<IrIntrinsic>().With.Property(nameof(IrIntrinsic.Op)).EqualTo(IrIntrinsicOp.RotateLeft));
    Assert.That(alternative.Original, Is.InstanceOf<IrBinary>().With.Property(nameof(IrBinary.Op)).EqualTo(IrBinaryOp.Or));
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    Assert.That(IrInterpreter.Call(module, "F", [0x12345678u]), Is.EqualTo(0x34567812u));
  }

  [Test]
  public void Kernighan_KeepsTheLoopAsTheOriginal() {
    var module = Optimized(Kernighan);
    var alternative = F(module).Body.Statements.OfType<IrAlternativeStmt>().Single();
    Assert.That(alternative.Original.Statements, Has.Some.InstanceOf<IrWhile>());
    Assert.That(IrTree.Nodes(alternative.Chosen).OfType<IrIntrinsic>().Select(intrinsic => intrinsic.Op), Has.Member(IrIntrinsicOp.PopCount));
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    Assert.That(IrInterpreter.Call(module, "F", [0xFFFFFFFFu]), Is.EqualTo(32));
    Assert.That(IrInterpreter.Call(module, "F", [0u]), Is.EqualTo(0));
  }

  [Test]
  public void RotateByZero_IsNotRecognized()
    => Assert.That(IrTree.Nodes(F(Optimized("public static uint F(uint x) => (x << 0) | (x >> 0);")).Body).OfType<IrAlternative>()
      .Where(alternative => alternative.Chosen is IrIntrinsic { Op: IrIntrinsicOp.RotateLeft or IrIntrinsicOp.RotateRight }), Is.Empty);

  [Test]
  public void RotateByOne_IsRecognized() {
    var module = Optimized("public static uint F(uint x) => (x << 31) | (x >> 1);");
    Assert.That(IrTree.Nodes(F(module).Body).OfType<IrAlternative>().Select(alternative => alternative.Chosen), Has.Some.InstanceOf<IrIntrinsic>());
    Assert.That(IrInterpreter.Call(module, "F", [0x12345679u]), Is.EqualTo(0x891A2B3Cu));
  }

  [Test]
  public void ModuleFormat_RoundTripsBothParts([Values(Rotate, Kernighan)] string methods) {
    var module = Optimized(methods);
    Assert.That(IrAlternatives.Holds(F(module)), Is.True);
    var bytes = IrModuleFormat.Write(module);
    var read = IrModuleFormat.Read(bytes);
    Assert.That(IrModuleFormat.Write(read), Is.EqualTo(bytes));
    Assert.That(IrText.Of(read), Is.EqualTo(IrText.Of(module)));
  }

  [Test]
  public void OptNone_LeavesNoAlternative([Values(Rotate, Kernighan)] string methods)
    => Assert.That(IrAlternatives.Holds(F(Optimized(methods, _keeping with { Level = OptimizationLevel.None }))), Is.False);

  [Test]
  public void WithoutKeeping_TheChosenPartIsAllThatIsLeft([Values(Rotate, Kernighan)] string methods) {
    var kept = Optimized(methods);
    var plain = Optimized(methods, RecognitionFixtures.Options);
    Assert.That(IrAlternatives.Holds(F(plain)), Is.False);
    Assert.That(IrModuleFormat.Write(IrAlternatives.Chosen(kept)), Is.EqualTo(IrModuleFormat.Write(plain)));
  }

  [Test]
  public void TheOriginal_IsTheCodeAsWritten() {
    var source = Optimized(Kernighan, _keeping with { Level = OptimizationLevel.None });
    var kept = Optimized(Kernighan);
    var original = kept with { Functions = [F(kept) with { Body = (IrBlock)IrAlternatives.Original(F(kept).Body) }] };
    Assert.That(IrModuleFormat.Write(original), Is.EqualTo(IrModuleFormat.Write(source)));
  }

  [Test]
  public void Verifier_RefusesPartsOfDifferentTypes() {
    var module = Module(IrType.U32, new IrReturn(new IrAlternative(new IrConst(IrType.U32, 1), new IrConst(IrType.I32, 1))));
    Assert.That(IrVerifier.Verify(module).Select(problem => (problem.Code, problem.Message)),
      Has.Some.Matches<(string Code, string Message)>(problem => problem.Code == "PLY0100" && problem.Message.Contains("alternative types differ", StringComparison.Ordinal)));
  }

  [Test]
  public void Verifier_RefusesANestedAlternative() {
    var one = new IrConst(IrType.U32, 1);
    var expression = Module(IrType.U32, new IrReturn(new IrAlternative(one, new IrAlternative(one, one))));
    var statement = Module(IrType.Void, new IrAlternativeStmt(new IrBlock([]), new IrBlock([new IrAlternativeStmt(new IrBlock([]), new IrBlock([]))])), new IrReturn(null));
    foreach (var module in new[] { expression, statement })
      Assert.That(IrVerifier.Verify(module).Select(problem => problem.Message), Has.Some.Contains("nested alternative"));
  }

  [Test]
  public void Verifier_AcceptsAnAlternativeInTheChosenPart() {
    var one = new IrConst(IrType.U32, 1);
    Assert.That(IrVerifier.Verify(Module(IrType.U32, new IrReturn(new IrAlternative(new IrAlternative(one, one), one)))), Is.Empty);
  }

  [Test]
  public void Interpreter_FailsOnPartsThatDiffer() {
    var module = Module(IrType.U32, new IrReturn(new IrAlternative(new IrConst(IrType.U32, 1), new IrConst(IrType.U32, 2))));
    Assert.That(() => IrInterpreter.Call(module, "F", []), Throws.InstanceOf<AlternativeMismatchException>().With.Message.Contains("gives 1"));
  }

  [Test]
  public void Interpreter_FailsOnStatementsThatLeaveAVariableDifferently() {
    var x = new IrLocal("x", IrType.U32);
    var module = new IrModule("M", [new IrFunction("F", true, IrType.U32, [], [x], new IrBlock([
      new IrDeclare(x, new IrConst(IrType.U32, 0)),
      new IrAlternativeStmt(new IrBlock([new IrAssign(x, new IrConst(IrType.U32, 1))]), new IrBlock([new IrAssign(x, new IrConst(IrType.U32, 2))])),
      new IrReturn(new IrLocalRef(x))
    ]))]);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    Assert.That(() => IrInterpreter.Call(module, "F", []), Throws.InstanceOf<AlternativeMismatchException>().With.Message.Contains("'x'"));
  }

  [Test]
  public void Interpreter_AgreesOnTrapsOfBothParts() {
    var zero = new IrConst(IrType.U32, 0);
    var trap = new IrBinary(IrBinaryOp.Divide, new IrConst(IrType.U32, 1), zero);
    var module = Module(IrType.U32, new IrReturn(new IrAlternative(trap, trap)));
    Assert.That(() => IrInterpreter.Call(module, "F", []), Throws.InstanceOf<IrTrapException>());
  }

  [Test]
  public void Backend_RefusesALeftoverAlternative() {
    var problems = CSharpEmitter.Check(Optimized(Rotate));
    Assert.That(problems.Select(problem => problem.Code), Is.EqualTo(new[] { "PLY0102" }));
    Assert.That(problems.Single().Message, Does.Contain("alternative").And.Contain("'F'"));
  }

  [Test]
  public void Legalization_SelectsTheChosenPart() {
    var module = Optimized(Kernighan);
    var legalized = CSharpEmitter.Legalize(module, () => new IrModule("Empty", [], []), CSharpProfile.Default, FloatMode.Accurate);
    Assert.That(legalized.Functions.Any(IrAlternatives.Holds), Is.False);
    Assert.That(AlternativeSelection.Refusals(legalized, "C#"), Is.Empty);
    Assert.That(CSharpEmitter.Check(legalized), Is.Empty);
  }

  /// <summary>Measurement of #2194: no mismatch of the two parts on the first calls of every recognition fixture, with every alternative kept.</summary>
  [TestCaseSource(typeof(RecognitionFixtures), nameof(RecognitionFixtures.Files))]
  public void RecognitionFixture_PartsAgree(string file) {
    var original = RecognitionFixtures.Imported(file);
    var kept = Optimizer.Run(original, _keeping).Module;
    Assert.That(IrVerifier.Verify(kept), Is.Empty);
    foreach (var function in original.Functions.Where(function => function.IsPublic))
      foreach (var call in RecognitionFixtures.Calls(function).Take(64))
        Assert.That(RecognitionFixtures.Outcome(kept, call), Is.EqualTo(RecognitionFixtures.Outcome(original, call)), $"{function.Name}: {call}");
  }

}
