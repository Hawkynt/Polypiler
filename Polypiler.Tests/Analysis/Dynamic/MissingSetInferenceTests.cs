using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Frontends.VisualBasic;
using Polypiler.Core.IR;
using Polypiler.Core.Optimize.Specialize;

namespace Polypiler.Tests.Analysis.Dynamic;

/// <summary>
/// A local of one exact type that may also hold Visual Basic's <c>Empty</c> or <c>Null</c> becomes an
/// optional of those missing values (#2029, step 2c) whatever the target: its assignments
/// make the value or the missing value, its reads box the variant the missing value or the value is.
/// Visual Basic modules lowered dynamic and typed so compute what the default import computes.
/// </summary>
[TestFixture]
public sealed class MissingSetInferenceTests {

  private static IrModule Import(string source, VisualBasicInference inference = VisualBasicInference.Dynamic) {
    var result = VisualBasicFrontend.Import("Test.bas", source, new VisualBasicImportOptions { Inference = inference });
    Assert.That(result.Diagnostics, Is.Empty, string.Join("\n", result.Diagnostics));
    return result.Module!;
  }

  private static DeDynamicizeResult Typed(string source, DeDynamicizeOptions? options = null) {
    var result = DeDynamicize.Analyse(Import(source), VisualBasicFrontend.Semantics, options ?? DeDynamicizeOptions.Default);
    Assert.That(IrVerifier.Verify(result.Module), Is.Empty);
    return result;
  }

  private static IrType TypeOf(IrModule module, string local) => module.Functions.Single(function => function.Name == "F").Locals.Single(candidate => candidate.Name == local).Type;

  private static void SameResults(string source, IrModule typed, params object[][] calls) {
    var plain = Import(source, VisualBasicInference.Framework);
    foreach (var arguments in calls)
      Assert.That(IrInterpreter.Call(typed, "F", arguments), Is.EqualTo(IrInterpreter.Call(plain, "F", arguments)), string.Join(", ", arguments));
  }

  [Test]
  public void AVariantParameter_LeavesTheLocalAnOptional() {
    const string source = "Public Function F(n)\nDim v\nIf n = 1 Then v = 5\nIf n = 2 Then v = Null\nF = v\nEnd Function\n";
    Assert.That(TypeOf(Typed(source).Module, "v"), Is.EqualTo(IrType.Optional(IrType.I16, IrMissing.Null | IrMissing.Empty)));
  }

  private const string EmptyOrNull = "Public Function F(ByVal n As Integer)\nDim v\nIf n = 1 Then v = 5\nIf n = 2 Then v = Null\nF = v\nEnd Function\n";

  [Test]
  public void ANumberEmptyAndNullReach_IsAnOptionalOfBoth() {
    var result = Typed(EmptyOrNull);
    var type = TypeOf(result.Module, "v");
    Assert.That((type.IsOptional, type.Underlying, type.Missing), Is.EqualTo((true, (IrType?)IrType.I16, IrMissing.Null | IrMissing.Empty)));
    var place = result.Places.Single(candidate => candidate.Name == "v");
    Assert.That((place.Fact.IsStatic, place.Reason), Is.EqualTo((true, (string?)null)));
    SameResults(EmptyOrNull, result.Module, [(short)1], [(short)2], [(short)3]);
  }

  [Test]
  public void ANumberOnlyEmptyReaches_IsAnOptionalOfEmpty() {
    const string source = "Public Function F(ByVal n As Integer)\nDim v\nIf n = 1 Then v = 5\nF = v\nEnd Function\n";
    var typed = Typed(source).Module;
    Assert.That(TypeOf(typed, "v"), Is.EqualTo(IrType.Optional(IrType.I16, IrMissing.Empty)));
    SameResults(source, typed, [(short)1], [(short)2]);
  }

  [Test]
  public void TheValueReadWhereItIsProven_IsTheValueTheOptionalHolds() {
    const string source = "Public Function F(ByVal n As Integer)\nDim v\nIf n > 0 Then v = n\nIf IsEmpty(v) Then\nF = -1\nElse\nF = v * 2\nEnd If\nEnd Function\n";
    var typed = Typed(source).Module;
    Assert.That(TypeOf(typed, "v"), Is.EqualTo(IrType.Optional(IrType.I16, IrMissing.Empty)));
    SameResults(source, typed, [(short)0], [(short)3]);
  }

  [Test]
  public void AnotherOptionalAssigned_IsCopied() {
    const string source = "Public Function F(ByVal n As Integer)\nDim v, w\nIf n = 1 Then v = 5\nIf n = 2 Then v = Null\nw = v\nF = w\nEnd Function\n";
    var typed = Typed(source).Module;
    Assert.That(TypeOf(typed, "w"), Is.EqualTo(IrType.Optional(IrType.I16, IrMissing.Null | IrMissing.Empty)));
    SameResults(source, typed, [(short)1], [(short)2], [(short)3]);
  }

  [Test]
  public void TwoKindsAndAMissingValue_StayAVariant() {
    const string source = "Public Function F(ByVal n As Integer)\nDim v\nIf n = 1 Then v = 5\nIf n = 2 Then v = \"a\"\nF = v\nEnd Function\n";
    Assert.That(TypeOf(Typed(source).Module, "v"), Is.EqualTo(IrType.Variant));
  }

  [Test]
  public void AStringAndEmpty_StaysAVariant() {
    const string source = "Public Function F(ByVal n As Integer)\nDim v\nIf n = 1 Then v = \"a\"\nF = v\nEnd Function\n";
    var result = Typed(source);
    Assert.That(TypeOf(result.Module, "v"), Is.EqualTo(IrType.Variant), "a string is no value an optional holds");
    Assert.That(result.Places.Single(place => place.Name == "v").Reason, Is.EqualTo("read where it may still be missing"));
  }

}
