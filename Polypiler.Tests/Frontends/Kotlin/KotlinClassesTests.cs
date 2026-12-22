using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary>
/// Objects, companions and final classes of the Kotlin frontend (#2337, #2338): what a snippet computes
/// in the interpreter, the shape of the IR it becomes, and every declaration or use outside the subset
/// refused with the code of its family at its place. The fixtures <c>Objects.kt</c> and
/// <c>Classes.kt</c> hold the behavior against <c>kotlinc</c>.
/// </summary>
[TestFixture]
public sealed class KotlinClassesTests {

  private static IrModule Import(string source, string file = "Snippet.kt") {
    var result = KotlinFrontend.Import(file, source);
    return result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
  }

  private static string Run(string source, string function, params object[] arguments)
    => PrototypeFixture.InterpretedOutcome(Import(source), new PrototypeCall(function, arguments));

  [TestCase("object O { const val K = 3; fun g(x: Int): Int = x * K }\nfun f(a: Int): Int = O.g(a) + O.K", 2, "9")]
  [TestCase("object O { var n = 0; fun bump(): Int { n++; return n } }\nfun f(a: Int): Int { O.n = a; O.bump(); return O.bump() }", 5, "7")]
  [TestCase("object O { var n = 1 }\nfun f(a: Int): Int { O.n += a; O.n *= 2; return O.n }", 3, "8")]
  [TestCase("object O { object P { const val K = 4 } }\nfun f(a: Int): Int = O.P.K * a", 3, "12")]
  [TestCase("object O { private fun twice(x: Int): Int = x * 2; fun g(x: Int): Int = twice(x) }\nfun f(a: Int): Int = O.g(a)", 4, "8")]
  [TestCase("object O { fun g(x: Int): Int = x; fun g(x: Long): Long = x * 2 }\nfun f(a: Int): Long = O.g(a.toLong()) + O.g(a)", 3, "9")]
  [TestCase("object O { val table = intArrayOf(1, 2, 3) }\nfun f(a: Int): Int = O.table[a]", 3, "trap: index out of range")]
  [TestCase("object Snippet { const val K = 2; fun g(x: Int): Int = x + K }\nfun f(a: Int): Int = Snippet.g(a) + Snippet.K", 1, "5")]
  [TestCase("object O { @JvmStatic fun g(x: Int): Int = x + 1 }\nfun f(a: Int): Int = O.g(a)", 1, "2")]
  public void Objects_HaveKotlinsMeaning(string source, int a, string expected)
    => Assert.That(Run(source, "f", a), Is.EqualTo(expected));

  [TestCase("class C(val x: Int, var y: Int = 2, z: Int = 0) { val w = x + z }\nfun f(a: Int): Int { val c = C(a); c.y += 1; return c.x * 100 + c.y * 10 + c.w }", 4, "434")]
  [TestCase("class C(a: Int) { var x = a; init { x *= 2 }; val y = x + 1; init { x += y } }\nfun f(a: Int): Int { val c = C(a); return c.x * 100 + c.y }", 3, "1307")]
  [TestCase("class C(var n: Int) { fun next(): Int { n++; return this.n } }\nfun f(a: Int): Int { val c = C(a); c.next(); return c.next() }", 1, "3")]
  [TestCase("class C(val n: Int) { val twice: Int get() = n * 2 }\nfun f(a: Int): Int = C(a).twice", 21, "42")]
  [TestCase("class C(val n: Int) { val big: Boolean\n get() { return n > 10 } }\nfun f(a: Int): Boolean = C(a).big", 11, "true")]
  [TestCase("class C { var limit = 1\n private set\n fun raise(by: Int) { limit += by } }\nfun f(a: Int): Int { val c = C(); c.raise(a); return c.limit }", 4, "5")]
  [TestCase("class C(val n: Int) { companion object { const val K = 5; fun make(x: Int): C = C(x * K) } }\nfun f(a: Int): Int = C.make(a).n + C.K", 2, "15")]
  [TestCase("class C(val n: Int) { companion object Factory { fun make(): C = C(7) } }\nfun f(a: Int): Int = C.make().n + a", 1, "8")]
  [TestCase("class C(val n: Int) { class D(val c: C) { fun get(): Int = c.n } }\nfun f(a: Int): Int = C.D(C(a)).get()", 6, "6")]
  [TestCase("class C(val n: Int)\nfun f(a: Int): Boolean { val c = C(a); val d = c; return c === d && c != C(a) && !(c !== d) }", 1, "true")]
  [TestCase("class C(val n: Int)\nfun f(a: Int): Boolean = C(a) == C(a)", 1, "false")]
  [TestCase("class C(val n: Int) { fun same(o: C): Boolean = this === o }\nfun f(a: Int): Boolean { val c = C(a); return c.same(c) }", 1, "true")]
  [TestCase("class C(private val n: Int) { fun get(): Int = n }\nfun f(a: Int): Int = C(a).get()", 9, "9")]
  [TestCase("class C(val n: Int) { val m: Int = n + 1 }\nfun f(a: Int): Int = C(a).m", 9, "10")]
  [TestCase("class C(val n: Int) { var count = 0; fun add() { count++ } }\nfun f(a: Int): Int { val c = C(a); c.add(); c.count++; ++c.count; return c.count }", 9, "3")]
  [TestCase("class C(val n: Int) { fun twice(): Int = n * 2; fun g(): Int = twice() + this.twice() }\nfun f(a: Int): Int = C(a).g()", 2, "8")]
  [TestCase("class C(val n: Int) { fun g(): Int = C.K + K\n companion object { const val K = 1 } }\nfun f(a: Int): Int = C(a).g()", 2, "2")]
  [TestCase("class C @JvmOverloads constructor(val x: Int)\nfun f(a: Int): Int = C(a).x", 3, "3")]
  [TestCase("class C private constructor(val x: Int) { companion object { fun of(x: Int): C = C(x) } }\nfun f(a: Int): Int = C.of(a).x", 4, "4")]
  [TestCase("class C { val x: Int\n  @JvmName(\"y\") get() = 1 }\nfun f(a: Int): Int = C().x + a", 1, "2")]
  [TestCase("class C(\n  val x: Int,\n  var y: Int,\n)\nfun f(a: Int): Int = C(a, 1).x + C(a, 2).y", 1, "3")]
  [TestCase("class C { var x = 1\n  set\n  val y = 2 }\nfun f(a: Int): Int { val c = C(); c.x = a; return c.x + c.y }", 1, "3")]
  public void Classes_HaveKotlinsMeaning(string source, int a, string expected)
    => Assert.That(Run(source, "f", a), Is.EqualTo(expected));

  [Test]
  public void AClass_IsASealedClassOfTheIr_WithItsFieldsPropertiesMethodsAndConstructor() {
    var module = Import("""
      class C(val x: Int, var y: Long, z: Int) {
          private var hidden = z
          val doubled: Int get() = x * 2
          fun sum(): Long = x + y + hidden
          private fun secret(): Int = 1
          companion object { const val K = 3; private var made = 0; fun made(): Int = made }
      }
      """);
    var type = module.Types.OfType<IrClassType>().Single();
    Assert.Multiple(() => {
      Assert.That(type.Name, Is.EqualTo("C"));
      Assert.That(type.IsSealed, Is.True);
      Assert.That(type.Fields.Select(field => (field.Name, field.IsReadOnly, field.Visibility)), Is.EqualTo(new[] {
        ("x", true, IrVisibility.Public), ("y", false, IrVisibility.Public), ("hidden", false, IrVisibility.Private) }));
      Assert.That(type.Properties.Select(property => property.Name), Is.EqualTo(new[] { "x", "y", "doubled" }));
      Assert.That(type.Methods.Select(method => (method.Name, method.IsStatic, method.Visibility)), Is.EqualTo(new[] {
        ("doubled", false, IrVisibility.Public), ("made", true, IrVisibility.Public), ("sum", false, IrVisibility.Public), ("secret", false, IrVisibility.Private) }));
      Assert.That(type.Constructors, Has.Count.EqualTo(1));
      Assert.That(type.StaticFields.Select(field => field.Name), Is.EqualTo(new[] { "C.K", "C.made_2" }));
    });
  }

  [Test]
  public void AnObject_IsAClassOfStaticMembers_AndTheObjectNamedAsTheFileTheModuleItself() {
    var module = Import("""
      object Snippet { const val K = 2; fun g(): Int = K }
      object Other { const val L = 3; fun h(): Int = L }
      """);
    var type = module.Types.OfType<IrClassType>().Single();
    Assert.Multiple(() => {
      Assert.That(module.Name, Is.EqualTo("Snippet"));
      Assert.That(type.Name, Is.EqualTo("Other"));
      Assert.That(type.Fields, Is.Empty);
      Assert.That(type.Methods.Single().IsStatic, Is.True);
      Assert.That(module.Constants.Select(constant => constant.Name), Has.Member("K"));
      Assert.That(module.Functions.Select(function => function.Name), Has.Member("g").And.Member("Other.h"));
    });
  }

  [TestCase("class Snippet(val x: Int)", "SnippetKt")]
  [TestCase("object Snippet { fun g(): Int = 1 }", "Snippet")]
  [TestCase("class Other(val x: Int)", "Snippet")]
  public void TheModule_TakesTheFacadeNameOfKotlin_WhereAClassHasTheNameOfTheFile(string source, string expected)
    => Assert.That(Import(source).Name, Is.EqualTo(expected));

  [TestCase("object O : Runnable { }", "PLY1640")]
  [TestCase("class C : Base()", "PLY1640")]
  [TestCase("class C<T>(val x: T)", "PLY1640")]
  [TestCase("open class C\nclass D : C", "PLY1640")]
  [TestCase("abstract class C\nfun f(): Int { C(); return 1 }", "PLY1640")]
  [TestCase("sealed class C\nclass D : C(), C()", "PLY1640")]
  [TestCase("class C(lateinit var x: Int)", "PLY1640")]
  [TestCase("class C(val x: Int) { constructor() : this(1) }", "PLY1640")]
  [TestCase("class C { var x = 0\n set(value) { field = value } }", "PLY1640")]
  [TestCase("class C { val x: Int\n get }", "PLY1640")]
  [TestCase("class C { val x = 1\n get() = 2 }", "PLY1640")]
  [TestCase("class C { var x: Int\n get() = 2 }", "PLY1640")]
  [TestCase("class C { val x get() = 2 }", "PLY1630")]
  [TestCase("class C { val x: Int }", "PLY1630")]
  [TestCase("class C { const val x = 1 }", "PLY1640")]
  [TestCase("class C(val x: Int) { val x = 2 }", "PLY1630")]
  [TestCase("class C { val x: Int get() = 1\n val x: Int get() = 2 }", "PLY1630")]
  [TestCase("object O { lateinit var x: String }", "PLY1640")]
  [TestCase("object O\nobject O", "PLY1640")]
  [TestCase("class C { companion object { } }\nobject D { companion object { } }", "PLY1640")]
  [TestCase("object O { fun g(): Int = 1 }\nfun f(): Int = O.h()", "PLY1630")]
  [TestCase("object O { val x = 1 }\nfun f(): Int = O.y", "PLY1630")]
  [TestCase("object O { val x = 1 }\nfun f() { O.y = 2 }", "PLY1630")]
  [TestCase("object O { val x = 1 }\nfun f() { O.x = 2 }", "PLY1630")]
  [TestCase("object O { private val x = 1 }\nfun f(): Int = O.x", "PLY1630")]
  [TestCase("object O { private fun g(): Int = 1 }\nfun f(): Int = O.g()", "PLY1630")]
  [TestCase("object O\nfun f() { val o = O }", "PLY1640")]
  [TestCase("class C\nfun f() { val c = C }", "PLY1640")]
  [TestCase("object O\nfun f() { O() }", "PLY1640")]
  [TestCase("object O\nfun f(o: O) {}", "PLY1640")]
  [TestCase("class C(val x: Int)\nfun f(c: C): Int = c.y", "PLY1630")]
  [TestCase("class C(val x: Int)\nfun f(c: C): Int = c.g()", "PLY1630")]
  [TestCase("class C(val x: Int)\nfun f(c: C) { c.x = 1 }", "PLY1630")]
  [TestCase("class C(val x: Int)\nfun f(c: C) { c.y = 1 }", "PLY1630")]
  [TestCase("class C(private var x: Int)\nfun f(c: C) { c.x = 1 }", "PLY1630")]
  [TestCase("class C { var x = 0\n private set }\nfun f(c: C) { c.x = 1 }", "PLY1630")]
  [TestCase("class C { private fun g() {} }\nfun f(c: C) { c.g() }", "PLY1630")]
  [TestCase("private class C\nobject O { private class D }\nfun f() { O.D() }", "PLY1630")]
  [TestCase("class C(val x: Int)\nclass D(val x: Int)\nfun f(c: C, d: D): Boolean = c === d", "PLY1640")]
  [TestCase("class C(val x: Int)\nfun f(c: C): Boolean = c < c", "PLY1601")]
  [TestCase("class C(val x: Int) { fun g(): Int = 1\n fun g(): Int = 2 }", "PLY1630")]
  [TestCase("class C { class D\n class D }", "PLY1640")]
  [TestCase("class C { val x = y }", "PLY1630")]
  [TestCase("class C { private set }", "PLY1600")]
  [TestCase("class C { val x: Int get() = 1\n get() = 2 }", "PLY1600")]
  [TestCase("class C(val x: Int) { companion object { fun g(): Int = x } }", "PLY1630")]
  [TestCase("object O { interface I : Runnable }", "PLY1640")]
  [TestCase("class C(var x: Int)\nfun f(c: C) { c?.x = 1 }", "PLY1610")]
  [TestCase("class C<in T, out U>", "PLY1640")]
  [TestCase("class C : I by d", "PLY1640")]
  [TestCase("class C { private constructor(x: Int) { } }", "PLY1640")]
  public void Declaration_OutsideTheSubset_IsRefusedWithTheCodeOfItsFamily(string source, string code) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    Assert.Multiple(() => {
      Assert.That(result.Module, Is.Null);
      Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Code), Has.Member(code), string.Join("\n", result.Diagnostics));
      Assert.That(result.Diagnostics[0].Line, Is.GreaterThan(0));
    });
  }

  [TestCase("class C { @Volatile var x = 0 }\nfun f(a: Int): Int { val c = C(); c.x = a; return c.x }", 0)]
  [TestCase("@file:JvmName(\"Snippets\")\nobject O { @kotlin.jvm.Volatile var x = 1 }\nfun f(a: Int): Int = O.x + a - 1", 0)]
  [TestCase("object O { @Synchronized fun g(x: Int): Int = x }\nfun f(a: Int): Int = O.g(a)", 1)]
  [TestCase("@Synchronized fun g(x: Int): Int = x\nclass C { var n = 0\n  @Synchronized fun inc(): Int { n++; return n } }\nfun f(a: Int): Int = g(a) + C().inc() - 1", 1)]
  [TestCase("object O { @Volatile var n = 0\n  @JvmStatic @Synchronized fun inc(): Int { n++; return n } }\nfun f(a: Int): Int = O.inc() + a - 1", 1)]
  public void ThreadingAnnotations_AreAccepted_TheLockDroppedWithAWarning(string source, int warnings) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    Assert.Multiple(() => {
      Assert.That(result.Module, Is.Not.Null, string.Join("\n", result.Diagnostics));
      Assert.That(result.Diagnostics.Select(diagnostic => (diagnostic.Code, diagnostic.Severity)), Is.EqualTo(Enumerable.Repeat(("PLY1641", DiagnosticSeverity.Warning), warnings)));
      Assert.That(result.Diagnostics.All(diagnostic => diagnostic.Line > 0), Is.True);
      Assert.That(PrototypeFixture.InterpretedOutcome(result.Module!, new PrototypeCall("f", [2])), Is.EqualTo("2"));
    });
  }

  [Test]
  public void ASynchronizedFunction_ThatIsRefused_KeepsBothDiagnostics() {
    var result = KotlinFrontend.Import("Snippet.kt", "@Synchronized fun g(): Int = 1\n@Inject fun h() {}\nclass C<in T>");
    Assert.That((result.Module, result.Diagnostics.Select(diagnostic => diagnostic.Code)), Is.EqualTo(((IrModule?)null, new[] { "PLY1640", "PLY1641", "PLY1641" })));
  }

  [TestCase("@OptIn(ExperimentalStdlibApi::class)\nfun f(a: Int): Int = a")]
  [TestCase("@Throws(IllegalStateException::class)\nfun f(a: Int): Int = a")]
  [TestCase("@kotlin.jvm.Throws(IllegalStateException::class) @PublishedApi internal fun f(a: Int): Int = a")]
  [TestCase("@androidx.annotation.OptIn(markerClass = [X::class])\nclass C(@VisibleForTesting val x: Int)\nfun f(a: Int): Int = C(a).x")]
  [TestCase("@Keep\nobject O { @JvmSynthetic @MainThread fun g(x: Int): Int = x }\nfun f(a: Int): Int = O.g(a)")]
  [TestCase("class C { @RequiresApi(26) @CheckResult fun g(x: Int): Int = x }\nfun f(a: Int): Int = C().g(a)")]
  public void AnnotationsWithoutMeaningAtRunTime_PassSilently(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    Assert.Multiple(() => {
      Assert.That(result.Module, Is.Not.Null, string.Join("\n", result.Diagnostics));
      Assert.That(result.Diagnostics, Is.Empty);
      Assert.That(PrototypeFixture.InterpretedOutcome(result.Module!, new PrototypeCall("f", [2])), Is.EqualTo("2"));
    });
  }

  [TestCase("@Serializable\ndata class C(val x: Int)\nfun f(a: Int): Int = C(a).x", "@Serializable", 1)]
  [TestCase("class C @Inject constructor(val x: Int)\nfun f(a: Int): Int = C(a).x", "@Inject", 1)]
  [TestCase("class C { val x: Int\n  @Ann get() = 2 }\nfun f(a: Int): Int = C().x + a - 2", "@Ann", 1)]
  [TestCase("class C(@SerialName(\"y\") val x: Int)\n@DBusInterfaceName(\"a.b\") interface I\nfun f(a: Int): Int = C(a).x", "@DBusInterfaceName", 2)]
  [TestCase("@kotlinx.serialization.Serializable class C(val x: Int)\nfun f(a: Int): Int = C(a).x", "@kotlinx.serialization.Serializable", 1)]
  public void AnnotationsWithMeaning_AreDroppedWithAWarning(string source, string first, int warnings) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    Assert.Multiple(() => {
      Assert.That(result.Module, Is.Not.Null, string.Join("\n", result.Diagnostics));
      Assert.That(result.Diagnostics.Select(diagnostic => (diagnostic.Code, diagnostic.Severity)), Is.EqualTo(Enumerable.Repeat(("PLY1641", DiagnosticSeverity.Warning), warnings)));
      Assert.That(result.Diagnostics[0].Message, Does.Contain($"'{first}' is dropped"));
      Assert.That(result.Diagnostics.All(diagnostic => diagnostic.Line > 0), Is.True);
      Assert.That(PrototypeFixture.InterpretedOutcome(result.Module!, new PrototypeCall("f", [2])), Is.EqualTo("2"));
    });
  }

  // A private class or interface nested in an object or a class stands beside it in the IR, at the
  // namespace in C#, where it is internal: C# has no private type there (CS1527).
  [Test]
  public void APrivateNestedClass_IsInternalInCSharp() {
    var result = KotlinFrontend.Import("Snippet.kt", "object O {\n  private interface K {\n    fun v(): Int\n  }\n  private class R(val x: Int) : K {\n    override fun v(): Int = x\n  }\n  fun g(a: Int): Int = R(a).v()\n}\nfun f(a: Int): Int = O.g(a)");
    var csharp = CSharpEmitter.Emit(result.Module!, CSharpProfile.Default).Single().Content;
    Assert.Multiple(() => {
      Assert.That(csharp, Does.Contain("internal sealed class O_R").And.Contain("internal interface O_K"));
      Assert.That(csharp, Does.Not.Contain("private sealed class").And.Not.Contain("private interface"));
      Assert.That(PrototypeFixture.InterpretedOutcome(result.Module!, new PrototypeCall("f", [2])), Is.EqualTo("2"));
    });
  }

  [TestCase("val x = 1\nfun f(): Double = PI", "PLY1630")]
  [TestCase("import kotlin.math.PI\nfun f(): Double = E", "PLY1630")]
  [TestCase("fun f(a: Int): Double = a.pow(2)", "PLY1601")]
  [TestCase("fun f(a: Double): Double = a.pow(\"x\")", "PLY1601")]
  [TestCase("fun f(a: Double): Int = a.roundToInt(1)", "PLY1601")]
  [TestCase("import kotlin.math.*\nfun f(a: String): Double = exp(a)", "PLY1601")]
  public void MathOutsideTheSubset_IsRefused(string source, string code) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Code), Has.Member(code), string.Join("\n", result.Diagnostics));
  }

  [TestCase("import kotlin.math.*\nfun f(a: Double): Long = a.roundToLong()", double.NaN, "trap: argument out of range")]
  [TestCase("import kotlin.math.*\nfun f(a: Double): Int = a.roundToInt()", 2.5, "3")]
  [TestCase("import kotlin.math.*\nfun f(a: Double): Int = a.roundToInt()", -2.5, "-2")]
  [TestCase("import kotlin.math.*\nfun f(a: Double): Int = a.roundToInt()", 1e20, "2147483647")]
  [TestCase("import kotlin.math.*\nfun f(a: Double): Long = a.roundToLong()", double.NegativeInfinity, "-9223372036854775808")]
  [TestCase("import kotlin.math.*\nfun f(a: Double): Double = a.coerceIn(1.0, 0.0)", 0.5, "trap: argument out of range")]
  [TestCase("import kotlin.math.*\nfun f(a: Double): Double = log2(a)", 8.0, "3")]
  [TestCase("import kotlin.math.*\nfun f(a: Double): Double = a.pow(2)", 3.0, "9")]
  [TestCase("import kotlin.math.*\nfun f(a: Double): Double = PI - PI + E - E", 0.0, "0")]
  public void Math_HasKotlinsMeaning(string source, double a, string expected)
    => Assert.That(Run(source, "f", a), Is.EqualTo(expected));

  [TestCase(3, 1, 2, "2")]
  [TestCase(0, 1, 2, "1")]
  [TestCase(5, 2, 1, "trap: argument out of range")]
  [TestCase(5, 2, 2, "2")]
  public void CoerceIn_OfIntegers_RefusesAnEmptyRange(int x, int low, int high, string expected)
    => Assert.That(PrototypeFixture.InterpretedOutcome(Import("fun f(x: Int, a: Int, b: Int): Int = x.coerceIn(a, b)"), new PrototypeCall("f", [x, low, high])), Is.EqualTo(expected));

}
