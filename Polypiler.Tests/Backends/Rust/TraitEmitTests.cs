using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Backends.Rust;

/// <summary>
/// The signatures the methods of a trait share (#3656), the names of its overloads (#3185) and the text a maker hands a
/// constructor that may be given null (#4202).
/// </summary>
[TestFixture]
public sealed class TraitEmitTests {

  private static string Emitted(string source) => RustCrates.ModuleText(RustCrates.Emit(PrototypeFixture.Import("S.cs", source)));

  private static int Count(string text, string part) => text.Split(part).Length - 1;

  [Test]
  public void AResultOneImplementationGivesNull_IsAnOptionInTheTraitAndInEveryImplementation() {
    var text = Emitted(RustTraitCases.Nulls);
    // The trait's method and that of each struct.
    Assert.Multiple(() => {
      Assert.That(Count(text, "fn items(&self) -> Option<Vec<i32>>"), Is.EqualTo(3), text);
      Assert.That(Count(text, "fn name(&self, n: i32) -> Option<Vec<u16>>"), Is.EqualTo(3), text);
      Assert.That(Count(text, "fn next(&self) -> Option<Rc<Node>>"), Is.EqualTo(3), text);
    });
  }

  [Test]
  public void AnArgumentThatIsNullThroughTheTrait_IsAnOptionInEveryImplementation()
    => Assert.That(Count(Emitted(RustTraitCases.Nulls), "fn sum(&self, a: Option<&[i32]>, s: Option<Vec<u16>>, o: Option<Rc<Node>>) -> i32"), Is.EqualTo(3));

  [Test]
  public void AnInterfaceWithoutNull_KeepsItsPlainTypes() {
    var text = Emitted("public interface I { int[] P { get; } string N(string s); } "
      + "public class A : I { int[] _p = new int[] { 1 }; public int[] P => _p; public string N(string s) => s + \"a\"; } "
      + "public class B : I { int[] _p = new int[] { 2 }; public int[] P => _p; public string N(string s) => \"b\"; } "
      + "public static class S { public static int F(int n) { I i = new A(); if (n > 0) i = new B(); return i.P.Length + i.N(\"x\").Length; } }");
    Assert.That(Count(text, "fn p(&self) -> Vec<i32>"), Is.EqualTo(3), text);
    Assert.That(Count(text, "fn n(&self, s: &[u16]) -> Vec<u16>"), Is.EqualTo(3), text);
    Assert.That(text, Does.Not.Contain("Option<"));
  }

  [Test]
  public void TwoInterfacesOneMethodImplements_ShareWhatOneOfThemGives() {
    var text = Emitted("public interface I { int[] P(int n); } public interface J { int[] P(int n); } "
      + "public class A : I, J { public int[] P(int n) => new int[n]; } public class B : I { public int[] P(int n) => null; } public class C : J { public int[] P(int n) => new int[2]; } "
      + "public static class S { public static int F(int n) { I i = new A(); if (n > 0) i = new B(); J j = new C(); if (n > 1) j = new A(); var a = i.P(n); var b = j.P(n); return (a == null ? 9 : a.Length) + b.Length; } }");
    // I of A and B, J of A and C, and both traits.
    Assert.That(Count(text, "fn p(&self, n: i32) -> Option<Vec<i32>>"), Is.EqualTo(6), text);
  }

  [Test]
  public void OverloadsOfAnInterfaceAndOfABaseClass_HaveNamesOfTheirOwn() {
    var text = Emitted(RustTraitCases.Overloads);
    Assert.Multiple(() => {
      Assert.That(Count(text, "fn add(&self, b: u8)"), Is.EqualTo(2), text);
      Assert.That(Count(text, "fn add_2(&self, n: i32)"), Is.EqualTo(2), text);
      Assert.That(Count(text, "fn add_3(&self, a: i32, b: i32)"), Is.EqualTo(2), text);
      // The setter of Value and the method SetValue are one name in snake case.
      Assert.That(Count(text, "fn set_value(&self"), Is.EqualTo(2), text);
      Assert.That(Count(text, "fn set_value_2(&self"), Is.EqualTo(2), text);
      Assert.That(text, Does.Contain("ISum::add_2(&*s, a);"));
      // Line keeps the base class's body of the second overload.
      Assert.That(Count(text, "fn put(&self, a: i32) -> i32"), Is.EqualTo(3), text);
      Assert.That(Count(text, "fn put_2(&self, a: i32, b: i32) -> i32"), Is.EqualTo(2), text);
      Assert.That(text, Does.Contain("Shape::put_2("));
    });
  }

  [Test]
  public void AMakerWhoseCallersNeverGiveNull_HandsTheConstructorSomeOfItsText() {
    var text = Emitted(RustTraitCases.Constructors);
    Assert.That(text, Does.Contain("pub fn new(text: &[u16]) -> Rc<Self>"));
    Assert.That(text, Does.Contain("base_ctor(&*this, Some(text.to_vec()));"));
    // A maker a caller gives null takes the Option and hands it on.
    Assert.That(text, Does.Contain("pub fn new(text: Option<Vec<u16>>) -> Rc<Self>"));
    Assert.That(text, Does.Contain("item_ctor(&this, text);").Or.Contain("item_ctor(&*this, text);"));
  }

  [Test]
  public void AConstructorNothingGivesNull_TakesTheBorrowedText() {
    var text = Emitted(RustTraitCases.NeverNull);
    Assert.That(text, Does.Not.Contain("Option<"));
    Assert.That(Count(text, "pub fn new(text: &[u16]) -> Rc<Self>"), Is.EqualTo(2), text);
    Assert.That(text, Does.Not.Contain("Some("));
  }

}
