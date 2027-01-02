using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary>
/// Imports of types nested in a class by their full name (#4320): <c>import p.q.Outer.Inner</c> makes <c>Inner</c> name
/// <c>Outer.Inner</c>, at any depth, for an enum class, a class and an object, in its own file and before what the top of the
/// files declares. The outcomes are those of <c>kotlinc</c> 2.4.21.
/// </summary>
[TestFixture]
public sealed class KotlinNestedImportsTests {

  private const string Outer = "package p.q\n\nclass Outer {\n  enum class Inner { A, B }\n  class Box(val v: Int) { class Deep(val w: Int) }\n  object Single { const val K = 7 }\n}\n";

  private const string Main = "package p.q\n\nimport p.q.Outer.Inner\nimport p.q.Outer.Box\nimport p.q.Outer.Box.Deep\nimport p.q.Outer.Single\n\nfun f(): String = \"${Inner.B.name} ${Inner.values().size} ${Box(3).v} ${Deep(4).w} ${Single.K} ${Outer.Inner.A.name} ${listOf<Inner>(Inner.A).size}\"\n";

  private const string Expected = "B 2 3 4 7 A 1";

  private static IrModule Checked(KotlinImportResult result) => result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));

  private static IrModule OneFile() => Checked(KotlinFrontend.Import("Snippet.kt", "package p.q\n\nimport p.q.Outer.Inner\nimport p.q.Outer.Box\nimport p.q.Outer.Box.Deep\nimport p.q.Outer.Single\n\nclass Outer {\n  enum class Inner { A, B }\n  class Box(val v: Int) { class Deep(val w: Int) }\n  object Single { const val K = 7 }\n}\n\n\nfun f(): String = \"${Inner.B.name} ${Inner.values().size} ${Box(3).v} ${Deep(4).w} ${Single.K} ${Outer.Inner.A.name} ${listOf<Inner>(Inner.A).size}\"\n"));

  // An enum class, its values, a class, one nested in it, an object, the old name, a type argument.
  [Test]
  public void ImportedNestedTypes_AreFoundByTheirSimpleNames()
    => Assert.That(PrototypeFixture.InterpretedOutcome(OneFile(), new PrototypeCall("f", [])), Is.EqualTo(Expected));

  [Test]
  public void TheDeclarationInAnotherFile_IsFoundAsWell() {
    var module = Checked(KotlinFrontend.Import([new KotlinSource("Outer.kt", Outer), new KotlinSource("Main.kt", Main)]));
    Assert.That(PrototypeFixture.InterpretedOutcome(module, new PrototypeCall("f", [])), Is.EqualTo(Expected));
  }

  [Test]
  public void AnImportOfNothingDeclared_ChangesNothing()
    => Assert.That(KotlinFrontend.Import("Snippet.kt", "import p.q.Missing.Inner\nfun f(): Int = Inner.size").Module, Is.Null);

  [Test]
  public void InCSharp_ImportedNestedTypesAreFound() {
    var text = LegalizedCSharp.Emit(OneFile(), CSharpProfile.Default)[0].Content;
    Assert.That(GeneratedCSharp.Compile(text, false).Method("f").Invoke(null, []), Is.EqualTo(Expected));
  }

  /// <summary>Two classes that nest types of the same names, declared in a file of their own.</summary>
  private const string Types = "class X1 { enum class Kind { P, Q }\n  class T(val a: Int) { fun n() = \"x1 $a\" }\n  object O { const val K = 1 }\n  open class Bs { fun n() = \"b1\" }\n  class Er(m: String) : Exception(m) }\nclass X2 { enum class Kind { R, S, U }\n  class T(val a: Int) { fun n() = \"x2 $a\" }\n  object O { const val K = 2 }\n  open class Bs { fun n() = \"b2\" }\n  class Er(m: String) : Exception(m) }\n";

  private static string Outcome(params string[] files)
    => PrototypeFixture.InterpretedOutcome(Checked(KotlinFrontend.Import([.. files.Select((text, index) => new KotlinSource($"File{index}.kt", "package p.q\n" + text))])), new PrototypeCall("f", []));

  // Two files that import different types of one name: enums, classes, objects, superclasses, exceptions; in bodies, properties,
  // defaults, inferred results, templates, inlined and generic functions, and a file that imports none.
  [TestCase("import p.q.X1.Kind\nfun f(): String = \"${Kind.values().size}\" + \" \" + g()\n", "import p.q.X2.Kind\nfun g(): String = \"${Kind.values().size}\"\n", "2 3")]
  [TestCase("import p.q.X1.T\nfun f(): String = T(1).n() + \" \" + g()\n", "import p.q.X2.T\nfun g(): String = T(1).n()\n", "x1 1 x2 1")]
  [TestCase("import p.q.X1.O\nfun f(): String = \"${O.K}\" + \" \" + g()\n", "import p.q.X2.O\nfun g(): String = \"${O.K}\"\n", "1 2")]
  [TestCase("import p.q.X1.T\nfun f(): String = va.n() + \" \" + g()\nval va = T(1)\n", "import p.q.X2.T\nfun g(): String = vb.n()\nval vb: T = T(2)\n", "x1 1 x2 2")]
  [TestCase("import p.q.X1.T\nfun f(): String = listOf(1).map(::T)[0].n() + \" \" + g()\n", "import p.q.X2.T\nfun g(): String = listOf(T(3)).map { T(it.a) }[0].n()\n", "x1 1 x2 3")]
  [TestCase("import p.q.X1.Bs\nfun f(): String = D1().n() + \" \" + g()\nclass D1 : Bs()\n", "import p.q.X2.Bs\nfun g(): String = D2().n()\nclass D2 : Bs()\n", "b1 b2")]
  [TestCase("import p.q.X1.T\nfun f(): String = T(1).e() + \" \" + g()\nfun T.e() = \"e\" + n()\n", "import p.q.X2.T\nfun g(): String = T(1).e()\nfun T.e() = \"h\" + n()\n", "ex1 1 hx2 1")]
  [TestCase("import p.q.X1.T\nfun f(): String = H1().t.n() + \" \" + g()\nclass H1 { val t = T(2) }\n", "import p.q.X2.T\nfun g(): String = \"${H2().t.n()} ${H2().u.n()}\"\nclass H2 { val t = T(3)\n  val u: T = t }\n", "x1 2 x2 3 x2 3")]
  [TestCase("import p.q.X1.T\nfun f(): String = \"${T(1).n()}\" + \" \" + g()\n", "import p.q.X2.T\nfun g(): String = \"${listOf(\"${T(3).n()}\")[0]}\"\n", "x1 1 x2 3")]
  [TestCase("import p.q.X1.T\nfun f(): String = d() + \" \" + g()\n", "import p.q.X2.T\nfun g(): String = T(4).n()\nfun d(i: Int = T(8).a, s: String = T(9).n()) = \"$i $s\"\n", "8 x2 9 x2 4")]
  [TestCase("import p.q.X1.T\nfun f(): String = inl { T(it).n() } + \" \" + g()\n", "import p.q.X2.T\nfun g(): String = T(4).n()\ninline fun inl(b: (Int) -> String): String { val t = T(7)\n  return t.n() + b(2) }\n", "x2 7x1 2 x2 4")]
  [TestCase("import p.q.X1.T\nfun f(): String = gen(3) + \" \" + g()\n", "import p.q.X2.T\nfun g(): String = gen(\"s\")\nfun <A> gen(a: A): String { val t = T(7)\n  return t.n() + a }\n", "x2 73 x2 7s")]
  [TestCase("import p.q.X1.T\nfun f(): String = Gc(3).m().n() + \" \" + g()\n", "import p.q.X2.T\nfun g(): String = Gc(\"s\").m().n()\nclass Gc<A>(val a: A) { fun m() = T(9) }\n", "x2 9 x2 9")]
  [TestCase("import p.q.X1.T\nfun f(): String = mk(3).n() + \" \" + g()\n", "import p.q.X2.T\nfun g(): String = px.n()\nfun mk(a: Int) = T(a)\nval px get() = T(8)\n", "x2 3 x2 8")]
  [TestCase("import p.q.X1.Er\nfun f(): String = k { throw X1.Er(\"a\") } + \" \" + g()\nfun k(b: () -> Unit): String { try { b() } catch (e: Er) { return \"1\" + e.message }\n  return \"none\" }\n", "import p.q.X2.Er\nfun g(): String = l { throw X2.Er(\"b\") }\nfun l(b: () -> Unit): String { try { b() } catch (e: Er) { return \"2\" + e.message }\n  return \"none\" }\n", "1a 2b")]
  [TestCase("import p.q.X1.T\nfun f(): String = T(1).n() + \" \" + g()\n", "fun g(): String = T(1).n()\nclass T(val a: Int) { fun n() = \"top $a\" }\n", "x1 1 top 1")]
  [TestCase("import p.q.X1.T\nfun f(): String = T(1).n() + \" \" + g()\nclass Gc<A>(val a: A) { fun m(): A { val c: A = a\n  return c } }\n", "fun g(): String = Gc(T(5)).m().n()\nclass T(val a: Int) { fun n() = \"top $a\" }\n", "x1 1 top 5")]
  public void AnImport_HoldsInItsOwnFileOnly(string first, string second, string expected)
    => Assert.That(Outcome(first, second, Types), Is.EqualTo(expected));

  // The type an alias stands for is named in the file of the alias; an import of another type of its name hides the alias.
  [TestCase("import p.q.X1.T\nfun f(): String = AA(1).n() + \" \" + g()\ntypealias AA = T\n", "import p.q.X2.T\nfun g(): String = AA(3).n() + T(4).n()\n", "x1 1 x1 3x2 4")]
  [TestCase("import p.q.X1.T\nfun f(): String = AB(1).n() + \" \" + g()\ntypealias AA = T\n", "import p.q.X2.T\nfun g(): String = AB(3).n()\ntypealias AB = AA\n", "x1 1 x1 3")]
  [TestCase("import p.q.X1.T\nfun f(): String = T(1).n() + \" \" + g()\n", "fun g(): String = T(1).n()\ntypealias T = Zed\nclass Zed(val a: Int) { fun n() = \"zed $a\" }\n", "x1 1 zed 1")]
  [TestCase("import p.q.X1.T\nfun f(): String = T(1).n() + \" \" + g()\n", "import p.q.T\nfun g(): String = T(1).n()\ntypealias T = Zed\nclass Zed(val a: Int) { fun n() = \"zed $a\" }\n", "x1 1 zed 1")]
  [TestCase("import p.q.X1.T\nfun f(): String = al(listOf(T(1))) + \" \" + g()\n", "import p.q.X2.T\nfun g(): String = T(2).n()\nfun al(l: LT): String { val t: X1.T = l[0]\n  return t.n() }\ntypealias LT = List<X1.T>\n", "x1 1 x2 2")]
  public void AnAlias_KeepsTheImportsOfItsFile(string first, string second, string expected)
    => Assert.That(Outcome(first, second, Types), Is.EqualTo(expected));

  // A class, a function, an object, a property, an enum class and a generic class at the top of the file; the class's own name inside it.
  [TestCase("import p.q.X1.T\nfun f(): String = T(1).n()\nclass T(val a: Int) { fun n() = \"top $a\" }\n", "", "x1 1")]
  [TestCase("import p.q.X1.T\nfun f(): String = T(1).n()\nclass Zed(val a: Int) { fun n() = \"zed $a\" }\nfun T(a: Int) = Zed(a)\n", "", "x1 1")]
  [TestCase("import p.q.X1.O\nfun f(): String = \"${O.K}\"\nobject O { const val K = 70 }\n", "", "1")]
  [TestCase("import p.q.X1.O\nfun f(): String = \"${O.K}\"\nclass Zed(val K: Int)\nval O = Zed(71)\n", "", "1")]
  [TestCase("import p.q.X1.Kind\nfun f(): String = Kind.Q.name\nenum class Kind { V, W }\n", "", "Q")]
  [TestCase("import p.q.X1.T\nfun f(): String = listOf(1).map(::T)[0].n()\nclass T(val a: Int) { fun n() = \"top $a\" }\n", "", "x1 1")]
  [TestCase("import p.q.X1.T\nfun f(): String = T(1).n()\nclass T<A>(val a: A, val b: A)\n", "", "x1 1")]
  [TestCase("import p.q.X1.T\nclass T(val a: Int) { fun me() = T(a + 1).n() }\nfun f(): String = mk().me()\n", "fun mk() = T(1)\n", "x1 2")]
  public void AnImport_WinsOverTheTopOfTheFile(string first, string second, string expected)
    => Assert.That(Outcome(first, second, Types), Is.EqualTo(expected));

  // A parameter, a member of each kind, a type nested in a superclass but none of an interface, a local class, a local function.
  [TestCase("import p.q.X1.O\nfun f(): String = m(Zed(5))\nclass Zed(val K: Int)\nfun m(O: Zed) = \"${O.K}\"\n", "5")]
  [TestCase("import p.q.X1.T\nfun f(): String = M().r()\nclass M { class T(val a: Int) { fun n() = \"near $a\" }\n  fun r() = T(3).n() }\n", "near 3")]
  [TestCase("import p.q.X1.T\nfun f(): String = M().r()\nclass M { fun T(i: Int) = Zed(i)\n  fun r(): String { val z: Zed = T(3)\n    return z.n() } }\nclass Zed(val a: Int) { fun n() = \"near $a\" }\n", "near 3")]
  [TestCase("import p.q.X1.O\nfun f(): String = M().r()\nclass Zed(val K: Int)\nclass M { val O = Zed(72)\n  fun r() = \"${O.K}\" }\n", "72")]
  [TestCase("import p.q.X1.T\nfun f(): String = M().r()\nopen class N { class T(val a: Int) { fun n() = \"near $a\" } }\nopen class N2 : N()\nclass M : N2() { fun r(): String { val t: T = listOf(3).map(::T)[0]\n    return t.n() + T(4).n() } }\n", "near 3near 4")]
  [TestCase("import p.q.X1.O\nfun f(): String = M().r()\nopen class N { object O { const val K = 9 } }\nclass M : N() { fun r() = \"${O.K}\" }\n", "9")]
  [TestCase("import p.q.X1.T\nfun f(): String = M().r()\ninterface N { class T(val a: Int) { fun n() = \"near $a\" } }\nclass M : N { fun r() = T(3).n() }\n", "x1 3")]
  [TestCase("import p.q.X1.T\nfun f(): String = m()\nfun m(): String { class T(val a: Int) { fun n() = \"near $a\" }\n  return T(3).n() }\n", "near 3")]
  [TestCase("import p.q.X1.T\nfun f(): String = m()\nclass Zed(val a: Int) { fun n() = \"near $a\" }\nfun m(): String { fun T(i: Int) = Zed(i)\n  return T(3).n() }\n", "near 3")]
  public void ACloserDeclaration_WinsOverAnImport(string text, string expected)
    => Assert.That(Outcome(text, Types), Is.EqualTo(expected));

  // Names of the library, a class of the file named as one of another package, types nested in objects, companions and sealed hierarchies.
  [TestCase("import p.q.Lib.Pair\nfun f(): String = \"${Pair(3).z}\"\nclass Lib { class Pair(val z: Int) }\n", "3")]
  [TestCase("import p.q.Lib.StringBuilder\nfun f(): String = \"${StringBuilder(4).z}\"\nclass Lib { class StringBuilder(val z: Int) }\n", "4")]
  [TestCase("import p.q.Lib.Math\nfun f(): String = \"${Math.abs(-4)}\"\nclass Lib { object Math { fun abs(i: Int) = i } }\n", "-4")]
  [TestCase("fun f(): String = \"${Math.abs(-4)}\"\nobject Math { fun abs(i: Int) = i }\n", "-4")]
  [TestCase("import java.util.Map.Entry\nfun f(): String = \"${Map().z}\"\nclass Map { class Entry(val q: Int)\n  val z = 3 }\n", "3")]
  [TestCase("import p.q.Ob.Z\nimport p.q.Ob.E\nfun f(): String = \"${Z(3).i} ${E.Q.name}\"\nobject Ob { class Z(val i: Int)\n  enum class E { Q } }\n", "3 Q")]
  [TestCase("import p.q.Ou.Companion.Z\nfun f(): String = \"${Z(3).i}\"\nclass Ou { companion object { class Z(val i: Int) } }\n", "3")]
  [TestCase("import p.q.Ou.Sh\nimport p.q.Ou.Sq\nfun f(): String = ar(Sq(3)) + ar(Ow())\nclass Ou { sealed interface Sh { fun area(): Int }\n  data class Sq(val a: Int) : Sh { override fun area() = a * a } }\nclass Ow : Sh { override fun area() = 7 }\nfun ar(s: Sh) = when (s) { is Sq -> \"sq ${s.a}\"\n  is Ow -> \"ow ${s.area()}\" }\n", "sq 3ow 7")]
  [TestCase("import p.q.Ob.Def\nfun f(): String = Def.m() + us(Def)\ninterface I { fun m(): String }\nobject Ob { object Def : I { override fun m() = \"d\" } }\nfun us(i: I) = i.m()\n", "dd")]
  public void AnImportedName_IsTheTypeItNames(string text, string expected)
    => Assert.That(Outcome(text), Is.EqualTo(expected));

  // An alias, a star, a package that is not the file's, and a file beside the one that imports.
  [TestCase("import p.q.X1.T as Ta\nfun f(): String = Ta(1).n()\n", "", "'Ta' is not declared")]
  [TestCase("import p.q.X1.*\nfun f(): String = T(1).n()\n", "", "'T' is not declared")]
  [TestCase("import a.b.X1.T\nfun f(): String = T(1).n()\n", "", "'T' is not declared")]
  [TestCase("import p.q.X1.T\nfun f(): String = T(1).n()\n", "fun g(): String = T(1).n()\n", "'T' is not declared")]
  public void ANameNoImportGives_IsRefused(string first, string second, string reason)
    => Assert.That(KotlinFrontend.Import([new KotlinSource("A.kt", "package p.q\n" + first), new KotlinSource("B.kt", "package p.q\n" + second), new KotlinSource("C.kt", "package p.q\n" + Types)]).Diagnostics.Select(diagnostic => diagnostic.Message),
      Has.One.Items.And.Some.Contains(reason));
}
