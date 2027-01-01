using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core;
using Polypiler.Core.Backends.Batch;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Backends.Go;
using Polypiler.Core.Backends.JavaScript;
using Polypiler.Core.Backends.Jvm;
using Polypiler.Core.Backends.Kotlin;
using Polypiler.Core.Backends.Msil;
using Polypiler.Core.Backends.Perl;
using Polypiler.Core.Backends.PowerBasic;
using Polypiler.Core.Backends.Python;
using Polypiler.Core.Backends.Rust;
using Polypiler.Core.Backends.VBScript;
using Polypiler.Core.Backends.VisualBasic;
using Polypiler.Core.IR;
using Polypiler.Core.Legalize;
using Polypiler.Core.Optimize;
using Polypiler.Core.Recognize;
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

  private static readonly IrLocal _y = new("y", IrType.U32);

  private static IrAssign Y(long value) => new(_y, new IrConst(IrType.U32, value));

  private static IrModule Assigning(params IrStmt[] statements)
    => new("M", [new IrFunction("F", true, IrType.U32, [], [_y], new IrBlock([new IrDeclare(_y, new IrConst(IrType.U32, 0)), .. statements, new IrReturn(new IrLocalRef(_y))]))]);

  private static string Text(params IrStmt[] statements) => IrText.Of(new IrModule("M", [new IrFunction("F", true, IrType.U32, [], [_y], new IrBlock(statements))]));

  private static IReadOnlyList<IrStmt> Rewritten(IrModule module, IrRule rule) {
    var result = Optimizer.Run(module, new OptimizerOptions { Rules = new RuleTable([rule]), Verify = true, PassLimit = 1, KeepAlternatives = true });
    Assert.That(IrVerifier.Verify(result.Module), Is.Empty);
    return F(result.Module).Body.Statements;
  }

  /// <summary>Turns <c>y = from</c> into <c>y = to</c>.</summary>
  private sealed class Replacing(long from, long to) : IrRule("O9101", "replace one assignment") {

    public override bool TryApply(IReadOnlyList<IrStmt> statements, int index, RuleContext context, [NotNullWhen(true)] out StatementRewrite? rewrite) {
      rewrite = statements[index] is IrAssign { Value: IrConst { Value: var value } } && value == from ? new StatementRewrite(1, [Y(to)]) : null;
      return rewrite is not null;
    }

  }

  /// <summary>Turns <c>y = 8; y = 9</c> into <c>y = 9</c>.</summary>
  private sealed class Merging() : IrRule("O9102", "merge two assignments") {

    public override bool TryApply(IReadOnlyList<IrStmt> statements, int index, RuleContext context, [NotNullWhen(true)] out StatementRewrite? rewrite) {
      rewrite = index + 1 < statements.Count && statements[index] is IrAssign { Value: IrConst { Value: 8 } } && statements[index + 1] is IrAssign { Value: IrConst { Value: 9 } }
        ? new StatementRewrite(2, [Y(9)])
        : null;
      return rewrite is not null;
    }

  }

  /// <summary>Gives the declaration of <c>y</c> the initial value 7.</summary>
  private sealed class Declaring() : IrRule("O9103", "change a declaration") {

    public override bool TryApply(IReadOnlyList<IrStmt> statements, int index, RuleContext context, [NotNullWhen(true)] out StatementRewrite? rewrite) {
      rewrite = statements[index] is IrDeclare { Initializer: IrConst { Value: 0 } } declare ? new StatementRewrite(1, [declare with { Initializer = new IrConst(IrType.U32, 7) }]) : null;
      return rewrite is not null;
    }

  }

  [Test]
  public void Splice_OfAStatement_KeepsItAsTheOriginal() {
    var statements = Rewritten(Assigning(Y(7)), new Replacing(7, 8));
    Assert.That(Text(statements[1]), Is.EqualTo(Text(new IrAlternativeStmt(new IrBlock([Y(8)]), new IrBlock([Y(7)])))));
  }

  [Test]
  public void Splice_WithinTheChosenPart_LeavesTheOriginal() {
    var statements = Rewritten(Assigning(new IrAlternativeStmt(new IrBlock([Y(1), Y(7)]), new IrBlock([Y(7)]))), new Replacing(7, 8));
    Assert.That(Text(statements[1]), Is.EqualTo(Text(new IrAlternativeStmt(new IrBlock([Y(1), Y(8)]), new IrBlock([Y(7)])))));
  }

  [Test]
  public void Splice_OverPartOfAnAlternative_SelectsItsChosenPartFirst() {
    var statements = Rewritten(Assigning(new IrAlternativeStmt(new IrBlock([Y(1), Y(8)]), new IrBlock([Y(8)])), Y(9)), new Merging());
    Assert.That(Text([.. statements.Skip(1).Take(2)]), Is.EqualTo(Text(Y(1), new IrAlternativeStmt(new IrBlock([Y(9)]), new IrBlock([Y(8), Y(9)])))));
  }

  [Test]
  public void Splice_OverAWholeAlternative_KeepsItsOriginal() {
    var statements = Rewritten(Assigning(new IrAlternativeStmt(new IrBlock([Y(8)]), new IrBlock([Y(5), Y(8)])), Y(9)), new Merging());
    Assert.That(Text(statements[1]), Is.EqualTo(Text(new IrAlternativeStmt(new IrBlock([Y(9)]), new IrBlock([Y(5), Y(8), Y(9)])))));
  }

  [Test]
  public void Splice_OfADeclaration_KeepsNoAlternative() {
    var statements = Rewritten(Assigning(), new Declaring());
    Assert.That(Text(statements[0]), Is.EqualTo(Text(new IrDeclare(_y, new IrConst(IrType.U32, 7)))));
    Assert.That(statements.OfType<IrAlternativeStmt>(), Is.Empty);
  }

  [Test]
  public void Collapse_ReachesIntoBlockValuesAndNestedStatements() {
    var inner = new IrAlternativeStmt(new IrBlock([Y(1)]), new IrBlock([Y(2)]));
    var value = new IrBlockValue(new IrBlock([inner]), new IrLocalRef(_y));
    Assert.That(Text([.. ((IrBlockValue)IrAlternatives.Chosen(value)).Body.Statements]), Is.EqualTo(Text(Y(1))));
    Assert.That(Text([.. ((IrBlockValue)IrAlternatives.Original(value)).Body.Statements]), Is.EqualTo(Text(Y(2))));
    Assert.That(Text(IrAlternatives.Chosen(inner)), Is.EqualTo(Text(new IrBlock([Y(1)]))));
    var lambda = new IrLambda(IrType.Function(IrType.U32), [], [], [_y], new IrBlock([new IrDeclare(_y, null), inner, new IrReturn(new IrLocalRef(_y))]));
    Assert.That(IrAlternatives.Holds(lambda), Is.True);
    Assert.That(Text([.. ((IrLambda)IrAlternatives.Chosen(lambda)).Body.Statements]), Is.EqualTo(Text(new IrDeclare(_y, null), Y(1), new IrReturn(new IrLocalRef(_y)))));
    Assert.That(IrAlternatives.Holds(IrAlternatives.Original(lambda)), Is.False);
    Assert.That(Text(IrAlternatives.Original(new IrIf(new IrConst(IrType.Bool, 1), new IrBlock([inner]), null))), Is.EqualTo(Text(new IrIf(new IrConst(IrType.Bool, 1), new IrBlock([Y(2)]), null))));
    Assert.That(IrAlternatives.Holding(new IrModule("M", [new IrFunction("F", true, IrType.U32, [], [_y], new IrBlock([inner, new IrReturn(value)]))])), Has.Count.EqualTo(1));
  }

  [Test]
  public void Shape_ComparesBothParts() {
    var one = new IrConst(IrType.U32, 1);
    var two = new IrConst(IrType.U32, 2);
    Assert.That(IrShape.Same(new IrAlternative(one, two), new IrAlternative(one, two)), Is.True);
    Assert.That(IrShape.Same(new IrAlternative(one, two), new IrAlternative(one, one)), Is.False);
    Assert.That(IrStatements.Blocks(new IrAlternativeStmt(new IrBlock([Y(1)]), new IrBlock([Y(2)]))), Has.Count.EqualTo(2));
  }

  [Test]
  public void Interpreter_FailsOnStatementsThatReturnDifferently() {
    var module = Module(IrType.U32, new IrAlternativeStmt(new IrBlock([new IrReturn(new IrConst(IrType.U32, 1))]), new IrBlock([new IrReturn(new IrConst(IrType.U32, 2))])));
    Assert.That(() => IrInterpreter.Call(module, "F", []), Throws.InstanceOf<AlternativeMismatchException>().With.Message.Contains("returns 1"));
  }

  [Test]
  public void Interpreter_FailsOnStatementsThatEndDifferently() {
    var module = Assigning(new IrAlternativeStmt(new IrBlock([Y(1)]), new IrBlock([new IrReturn(new IrConst(IrType.U32, 1))])));
    Assert.That(() => IrInterpreter.Call(module, "F", []), Throws.InstanceOf<AlternativeMismatchException>().With.Message.Contains("ends"));
  }

  [Test]
  public void Interpreter_FailsWhenOnlyOnePartTraps() {
    var trap = new IrBinary(IrBinaryOp.Divide, new IrConst(IrType.U32, 1), new IrConst(IrType.U32, 0));
    var module = Module(IrType.U32, new IrReturn(new IrAlternative(new IrConst(IrType.U32, 1), trap)));
    Assert.That(() => IrInterpreter.Call(module, "F", []), Throws.InstanceOf<AlternativeMismatchException>().With.Message.Contains("Exception"));
  }

  [Test]
  public void Interpreter_RunsOnlyTheChosenPartOfAnOriginalThatCalls() {
    var call = new IrCall("G", IrType.U32, []);
    var g = new IrFunction("G", true, IrType.U32, [], [], new IrBlock([new IrReturn(new IrConst(IrType.U32, 2))]));
    var expression = new IrModule("M", [new IrFunction("F", true, IrType.U32, [], [], new IrBlock([new IrReturn(new IrAlternative(new IrConst(IrType.U32, 1), call))])), g]);
    var statement = new IrModule("M", [new IrFunction("F", true, IrType.U32, [], [_y], new IrBlock([
      new IrDeclare(_y, new IrConst(IrType.U32, 0)),
      new IrAlternativeStmt(new IrBlock([Y(1)]), new IrBlock([new IrAssign(_y, call)])),
      new IrReturn(new IrLocalRef(_y))
    ])), g]);
    Assert.That(IrInterpreter.Call(expression, "F", []), Is.EqualTo(1u));
    Assert.That(IrInterpreter.Call(statement, "F", []), Is.EqualTo(1u));
  }

  private static IEnumerable<TestCaseData> Backends() {
    yield return new TestCaseData((Func<IrModule, IReadOnlyList<Diagnostic>>)(module => PerlEmitter.Check(module))).SetArgDisplayNames("Perl");
    yield return new TestCaseData((Func<IrModule, IReadOnlyList<Diagnostic>>)(module => JvmEmitter.Check(module))).SetArgDisplayNames("Jvm");
    yield return new TestCaseData((Func<IrModule, IReadOnlyList<Diagnostic>>)(module => KotlinEmitter.Check(module, KotlinProfile.Default))).SetArgDisplayNames("Kotlin");
    yield return new TestCaseData((Func<IrModule, IReadOnlyList<Diagnostic>>)(module => CppEmitter.Check(module))).SetArgDisplayNames("Cpp");
    yield return new TestCaseData((Func<IrModule, IReadOnlyList<Diagnostic>>)(module => GoEmitter.Check(module, GoProfile.Default))).SetArgDisplayNames("Go");
    yield return new TestCaseData((Func<IrModule, IReadOnlyList<Diagnostic>>)(module => MsilEmitter.Check(module))).SetArgDisplayNames("Msil");
    yield return new TestCaseData((Func<IrModule, IReadOnlyList<Diagnostic>>)(module => RustEmitter.Check(module, RustProfile.Default))).SetArgDisplayNames("Rust");
    yield return new TestCaseData((Func<IrModule, IReadOnlyList<Diagnostic>>)(module => PythonEmitter.Check(module, PythonProfile.Default))).SetArgDisplayNames("Python");
    yield return new TestCaseData((Func<IrModule, IReadOnlyList<Diagnostic>>)(module => VBScriptEmitter.Check(module))).SetArgDisplayNames("VBScript");
    yield return new TestCaseData((Func<IrModule, IReadOnlyList<Diagnostic>>)(module => VisualBasicEmitter.Check(module, VisualBasicProfile.Default))).SetArgDisplayNames("VisualBasic");
    yield return new TestCaseData((Func<IrModule, IReadOnlyList<Diagnostic>>)(module => PowerBasicEmitter.Check(module, PowerBasicProfile.Default))).SetArgDisplayNames("PowerBasic");
    yield return new TestCaseData((Func<IrModule, IReadOnlyList<Diagnostic>>)(module => JavaScriptEmitter.Check(module, JavaScriptProfile.Default))).SetArgDisplayNames("JavaScript");
    yield return new TestCaseData((Func<IrModule, IReadOnlyList<Diagnostic>>)(module => BatchEmitter.Check(module))).SetArgDisplayNames("Batch");
    yield return new TestCaseData((Func<IrModule, IReadOnlyList<Diagnostic>>)(module => DosBatchEmitter.Check(module))).SetArgDisplayNames("DosBatch");
  }

  [TestCaseSource(nameof(Backends))]
  public void EveryBackend_RefusesALeftoverAlternative(Func<IrModule, IReadOnlyList<Diagnostic>> check) {
    var module = Assigning(new IrAlternativeStmt(new IrBlock([Y(1)]), new IrBlock([Y(1)])));
    Assert.That(check(module).Select(problem => problem.Code), Is.EqualTo(new[] { "PLY0102" }));
    Assert.That(check(IrAlternatives.Chosen(module)).Select(problem => problem.Code), Has.No.Member("PLY0102"));
  }

}
