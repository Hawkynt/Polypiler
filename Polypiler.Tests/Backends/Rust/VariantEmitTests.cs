using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.Rust;
using Polypiler.Core.Backends.Rust.Printing;
using Polypiler.Core.Backends.Rust.Syntax;
using Polypiler.Core.IR;
using Polypiler.Core.Optimize;
using static Polypiler.Backends.Testing.RustVariantCases;

namespace Polypiler.Tests.Backends.Rust;

/// <summary>
/// The dynamic type as the Rust backend writes it (#4757): an enum of the kinds the module uses, a test of a kind as
/// <c>matches!</c>, a payload read through a method that gives an <c>Option</c>, a parameter only read as a borrow. What the
/// crates compute the pinned toolchain decides (<c>RustVariantTests</c>).
/// </summary>
[TestFixture]
public sealed class VariantEmitTests {

  private static readonly IrLocal _v = L("v", IrType.Variant);
  private static readonly IrType _items = IrType.Array(IrType.Variant);

  private static string Emitted(IrModule module, string profile = "rust2024") {
    Assert.That(IrVerifier.Verify(module).Select(problem => problem.Message), Is.Empty);
    return RustCrates.ModuleText(RustCrates.Emit(module, RustProfile.All.Single(candidate => candidate.Name == profile), level: OptimizationLevel.None));
  }

  private static string Emitted(params IrFunction[] functions) => Emitted(new IrModule("M", functions));

  private static IEnumerable<string> Problems(IrModule module) => RustCrates.Check(module).Select(problem => problem.ToString());

  private static IrFunction Gives(IrType type, IrExpr value, params IrLocal[] parameters) => Function("F", true, type, parameters, new IrReturn(value));

  [Test]
  public void TheEnum_HasTheKindsTheModuleUses() {
    Assert.That(Emitted(Gives(IrType.Variant, R(_v), _v)), Does.Contain("""
      #[derive(Clone, Debug, PartialEq)]
      pub enum PlyVariant {
          Empty,
          Null,
      }
      """.ReplaceLineEndings("\n")).And.Contain("pub fn f(v: &PlyVariant) -> PlyVariant {\n    v.clone()\n}").And.Not.Contain("impl PlyVariant"));
    var every = Emitted(Kinds());
    foreach (var tag in Written)
      Assert.That(every, Does.Match($@"\n    {tag}(\(.+\))?,\n"));
  }

  [Test]
  public void AKind_IsTestedByName() {
    var text = Emitted(Gives(IrType.Bool, AreEqual(new IrVariantTagOf(R(_v)), I(5)), _v));
    Assert.That(text, Does.Contain("matches!(v, PlyVariant::F64(_))").And.Contain("    F64(f64),").And.Not.Contain("fn tag"));
    Assert.That(Emitted(Gives(IrType.Bool, new IrBinary(IrBinaryOp.NotEqual, new IrVariantTagOf(R(_v)), I(256)), _v)), Does.Contain("!matches!(v, PlyVariant::Undefined)"));
  }

  /// <summary>Boundary: the macro is of Rust 1.42, and a tag that is no kind of the crate's stays a number.</summary>
  [Test]
  public void AKindWithoutAName_IsTestedByItsNumber() {
    var number = Gives(IrType.Bool, AreEqual(new IrVariantTagOf(R(_v)), I(5)), _v);
    Assert.That(Emitted(new IrModule("M", [number]), "rust2018"), Does.Contain("v.tag() == 5").And.Contain("PlyVariant::F64(_) => 5,").And.Not.Contain("matches!"));
    var made = Function("Made", false, IrType.Variant, [], new IrReturn(Number(1)));
    foreach (var tag in new[] { (int)IrVariantTag.Map, 99 })
      Assert.That(Emitted(made, Gives(IrType.Bool, AreEqual(new IrVariantTagOf(new IrCall("Made", IrType.Variant, [])), I(tag)))), Does.Contain($"made().tag() == {tag}"));
  }

  [Test]
  public void APayload_IsReadThroughAnOption() {
    Assert.That(Emitted(Gives(IrType.F64, new IrVariantValue(R(_v), IrVariantTag.F64), _v)),
      Does.Contain("v.as_f64().expect(\"InvalidCast\")").And.Contain("pub fn as_f64(&self) -> Option<f64> {").And.Contain("PlyVariant::F64(value) => Some(*value),"));
    Assert.That(Emitted(Gives(IrType.String, new IrVariantValue(R(_v), IrVariantTag.String), _v)),
      Does.Contain("as_string(&self) -> Option<&[u16]>").And.Contain("v.as_string().expect(\"InvalidCast\").to_vec()"));
  }

  [Test]
  public void AParameterThatIsAssigned_IsACopy() {
    var text = Emitted(
      Function("Next", false, IrType.Variant, [_v], new IrAssign(_v, Number(1)), new IrReturn(R(_v))),
      Function("F", true, IrType.Variant, [_v], new IrReturn(new IrCall("Next", IrType.Variant, [R(_v)]))));
    Assert.That(text, Does.Contain("fn next(v: PlyVariant) -> PlyVariant {").And.Contain("next(v.clone())"));
  }

  [Test]
  public void ANewElement_IsEmpty()
    => Assert.That(Emitted(Gives(_items, new IrNewArray(_items, I(2)))), Does.Contain("vec![PlyVariant::Empty; 2]"));

  private static IEnumerable<TestCaseData> Fresh() {
    var (w, n) = (L("w", IrType.Variant), L("n", IrType.I32));
    IrStmt Give() => new IrAssign(w, Number(1));
    IrStmt If(IrExpr condition, IrStmt then, IrStmt? otherwise = null) => new IrIf(condition, Block(then), otherwise is null ? null : Block(otherwise));
    var positive = AreEqual(R(n), I(1));
    TestCaseData Case(string name, bool empty, params IrStmt[] body)
      => new TestCaseData(Function("F", true, IrType.I32, [n], [new IrDeclare(w, null), .. body, new IrReturn(new IrVariantTagOf(R(w)))]), empty).SetArgDisplayNames(name);
    yield return Case("read at once", true);
    yield return Case("given on one path", true, If(positive, Give()));
    yield return Case("given on both paths", false, If(positive, Give(), Give()));
    yield return Case("given in a block", false, Block(Give()));
    yield return Case("given by what it is", true, new IrAssign(w, new IrConditional(positive, R(w), Number(2))));
    yield return Case("given in a loop", true, new IrWhile(positive, Block(Give(), new IrAssign(n, I(0)))));
    yield return Case("asked by a condition", true, If(AreEqual(new IrVariantTagOf(R(w)), I(0)), Give(), Give()));
  }

  [TestCaseSource(nameof(Fresh))]
  public void AVariableWithoutAValue_IsEmptyWhereItIsReadFirst(IrFunction function, bool empty)
    => Assert.That(Emitted(function), empty ? Does.Match("let (mut )?w: PlyVariant = PlyVariant::Empty;") : Does.Not.Contain("= PlyVariant::Empty;"));

  /// <summary>An element of the array the call writes is a copy made before it.</summary>
  [Test]
  public void AnElement_IsLentInPlace_UnlessTheCallWrites() {
    var text = Emitted(Places());
    Assert.That(text, Does.Contain("= items[which as usize].clone();").And.Contain("put(&mut items, &argument1)").And.Contain("kind(&items[0])"));
  }

  [TestCase(IrVariantTag.Object), TestCase(IrVariantTag.Decimal), TestCase(IrVariantTag.Sequence), TestCase(IrVariantTag.Map), TestCase(IrVariantTag.Function)]
  public void AKindWithoutAForm_IsRefusedByName(IrVariantTag tag) {
    var type = IrVariants.PayloadType(tag)!;
    var held = L("held", type);
    var refusal = $"a dynamic value of the tag {tag}";
    Assert.That(Problems(new IrModule("M", [Gives(IrType.Variant, new IrVariantOf(tag, R(held)), held)])), Has.Some.Contains("PLY1550").And.Some.Contains(refusal));
    Assert.That(Problems(new IrModule("M", [Gives(type, new IrVariantValue(R(_v), tag), _v)])), Has.Some.Contains("PLY1550").And.Some.Contains(refusal));
  }

  /// <summary>A string that may be null stays one in the value; one the module has just found not to be null is the string.</summary>
  [Test]
  public void AStringThatMayBeNull_IsAnOption_UnlessItWasTested() {
    var text = Emitted(Texts());
    Assert.That(text, Does.Contain("    String(Option<Vec<u16>>),").And.Contain("as_string(&self) -> Option<&Option<Vec<u16>>>"));

    var (s, t) = (L("s", IrType.String), L("t", IrType.String));
    IrExpr Chosen(IrExpr asked, IrLocal held) => new IrConditional(new IrIsNull(asked), Missing(IrVariantTag.Null), new IrVariantOf(IrVariantTag.String, R(held)));
    Assert.That(Emitted(Gives(IrType.Variant, Chosen(R(s), s), s)), Does.Contain("    String(Vec<u16>),"));
    Assert.That(Emitted(Function("F", true, IrType.Variant, [s], new IrDeclare(t, null), new IrReturn(Chosen(new IrBind(t, R(s)), t)))), Does.Contain("    String(Vec<u16>),"));
    Assert.That(Emitted(Gives(IrType.Variant, Chosen(R(s), t), s, t), Gives(IrType.Bool, new IrIsNull(R(t)), t) with { Name = "G" }), Does.Contain("    String(Vec<u16>),"));
    Assert.That(Emitted(Function("F", true, IrType.Variant, [s, t], new IrExprStmt(new IrIsNull(R(t))), new IrReturn(Chosen(R(s), t)))), Does.Contain("    String(Option<Vec<u16>>),"));
  }

  [Test]
  public void ANumberOfAText_IsItsHelper()
    => Assert.That(Emitted(Gives(IrType.F64, new IrIntrinsic(IrIntrinsicOp.ParseNumberEcma, IrType.F64, [R(L("s", IrType.String))]), L("s", IrType.String))), Does.Contain("    ply_parse_number_ecma(s)\n").And.Contain("fn ply_parse_int_ecma("));

  [Test]
  public void ACopyIntoAnArray_IsRefusedByName() {
    var (a, b) = (L("a", _items), L("b", _items));
    var copy = new IrIntrinsic(IrIntrinsicOp.ArrayCopy, IrType.Void, [R(a), I(0), R(b), I(0), I(1)]);
    Assert.That(Problems(new IrModule("M", [Function("F", true, IrType.Void, [a, b], new IrExprStmt(copy))])), Has.Some.Contains("PLY1550").And.Some.Contains("a copy into an array of dynamic values"));
  }

  [Test]
  public void AModuleWithoutTheType_HasNoneOfIt() => Assert.That(Emitted(Gives(IrType.I32, I(1))), Does.Not.Contain("PlyVariant"));

  /// <summary>A function placed in a module of its own stays beside the enum it names.</summary>
  [Test]
  public void TheEnum_StaysWithTheFunctionsThatNameIt() {
    var module = new IrModule("M", [Gives(IrType.Variant, R(_v), _v)]);
    var files = RustCrates.Emit(module, options: RustEmitOptions.Default with { Modules = new Dictionary<string, string> { ["F"] = "other" } });
    Assert.That(files.Where(file => file.Content.Contains("PlyVariant", System.StringComparison.Ordinal)).Select(file => file.Path), Is.EqualTo(new[] { "src/m.rs" }));
  }

  [Test]
  public void TheReader_ReadsWhatAVariantHolds() {
    const string source = "pub enum Value {\n    None,\n    Text(Vec<u16>),\n}\n";
    Assert.That(RustPrinter.Print(RustSyntaxReader.Read(source)), Is.EqualTo(source));
  }

}
