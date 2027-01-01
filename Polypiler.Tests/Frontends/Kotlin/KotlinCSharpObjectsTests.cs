using System;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary>
/// A Kotlin <c>object</c> with supertypes in C# (#2598): a sealed class whose only constructor is
/// private and whose one instance is its own <c>public static readonly</c> field <c>Instance</c>, as
/// visible as the object, so that no caller in C# can make a second instance that a <c>when</c> over the
/// instances would not match.
/// </summary>
[TestFixture]
public sealed class KotlinCSharpObjectsTests {

  private static IrModule Import(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    return result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
  }

  private static string CSharp(string source, CSharpProfile? profile = null) => LegalizedCSharp.Emit(Import(source), profile ?? CSharpProfile.Default)[0].Content.ReplaceLineEndings("\n");

  private const string Sealed = "sealed interface P {\n  data object N : P\n  data class G(val i: Int) : P\n}\nfun pick(a: Int): P = if (a > 0) P.G(a) else P.N\nfun f(a: Int): Int = when (val p = pick(a)) {\n  P.N -> -1\n  is P.G -> p.i\n}\nfun named(p: P): Int = when (p) {\n  P.N -> 1\n  is P.G -> 2\n}";

  /// <summary>The instance a class has and every constructor it declares, public or not.</summary>
  private static (FieldInfo? Instance, ConstructorInfo[] Constructors) Shape(Type type)
    => (type.GetField("Instance", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static), type.GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance));

  [Test]
  public void ADataObjectOfASealedInterface_HasAPrivateConstructorAndAReadOnlyInstance() {
    var text = CSharp(Sealed);
    var compiled = GeneratedCSharp.Compile(text, false);
    var type = compiled.Type("P+N");
    var (instance, constructors) = Shape(type);
    Assert.Multiple(() => {
      Assert.That(type.IsSealed, Is.True);
      Assert.That(constructors.Select(constructor => constructor.IsPrivate), Is.EqualTo(new[] { true }));
      Assert.That(instance, Is.Not.Null);
      Assert.That(instance!.IsPublic && instance.IsInitOnly && instance.FieldType == type, Is.True);
      Assert.That(text, Does.Contain("public static readonly P.N Instance = new P.N();"));
      Assert.That(text, Does.Not.Contain("P_N_INSTANCE"));
      // The instance a caller reads is the one the branches match.
      Assert.That(compiled.Method("named").Invoke(null, [instance.GetValue(null)]), Is.EqualTo(1));
      Assert.That(compiled.Method("f").Invoke(null, [0]), Is.EqualTo(-1));
    });
  }

  // An object extending an abstract class, one nested in a class, a private one: the instance as visible as the object.
  [TestCase("abstract class S(val sides: Int) {\n  abstract fun area(): Int\n}\nobject U : S(4) {\n  override fun area(): Int = 2 * sides\n}\nfun f(): Int = U.area()", "U", true, 8)]
  [TestCase("interface K {\n  fun v(): Int\n}\nclass Outer {\n  object Inner : K {\n    override fun v(): Int = 7\n  }\n}\nfun f(): Int = Outer.Inner.v()", "Outer+Inner", true, 7)]
  [TestCase("interface K {\n  fun v(): Int\n}\nprivate object Hidden : K {\n  override fun v(): Int = 5\n}\nfun f(): Int = Hidden.v()", "Hidden", false, 5)]
  public void EveryObjectWithSupertypes_IsOneInstanceAsVisibleAsTheObject(string source, string name, bool visible, int expected) {
    var compiled = GeneratedCSharp.Compile(CSharp(source), false);
    var (instance, constructors) = Shape(compiled.Type(name));
    Assert.Multiple(() => {
      Assert.That(constructors.All(constructor => constructor.IsPrivate), Is.True);
      Assert.That(instance!.IsInitOnly, Is.True);
      Assert.That(instance.IsPublic, Is.EqualTo(visible));
      Assert.That(instance.IsAssembly, Is.EqualTo(!visible));
      Assert.That(compiled.Method("f").Invoke(null, []), Is.EqualTo(expected));
    });
  }

  // A property of the file initialised from the object before the object stands in the source: the instance is there first.
  [Test]
  public void AnInstanceReadBeforeItsDeclaration_IsMadeFirst() {
    var source = "interface K {\n  fun v(): Int\n}\nval FIRST = O.v() * 2\nobject O : K {\n  override fun v(): Int = 5\n}\nfun f(a: Int): Int = FIRST + a";
    var text = CSharp(source);
    Assert.Multiple(() => {
      Assert.That(GeneratedCSharp.Compile(text, false).Method("f").Invoke(null, [1]), Is.EqualTo(11));
      Assert.That(PrototypeFixture.InterpretedOutcome(Import(source), new PrototypeCall("f", [1])), Is.EqualTo("11"));
      Assert.That(text, Does.Contain("O.Instance.v()"));
    });
  }

  // The initializer that made the instances only is dropped with them; one that computes more keeps the rest.
  [Test]
  public void TheInitializer_NoLongerMakesTheInstances() {
    var only = CSharp(Sealed);
    var more = CSharp("interface K\nobject O : K\nclass C(val x: Int)\nval Q = C(1)\nfun f(a: Int): Int = if (O is K) Q.x + a else 0");
    Assert.Multiple(() => {
      Assert.That(only, Does.Not.Contain("kotlin_initialize"));
      Assert.That(more, Does.Contain("kotlin_initialize").And.Contain("public static readonly O Instance = new O();"));
      Assert.That(more, Does.Not.Contain("= new O();\n    Q"));
    });
  }

  // C# code that calls new on the class of an object does not compile.
  [Test]
  public void NewOfTheClassOfAnObject_DoesNotCompile() {
    var text = CSharp(Sealed) + "\npublic static class Caller {\n  public static P Make() => new P.N();\n}\n";
    Assert.That(() => GeneratedCSharp.Compile(text, false), Throws.InvalidOperationException.With.Message.Contains("CS0122"));
  }

  // Every profile compiles the class: the oldest, one in the middle and the newest.
  [TestCase("net2.0", "2")]
  [TestCase("net4.6", "6")]
  [TestCase("net10.0", "14.0")]
  public void EveryProfile_CompilesTheObject(string profile, string language) {
    var text = CSharp("interface K {\n  fun v(): Int\n}\nobject O : K {\n  override fun v(): Int = 5\n}\nfun f(): Int = O.v()", CSharpProfile.All.Single(candidate => candidate.Name == profile));
    Assert.That(GeneratedCSharp.ComplaintsFor(text, profile, language), Is.Empty, text);
  }

  // Lists and maps of an object whose elements are class instances, which the module's initializer
  // computes (#3863): kotlinc 2.4.21 prints 4770 and a.
  [TestCase("fun f(): Long = G.sum()", "4770")]
  [TestCase("fun f(): String = G.nested.getValue(\"se2\").second", "a")]
  public void ACollectionOfAnObject_StartsAtNullUntilTheInitializerRuns(string main, string expected) {
    const string Holder = "object G {\n  val pairs = listOf(1L to \"x\", 2L to \"y\")\n  val nested = mapOf(\"se2\" to (4_761L to \"a\"), \"pro2\" to (4_765L to \"b\"))\n"
      + "  val byPair = mapOf(\"a\" to Pair(1, 2))\n  fun sum(): Long = pairs.sumOf { it.first } + nested.getValue(\"pro2\").first + byPair.getValue(\"a\").second\n}\n";
    Assert.That(GeneratedCSharp.Compile(CSharp(Holder + main), false).Outcome(new("f", [])), Is.EqualTo(expected));
  }

}
