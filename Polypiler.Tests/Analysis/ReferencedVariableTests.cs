using System.Linq;
using System.Numerics;
using NUnit.Framework;
using Polypiler.Core.Analysis;
using Polypiler.Core.Analysis.Congruence;
using Polypiler.Core.Analysis.Constant;
using Polypiler.Core.Analysis.Dataflow;
using Polypiler.Core.Analysis.KnownBits;
using Polypiler.Core.Analysis.Range;
using Polypiler.Core.IR;
using static Polypiler.Tests.Analysis.AnalysisIr;
using Harness = Polypiler.Tests.Backends.Cpp.CppTestHarness;

namespace Polypiler.Tests.Analysis;

/// <summary>A variable whose reference a function passes or binds has no fact: a call or a write through the reference changes it where no assignment of it stands (ADR 0013).</summary>
[TestFixture]
public sealed class ReferencedVariableTests {

  private const string Callees = """
    static void Set(ref int p) { p = -3; }
    static void Give(out int p) { p = -3; }
    static int Read(in int p) { return p; }
    """;

  /// <summary>The function of a snippet and the point in front of its last statement, which returns.</summary>
  private static (IrFunction Function, ProgramPoint Return) Before(string body) {
    var function = Imported(Callees + " public static int G(int k) { " + body + " }", "G");
    Assert.That(function.Body.Statements[^1], Is.InstanceOf<IrReturn>());
    return (function, new ProgramPoint(function.Body, function.Body.Statements.Count - 1));
  }

  private static IrLocal Variable(IrFunction function, string name) => function.Parameters.Concat(function.Locals).Single(local => local.Name == name);

  [TestCase("int x = 0; Set(ref x); return x / 2;", TestName = "Range_OfAVariablePassedRef_IsItsType")]
  [TestCase("int x = 0; Give(out x); return x / 2;", TestName = "Range_OfAVariablePassedOut_IsItsType")]
  [TestCase("int x = 0; Read(in x); return x / 2;", TestName = "Range_OfAVariablePassedIn_IsItsType")]
  [TestCase("int x = 0; if (k > 0) { Set(ref x); } return x / 2;", TestName = "Range_OfAVariablePassedInABranch_IsItsType")]
  [TestCase("int x = 0; while (k > 0) { Set(ref x); k = k - 1; } return x / 2;", TestName = "Range_OfAVariablePassedInALoop_IsItsType")]
  public void Range_OfAReferencedVariable_IsItsType(string body) {
    var (function, point) = Before(body);
    Assert.That(new RangeAnalysis(function).At(R(Variable(function, "x")), point), Is.EqualTo(new ValueRange(int.MinValue, int.MaxValue)));
  }

  [Test]
  public void Range_OfAVariableAReferenceLocalNames_IsItsType() {
    var reference = new IrLocal("r", IrType.U32) { Mode = IrLocalMode.Ref };
    var function = Function([], new IrDeclare(X, K(0)), new IrDeclare(reference, new IrRef(R(X))), new IrRefStore(reference, K(9)), new IrReturn(R(X)));
    Assert.That(new RangeAnalysis(function).At(R(X), new ProgramPoint(function.Body, 3)), Is.EqualTo(new ValueRange(0, uint.MaxValue)));
  }

  [Test]
  public void Range_InFrontOfTheCall_IsTheTypeToo() {
    var (function, _) = Before("int x = 0; Set(ref x); return x / 2;");
    var call = function.Body.Statements.TakeWhile(statement => statement is not IrExprStmt).Count();
    Assert.That(new RangeAnalysis(function).At(R(Variable(function, "x")), new ProgramPoint(function.Body, call)), Is.EqualTo(new ValueRange(int.MinValue, int.MaxValue)));
  }

  [TestCase("int y = 0; int x = 0; Set(ref x); return x + y;", TestName = "Range_OfAVariableBesideAReferencedOne_IsKept")]
  [TestCase("int y = 0; int[] a = new int[1]; Set(ref a[0]); return a[0] + y;", TestName = "Range_OfAVariableBesideAReferencedElement_IsKept")]
  public void Range_OfAnotherVariable_IsKept(string body) {
    var (function, point) = Before(body);
    Assert.That(new RangeAnalysis(function).At(R(Variable(function, "y")), point), Is.EqualTo(new ValueRange(0, 0)));
  }

  [Test]
  public void EveryOtherAnalysis_KnowsNothingOfAReferencedVariable() {
    var (function, point) = Before("int y = 8; int x = 8; Set(ref x); return x + y;");
    var (x, y) = (R(Variable(function, "x")), R(Variable(function, "y")));
    Assert.Multiple(() => {
      Assert.That(new ConstantAnalysis(function).At(x, point).IsConstant, Is.False);
      Assert.That(new ConstantAnalysis(function).At(y, point), Is.EqualTo(ConstantFact.Of(8)));
      Assert.That(new KnownBitsAnalysis(function).At(x, point).IsUnknown, Is.True);
      Assert.That(new KnownBitsAnalysis(function).At(y, point).IsConstant, Is.True);
      Assert.That(new CongruenceAnalysis(function).At(x, point).IsUnknown, Is.True);
      Assert.That(new CongruenceAnalysis(function).At(y, point), Is.EqualTo(Congruence.Constant(new BigInteger(8))));
    });
  }

  [Test]
  public void Range_OfAPassedFieldOfAStruct_IsItsType() {
    var function = Harness.ImportCSharp("public struct Pair { public int X; } public static class C { " + Callees + " public static int G() { var p = new Pair(); p.X = 0; Set(ref p.X); return p.X; } }").Functions.Single(candidate => candidate.Name == "G");
    var result = (IrReturn)function.Body.Statements[^1];
    Assert.That(new RangeAnalysis(function).At(result.Value!, new ProgramPoint(function.Body, function.Body.Statements.Count - 1)), Is.EqualTo(new ValueRange(int.MinValue, int.MaxValue)));
  }

}
