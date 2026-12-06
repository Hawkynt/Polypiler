using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Analysis.Dynamic;
using Polypiler.Core.Frontends.VisualBasic;
using Polypiler.Core.IR;
using Polypiler.Core.Optimize.Specialize;

namespace Polypiler.Tests.Analysis.Dynamic;

/// <summary>
/// Small sets of proven types become closed unions (#1589, ADR 0300 level 5): a local every read of
/// which sees one of two to four exact types, and every value assigned it one of them, is the union of
/// #1582; its assignments make the member, its reads box the member they find by the tag. Visual Basic
/// modules lowered dynamic are typed by the rewrite with unions on, and compute what the default
/// import computes.
/// </summary>
[TestFixture]
public sealed class UnionInferenceTests {

  private static readonly DeDynamicizeOptions Unions = DeDynamicizeOptions.Default with { Unions = true };

  private static IrModule Import(string source, VisualBasicInference inference = VisualBasicInference.Dynamic) {
    var result = VisualBasicFrontend.Import("Test.bas", source, new VisualBasicImportOptions { Inference = inference });
    Assert.That(result.Diagnostics, Is.Empty, string.Join("\n", result.Diagnostics));
    return result.Module!;
  }

  private static DeDynamicizeResult Typed(string source, DeDynamicizeOptions? options = null) {
    var result = DeDynamicize.Analyse(Import(source), VisualBasicFrontend.Semantics, options ?? Unions);
    Assert.That(IrVerifier.Verify(result.Module), Is.Empty);
    return result;
  }

  private static IrType TypeOf(IrModule module, string local) => module.Functions.Single(function => function.Name == "F").Locals.Single(candidate => candidate.Name == local).Type;

  private static void SameResults(string source, IrModule typed, params object[][] calls) {
    var plain = Import(source, VisualBasicInference.Framework);
    foreach (var arguments in calls)
      Assert.That(IrInterpreter.Call(typed, "F", arguments), Is.EqualTo(IrInterpreter.Call(plain, "F", arguments)), string.Join(", ", arguments));
  }

  private static IEnumerable<IrStmt> Statements(IrStmt statement) => [statement, .. IrTree.Blocks(statement).SelectMany(block => block.Statements.SelectMany(Statements))];

  private const string TwoKinds = "Public Function F(ByVal c As Boolean)\nDim v\nIf c Then\nv = 1\nElse\nv = \"a\"\nEnd If\nF = v\nEnd Function\n";

  [Test]
  public void ANumberOrAString_IsAUnion() {
    var result = Typed(TwoKinds);
    Assert.That(TypeOf(result.Module, "v").ToString(), Is.EqualTo("union<i16, str>"));
    var body = IrTree.Nodes(result.Module.Functions.Single(function => function.Name == "F").Body).ToList();
    Assert.That(body.OfType<IrUnionOf>().Select(made => made.Member), Is.EquivalentTo(new[] { 0, 1 }));
    Assert.That(body.OfType<IrUnionValue>(), Has.All.Matches<IrUnionValue>(value => value.IsTested));
    var place = result.Places.Single(candidate => candidate.Name == "v");
    Assert.That((place.Fact.IsStatic, place.Reason), Is.EqualTo((true, (string?)null)));
    SameResults(TwoKinds, result.Module, [true], [false]);
  }

  [Test]
  public void WithoutUnions_TheLocalStaysAVariant() {
    Assert.That(TypeOf(Typed(TwoKinds, DeDynamicizeOptions.Default).Module, "v"), Is.EqualTo(IrType.Variant));
    Assert.That(DeDynamicizeOptions.Default.Unions, Is.False);
  }

  [Test]
  public void FourKinds_AreAUnion_AFifthIsAVariant() {
    const string four = "Public Function F(ByVal n As Integer)\nDim v\nSelect Case n\nCase 1\nv = CInt(1)\nCase 2\nv = CLng(2)\nCase 3\nv = \"c\"\nCase Else\nv = True\nEnd Select\nF = v\nEnd Function\n";
    var typed = Typed(four).Module;
    Assert.That(TypeOf(typed, "v").ToString(), Is.EqualTo("union<bool, i16, i32, str>"));
    SameResults(four, typed, [(short)1], [(short)2], [(short)3], [(short)4]);
    var five = four.Replace("Case Else\nv = True", "Case 4\nv = True\nCase Else\nv = CDbl(5)");
    Assert.That(TypeOf(Typed(five).Module, "v"), Is.EqualTo(IrType.Variant));
  }

  [Test]
  public void TwoLogicalTypesOfOneRepresentation_AreAUnion() {
    const string source = "Public Function F(ByVal c As Boolean)\nDim v\nIf c Then\nv = CDbl(1)\nElse\nv = CDate(1)\nEnd If\nF = v\nEnd Function\n";
    var typed = Typed(source).Module;
    Assert.That(TypeOf(typed, "v").ToString(), Is.EqualTo("union<f64, f64'Date>"), "a Double and a Date are two logical types of the f64 (ADR 0011)");
    SameResults(source, typed, [true], [false]);
  }

  [Test]
  public void AValueThatIsItselfAUnion_MakesTheLocalThatUnion() {
    const string source = "Public Function F(ByVal c As Boolean)\nDim v, w\nIf c Then\nv = 1\nElse\nv = \"a\"\nEnd If\nw = v\nF = w\nEnd Function\n";
    var typed = Typed(source).Module;
    Assert.That(TypeOf(typed, "v").ToString(), Is.EqualTo("union<i16, str>"));
    Assert.That(TypeOf(typed, "w").ToString(), Is.EqualTo("union<i16, str>"), "assigned the union itself, not its box");
    Assert.That(Statements(typed.Functions.Single(function => function.Name == "F").Body).OfType<IrAssign>().Any(assign => assign is { Local.Name: "w", Value: IrLocalRef { Local.Name: "v" } }), Is.True);
    SameResults(source, typed, [true], [false]);
  }

  [Test]
  public void AValueOfAFewOfTheMembers_IsMadeTheWiderUnionByItsTag() {
    const string source = "Public Function F(ByVal n As Integer)\nDim v, w\nIf n = 1 Then\nv = 1\nElse\nv = \"a\"\nEnd If\nIf n = 3 Then\nw = True\nElse\nw = v\nEnd If\nF = w\nEnd Function\n";
    var typed = Typed(source).Module;
    Assert.That(TypeOf(typed, "w").ToString(), Is.EqualTo("union<bool, i16, str>"));
    SameResults(source, typed, [(short)1], [(short)2], [(short)3]);
  }

  private const string Results = "Private Function G(ByVal n As Integer)\nIf n = 1 Then\nG = 1\nElse\nG = \"a\"\nEnd If\nEnd Function\nPublic Function F(ByVal n As Integer)\nF = G(n)\nEnd Function\n";

  [Test]
  public void ANumberOrAStringResult_IsAUnion() {
    var result = Typed(Results);
    var functions = result.Module.Functions.ToDictionary(function => function.Name);
    Assert.That(functions["G"].ReturnType.ToString(), Is.EqualTo("union<i16, str>"));
    Assert.That(functions["F"].ReturnType, Is.EqualTo(IrType.Variant), "a public function keeps its signature");
    Assert.That(result.Places.Single(place => place is { Function: "G", Kind: DynamicPlaceKind.Result }).Fact.Type, Is.InstanceOf<DynamicUnion>());
    Assert.That(functions["F"].Locals.Select(local => local.Name), Has.None.StartsWith("union"), "the union goes into F's own union, with no temporary left behind (#1978)");
    SameResults(Results, result.Module, [(short)1], [(short)2]);
    Assert.That(Typed(Results, DeDynamicizeOptions.Default).Module.Functions.Single(function => function.Name == "G").ReturnType, Is.EqualTo(IrType.Variant));
  }

  [Test]
  public void AResultOfOneType_IsThatType() {
    const string source = "Private Function G(ByVal n As Integer)\nG = n + 1\nEnd Function\nPublic Function F(ByVal n As Integer)\nF = G(n)\nEnd Function\n";
    var typed = Typed(source).Module;
    Assert.That(typed.Functions.Single(function => function.Name == "G").ReturnType, Is.EqualTo(IrType.I16));
    SameResults(source, typed, [(short)1], [(short)-4]);
  }

  [Test]
  public void AResultOfFiveTypes_StaysAVariant() {
    const string source = "Private Function G(ByVal n As Integer)\nSelect Case n\nCase 1\nG = CInt(1)\nCase 2\nG = CLng(2)\nCase 3\nG = \"c\"\nCase 4\nG = True\nCase Else\nG = CDbl(5)\nEnd Select\nEnd Function\nPublic Function F(ByVal n As Integer)\nF = G(n)\nEnd Function\n";
    Assert.That(Typed(source).Module.Functions.Single(function => function.Name == "G").ReturnType, Is.EqualTo(IrType.Variant));
  }

  [Test]
  public void AParameterPassedAUnion_IsTheUnionInTheClone() {
    const string source = "Private Function H(ByVal x)\nH = x\nEnd Function\nPublic Function F(ByVal n As Integer)\nDim v\nIf n = 1 Then\nv = 1\nElse\nv = \"a\"\nEnd If\nF = H(v)\nEnd Function\n";
    var result = Typed(source);
    var clone = result.Module.Functions.Single(function => function.Name.StartsWith('H'));
    Assert.That(clone.Parameters.Single().Type.ToString(), Is.EqualTo("union<i16, str>"));
    Assert.That(clone.ReturnType.ToString(), Is.EqualTo("union<i16, str>"));
    Assert.That(result.Places.Single(place => place is { Kind: DynamicPlaceKind.Parameter, Name: "x" }).Fact.Type, Is.InstanceOf<DynamicUnion>());
    SameResults(source, result.Module, [(short)1], [(short)2]);
  }

  [Test]
  public void ClonesOfAUnionParameter_AreNamedAfterItsMembers() {
    const string source = "Private Function H(ByVal x)\nH = x\nEnd Function\nPublic Function F(ByVal n As Integer)\nDim v\nIf n = 1 Then\nv = 1\nElse\nv = \"a\"\nEnd If\nF = H(v) & H(2)\nEnd Function\n";
    var typed = Typed(source).Module;
    Assert.That(typed.Functions.Select(function => function.Name), Has.Some.EqualTo("H_Integer").And.Some.EqualTo("H_IntegerOrString"));
    SameResults(source, typed, [(short)1], [(short)2]);
  }

  [Test]
  public void AFunctionTheHostReaches_KeepsItsResult() {
    const string source = "Private Function G(ByVal n As Integer)\nIf n = 1 Then\nG = 1\nElse\nG = \"a\"\nEnd If\nEnd Function\nPrivate x\nPublic Function F(ByVal n As Integer)\nF = G(n)\nEnd Function\n";
    var module = Import(source);
    var g = module.Functions.Single(function => function.Name == "G");
    var reached = module with { Globals = [new IrGlobal("y", IrType.Variant, new IrCall("G", IrType.Variant, [new IrConst(IrType.I16, 1)]))] };
    var typed = DeDynamicize.Run(reached, VisualBasicFrontend.Semantics, Unions);
    Assert.That(typed.Functions.Single(function => function.Name == "G").ReturnType, Is.EqualTo(IrType.Variant), "a global's initializer calls it");
    Assert.That(g.ReturnType, Is.EqualTo(IrType.Variant));
  }

  [Test]
  public void AStoreNoReadSees_KeepsOnlyItsEffects() {
    const string source = "Public Function F(ByVal c As Boolean)\nDim v\nv = CDbl(2)\nIf c Then\nv = 1\nElse\nv = \"a\"\nEnd If\nF = v\nEnd Function\n";
    var typed = Typed(source).Module;
    Assert.That(TypeOf(typed, "v").ToString(), Is.EqualTo("union<i16, str>"));
    SameResults(source, typed, [true], [false]);
  }

  [Test]
  public void AUnionReadWhereItMayBeEmpty_StaysAVariant() {
    const string source = "Public Function F(ByVal n As Integer)\nDim v\nIf n = 1 Then v = 1\nIf n = 2 Then v = \"a\"\nF = v\nEnd Function\n";
    Assert.That(TypeOf(Typed(source).Module, "v"), Is.EqualTo(IrType.Variant));
  }

  [Test]
  public void TheTemporary_TakesANameNoLocalHas() {
    var source = Results.Replace("Public Function F(ByVal n As Integer)\nF = G(n)\n", "Public Function F(ByVal n As Integer)\nDim union1 As Integer\nunion1 = 2\nF = G(n) & union1\n");
    var typed = Typed(source).Module;
    Assert.That(typed.Functions.Single(function => function.Name == "F").Locals.Select(local => local.Name), Has.Some.EqualTo("union2"));
    SameResults(source, typed, [(short)1], [(short)2]);
  }

  [Test]
  public void AReturnNoPathReaches_ReturnsTheZeroOfTheFirstMember() {
    var n = new IrLocal("n", IrType.I32);
    IrExpr Boxed(IrVariantTag tag, IrExpr value) => new IrVariantOf(tag, value);
    var g = new IrFunction("G", false, IrType.Variant, [n], [], new IrBlock([
      new IrIf(new IrBinary(IrBinaryOp.Equal, new IrLocalRef(n), new IrConst(IrType.I32, 1)), new IrBlock([new IrReturn(Boxed(IrVariantTag.I16, new IrConst(IrType.I16, 1)))]), null),
      new IrReturn(Boxed(IrVariantTag.String, new IrStrConst("a"))),
      new IrReturn(Boxed(IrVariantTag.F64, new IrConst(IrType.F64, 0)))
    ]));
    var f = new IrFunction("F", true, IrType.Variant, [n], [], new IrBlock([new IrReturn(new IrCall("G", IrType.Variant, [new IrLocalRef(n)]))]));
    var module = new IrModule("M", [g, f]);
    var typed = DeDynamicize.Run(module, VisualBasicFrontend.Semantics, Unions);
    Assert.That(IrVerifier.Verify(typed), Is.Empty);
    var dead = (IrReturn)typed.Functions.Single(function => function.Name == "G").Body.Statements[^1];
    Assert.That(dead.Value, Is.EqualTo(new IrUnionOf(IrType.Union(IrType.I16, IrType.String), 0, new IrConst(IrType.I16, 0))));
    Assert.That(IrInterpreter.Call(typed, "F", [2]), Is.EqualTo(IrInterpreter.Call(module, "F", [2])));
  }

}
