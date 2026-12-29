using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Core.Frontends.Kotlin.Syntax;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary>
/// Type aliases of the Kotlin frontend (#3830): <c>typealias A = T</c> at the top of a file stands for
/// <c>T</c> wherever a type is written, and for its class where it is called; a private one only in its
/// file. What a snippet computes in the interpreter, values pinned with kotlinc 2.4.21.
/// </summary>
[TestFixture]
public sealed class KotlinTypeAliasesTests {

  private const string Frame = "class Frame(val n: Int)\n";

  private static string Run(string source, int a) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    Assert.That(result.Module, Is.Not.Null, string.Join("\n", result.Diagnostics));
    return PrototypeFixture.InterpretedOutcome(result.Module!, new PrototypeCall("f", [a]));
  }

  [TestCase(Frame + "private typealias Target = Frame\nfun f(a: Int): Int { val t: Target = Frame(a); return t.n }", 3, "3")]
  [TestCase(Frame + "private typealias Target = Frame\nfun f(a: Int): Int { val t: Target = Target(a); return t.n + 1 }", 3, "4")]
  [TestCase(Frame + "typealias Target = Frame\nfun g(t: Target): Target = t\nfun f(a: Int): Int = g(Frame(a)).n", 5, "5")]
  [TestCase(Frame + "fun f(a: Int): Int { val t = HashMap<String, Target>(); t[\"x\"] = Frame(a); return t.getValue(\"x\").n }\nprivate typealias Target = Frame", 6, "6")]
  [TestCase("typealias Names = List<String>\nfun g(n: Names): Int = n.size\nfun f(a: Int): Int = g(if (a > 0) listOf(\"x\", \"y\") else listOf())", 1, "2")]
  [TestCase(Frame + "typealias Maybe = Frame?\nfun f(a: Int): Int { val m: Maybe = if (a > 0) Frame(a) else null; return m?.n ?: -1 }", 0, "-1")]
  [TestCase(Frame + "typealias Maybe = Frame?\nfun f(a: Int): Int { val m: Maybe = if (a > 0) Frame(a) else null; return m?.n ?: -1 }", 2, "2")]
  [TestCase(Frame + "typealias Target = Frame\nfun f(a: Int): Int { val m: Target? = if (a > 0) Frame(a) else null; return m?.n ?: -1 }", 0, "-1")]
  [TestCase(Frame + "typealias Inner = Frame\ntypealias Outer = Inner\nfun f(a: Int): Int { val o: Outer = Inner(a); return o.n }", 7, "7")]
  [TestCase("typealias Count = Int\nfun f(a: Int): Count = a + 1", 1, "2")]
  [TestCase(Frame + "typealias Target = Frame\nfun f(a: Int): Int = (Frame(a) as Target).n", 8, "8")]
  [TestCase(Frame + "typealias Target = Frame\nfun f(a: Int): Int = listOf<Target>(Frame(a), Target(1)).sumOf { it.n }", 8, "9")]
  public void AnAlias_StandsForItsType(string source, int a, string expected)
    => Assert.That(Run(source, a), Is.EqualTo(expected));

  [Test]
  public void APublicAlias_IsSeenInEveryFile() {
    var result = KotlinFrontend.Import([
      new KotlinSource("Main.kt", "package p\nfun f(a: Int): Int { val t: Target = Target(a); return t.n }"),
      new KotlinSource("Frame.kt", "package p\nclass Frame(val n: Int)\ntypealias Target = Frame")
    ]);
    Assert.That(result.Module, Is.Not.Null, string.Join("\n", result.Diagnostics));
    Assert.That(PrototypeFixture.InterpretedOutcome(result.Module!, new PrototypeCall("f", [9])), Is.EqualTo("9"));
  }

  [Test]
  public void APrivateAlias_IsSeenOnlyInItsFile() {
    var result = KotlinFrontend.Import([
      new KotlinSource("Main.kt", "package p\nfun f(a: Int): Int { val t: Target = Frame(a); return t.n }"),
      new KotlinSource("Frame.kt", "package p\nclass Frame(val n: Int)\nprivate typealias Target = Frame")
    ]);
    Assert.Multiple(() => {
      Assert.That(result.Module, Is.Null);
      Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.File), Has.Member("Main.kt"), string.Join("\n", result.Diagnostics));
    });
  }

  [TestCase("typealias Fn<T> = (T) -> T\nfun f(a: Int): Int = a", "typealias 'Fn'")]
  [TestCase("typealias Try = suspend (Int) -> Int\nfun f(a: Int): Int = a", "typealias 'Try'")]
  [TestCase("typealias Loop = Loop\nfun f(a: Int): Loop = a", "the typealias 'Loop' stands for itself")]
  [TestCase("typealias A = B\ntypealias B = A\nfun f(a: Int): A = a", "stands for itself")]
  public void AnAliasOutsideTheSubset_IsRefusedByName(string source, string reason) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    Assert.Multiple(() => {
      Assert.That(result.Module, Is.Null);
      Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains(reason), string.Join("\n", result.Diagnostics));
    });
  }

  [Test]
  public void TheParser_ReadsAnAliasAndItsType() {
    var file = KotlinParser.Parse("private typealias Names = Map<String, Int?>");
    var alias = (KTypeAlias)file.Declarations.Single();
    Assert.Multiple(() => {
      Assert.That(alias.Name, Is.EqualTo("Names"));
      Assert.That(alias.Modifiers, Is.EqualTo(new[] { "private" }));
      Assert.That(alias.Target.Name, Is.EqualTo("Map"));
      Assert.That(alias.Target.Arguments[1].Nullable, Is.True);
    });
  }
}
