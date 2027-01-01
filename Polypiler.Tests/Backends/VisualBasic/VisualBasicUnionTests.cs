using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.VisualBasic;
using Polypiler.Core.Backends.VisualBasic.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Backends.VisualBasic;

/// <summary>
/// The closed tagged unions in classic Visual Basic (#1604, step 2): a union is a <c>Variant</c> that
/// holds the member's value in the subtype of its type, its tag read by <c>VarType</c> in a helper, an
/// untested payload of another member run-time error 13. What LibreOffice runs of it is checked in the
/// acceptance tests; here the text, the shape and every refusal.
/// </summary>
[TestFixture]
public sealed class VisualBasicUnionTests {

  private static IrModule Module() => UnionCases.ScalarModule();

  private static string Emitted(IrModule module, VisualBasicProfile? profile = null) {
    var problems = VisualBasicEmitter.Check(module, profile ?? VisualBasicProfile.Default);
    Assert.That(problems, Is.Empty, string.Join("\n", problems));
    return VisualBasicEmitter.Emit(module, profile ?? VisualBasicProfile.Default).Single().Content;
  }

  private static string[] Problems(IrModule module, VisualBasicProfile? profile = null, VisualBasicCapabilities? table = null)
    => [.. VisualBasicEmitter.Check(module, profile ?? VisualBasicProfile.Default, table).Select(problem => problem.Message)];

  private static IrModule Tagged(IrType union) {
    var u = new IrLocal("u", union);
    return new IrModule("M", [new IrFunction("F", true, IrType.I32, [u], [], new IrBlock([new IrReturn(new IrUnionTagOf(new IrLocalRef(u)))]))]);
  }

  /// <summary>A new Variant array starts Empty, no member of a union (#3015): classic Visual Basic refuses a new array of a union by name.</summary>
  [Test]
  public void ANewArrayOfAUnion_IsRefusedByName()
    => Assert.That(Problems(FreshUnionCases.Module()), Has.Some.Contains("a new array of the union"));

  [Test]
  public void AUnion_IsAVariantReadByVarType() {
    var text = Emitted(Module());
    Assert.Multiple(() => {
      Assert.That(text, Does.Contain("As Variant"));
      Assert.That(text, Does.Contain("Make = CLng(7)").And.Contain("Make = \"a\""), "a member in the subtype of its type");
      Assert.That(text, Does.Contain("Pick = CBool(True)").And.Contain("Pick = CDbl(2.5)"));
      Assert.That(text, Does.Contain("Private Function PlyUnionTag1(ByVal v As Variant) As Long").And.Contain("Select Case VarType(v)"));
      Assert.That(text, Does.Contain("Err.Raise 13"), "an untested payload of another member");
      Assert.That(text, Does.Contain("Private Function PlyUnionEquals1(ByVal a As Variant, ByVal b As Variant) As Boolean").And.Contain("If VarType(a) = VarType(b) Then"));
      Assert.That(text, Does.Contain("Not PlyUnionEquals1("), "<> is the negated equality");
    });
  }

  /// <summary>The pipeline of <c>translate</c>, optimizer and legalizer first, writes the cases as well.</summary>
  [Test]
  public void TheCases_TranslateAsTranslateDoes() {
    var translation = VisualBasicFixtures.Translate(Module());
    Assert.That(translation.Problems, Is.Empty);
    Assert.That(translation.Source, Does.Contain("Select Case VarType(v)"));
  }

  /// <summary>The tested payload is read without the test of its subtype.</summary>
  [Test]
  public void ATestedPayload_IsReadWithoutTheTest() {
    var tested = Module() with { Functions = [.. Module().Functions.Where(function => function.Name is "Make" or "Tested")] };
    var text = Emitted(tested);
    Assert.That(text, Does.Contain("CStr(u)").And.Not.Contain("Err.Raise 13"));
  }

  [TestCaseSource(typeof(VisualBasicProfile), nameof(VisualBasicProfile.All))]
  public void TheCases_ParseBackInEveryProfile(VisualBasicProfile profile) {
    var tree = VisualBasicEmitter.Build(Module(), profile, FloatMode.Accurate, null, Polypiler.Core.Optimize.Target.TargetPassOptions.Default).Tree;
    var text = VisualBasicEmitter.Emit(Module(), profile).Single().Content;
    Assert.That(VbSyntaxRewriter.Shape(VbSyntaxReader.ReadModule(text)), Is.EqualTo(VbSyntaxRewriter.Shape(tree)));
  }

  /// <summary>Members a Variant holds in one subtype, an Integer for both or a Long for both, are not told apart by VarType.</summary>
  [TestCase("i8", "i16")]
  [TestCase("u16", "i32")]
  [TestCase("i32", "u32")]
  public void MembersOfOneSubtype_AreRefused(string first, string second) {
    IrType Named(string name) => name switch { "i8" => IrType.I8, "i16" => IrType.I16, "u16" => IrType.U16, "i32" => IrType.I32, _ => IrType.U32 };
    var union = IrType.Union(Named(first), Named(second));
    Assert.That(Problems(Tagged(union)), Has.Some.Contains($"the union '{union}' has members a Visual Basic Variant holds in one subtype"));
  }

  /// <summary>A struct, an optional or an object is not a value a Variant of a standard module holds; each is refused by name.</summary>
  [Test]
  public void AMemberThatIsNoValueOfAVariant_IsRefusedByName() {
    foreach (var member in new[] { IrType.Struct(UnionCases.Point), IrType.Optional(IrType.I32), IrType.Object(UnionCases.Box) }) {
      var union = IrType.Union(member, IrType.String);
      var tagged = Tagged(union);
      var module = tagged with { Functions = [UnionCases.BoxConstructor(), .. tagged.Functions], Types = [UnionCases.Point, UnionCases.Box] };
      Assert.That(Problems(module), Has.Some.Contains($"the member '{member}' of the union '{union}' is not a value a Visual Basic Variant holds"), member.ToString());
    }
  }

  /// <summary>A struct member made and read is refused once, by the member, and nothing else of the function is.</summary>
  [Test]
  public void AStructMemberMadeAndRead_IsRefusedByTheMember() {
    var point = IrType.Struct(UnionCases.Point);
    var union = IrType.Union(point, IrType.String);
    var made = new IrUnionOf(union, 0, new IrStructDefault(point));
    var module = new IrModule("M", [new IrFunction("F", true, IrType.I32, [], [], new IrBlock([new IrReturn(new IrFieldLoad(new IrUnionValue(made, 0), UnionCases.Point.Fields[0]))]))]) { Types = [UnionCases.Point] };
    Assert.That(Problems(module), Is.EqualTo(new[] { $"the member '{point}' of the union '{union}' is not a value a Visual Basic Variant holds in profile 'visualbasic/vba7' (function 'F')" }));
  }

  /// <summary>A 64-bit member is a LongLong, which only VBA 7 on a 64-bit host has.</summary>
  [Test]
  public void ALongMember_NeedsLongLong() {
    var union = IrType.Union(IrType.I64, IrType.String);
    Assert.That(Problems(Tagged(union)), Has.Some.Contains("needs LongLong"));
    Assert.That(Emitted(Tagged(union), VisualBasicProfile.Vba7x64), Does.Contain("Case 20"));
  }

  /// <summary>A table without the union as a Variant refuses the union by name.</summary>
  [Test]
  public void ATableWithoutTheVariantUnion_RefusesIt() {
    var table = new VisualBasicCapabilities(VisualBasicCapabilities.Standard.Entries.Where(entry => entry.Name != VisualBasicCapabilities.UnionVariant).Append(new(VisualBasicCapabilities.UnionVariant, [])));
    Assert.That(Problems(Module(), null, table), Has.Some.Contains($"the union '{UnionCases.NumberOrText}' has no Visual Basic representation"));
  }

}
