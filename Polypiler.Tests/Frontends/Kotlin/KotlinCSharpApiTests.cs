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
/// The Kotlin API of a file in C# (#2601): a default argument that is a constant an optional parameter,
/// any other an overload without it that computes it at every call; a <c>const val</c> a C# <c>const</c>,
/// a <c>val</c> of a constant <c>static readonly</c>; a private member private; a type nested in a class
/// or an object nested in C# under its Kotlin name. Each is compiled and called from C# as a caller
/// written against the Kotlin API would call it.
/// </summary>
[TestFixture]
public sealed class KotlinCSharpApiTests {

  private static IrModule Import(string source, string file = "Snippet.kt") {
    var result = KotlinFrontend.Import(file, source);
    return result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
  }

  private static string CSharp(string source, CSharpProfile? profile = null, string file = "Snippet.kt")
    => LegalizedCSharp.Emit(Import(source, file), profile ?? CSharpProfile.Default)[0].Content.ReplaceLineEndings("\n");

  /// <summary>The translation with a caller of its own, <c>Caller.Run()</c>, compiled and run.</summary>
  private static object? Run(string source, string caller, string file = "Snippet.kt") {
    var compiled = GeneratedCSharp.Compile(CSharp(source, file: file) + "\npublic sealed class Caller {\n  public static object Run() => " + caller + ";\n}\n", false);
    return compiled.Type("Caller").GetMethod("Run")!.Invoke(null, []);
  }

  private static CSharpProfile Profile(string name) => CSharpProfile.All.Single(candidate => candidate.Name == name);

  // The acceptance scenario: a constant default called without it.
  [Test]
  public void AConstantDefault_IsAnOptionalParameter() {
    const string source = "fun f(a: Int, b: Int = 2): Int = a + b";
    Assert.Multiple(() => {
      Assert.That(Run(source, "Snippet.f(1)"), Is.EqualTo(3));
      Assert.That(Run(source, "Snippet.f(1, 5)"), Is.EqualTo(6));
      Assert.That(CSharp(source), Does.Contain("public static int f(int a, int b = 2)"));
    });
  }

  // A constant of each kind: a negative Long, a Float, a string, a Boolean, a Char and null.
  [Test]
  public void EveryKindOfConstant_IsADefault() {
    const string source = "fun g(a: Long = Long.MIN_VALUE, b: Float = -0.5f, c: String = \"x\", d: Boolean = true, e: Char = 'q', f: Int? = null): String = c";
    var text = CSharp(source);
    var parameters = GeneratedCSharp.Compile(text, false).Method("g").GetParameters();
    Assert.Multiple(() => {
      Assert.That(parameters.All(parameter => parameter.IsOptional), Is.True, text);
      Assert.That(parameters.Select(parameter => parameter.DefaultValue), Is.EqualTo(new object?[] { long.MinValue, -0.5f, "x", true, 'q', null }));
    });
  }

  // A default that is no constant: an overload without it that computes it at every call, seeing the parameters before it and the receiver.
  [Test]
  public void AComputedDefault_IsAnOverloadThatComputesItAtEveryCall() {
    const string source = "class Counter {\n  var calls = 0\n  fun next(): Int {\n    calls += 1\n    return calls\n  }\n  fun f(a: Int, b: Int = next()): Int = a * 10 + b\n}\nfun g(a: Int, b: Int = a + 1): Int = a * b";
    var text = CSharp(source);
    Assert.Multiple(() => {
      Assert.That(Run(source, "Snippet.g(3)"), Is.EqualTo(12));
      Assert.That(Run(source, "Snippet.g(3, 2)"), Is.EqualTo(6));
      // The receiver's state at each call: the first call sees 1, the second 2.
      Assert.That(Run(source, "new Counter() is var c ? c.f(1) * 100 + c.f(1) : 0"), Is.EqualTo(1112));
      Assert.That(text, Does.Contain("public int f(int a) {").Or.Contain("public int f(int a) =>"));
      Assert.That(text, Does.Contain("public static int g(int a) {").Or.Contain("public static int g(int a) =>"));
    });
  }

  // A default after a parameter without one: optional from there on; a computed one before a constant one: the constant
  // optional, an overload for the computed; every parameter defaulted: a call without arguments.
  [Test]
  public void TheDefaults_StartAfterTheLastParameterWithoutOne() {
    const string source = "fun h(a: Int, b: Int = 1, c: Int = 2): Int = a * 100 + b * 10 + c\nfun m(a: Int, b: Int = a * 2, c: Int = 5): Int = a * 100 + b * 10 + c\nfun all(a: Int = 1, b: Int = 2): Int = a * 10 + b";
    var compiled = GeneratedCSharp.Compile(CSharp(source), false);
    var h = compiled.Method("h").GetParameters();
    var ms = compiled.Type("Snippet").GetMethods().Where(method => method.Name == "m").Select(method => method.GetParameters()).OrderBy(parameters => parameters.Length).ToList();
    Assert.Multiple(() => {
      Assert.That(h.Select(parameter => parameter.IsOptional), Is.EqualTo(new[] { false, true, true }));
      Assert.That(ms.Select(parameters => parameters.Length), Is.EqualTo(new[] { 1, 3 }));
      Assert.That(ms[1].Select(parameter => parameter.IsOptional), Is.EqualTo(new[] { false, false, true }));
      Assert.That(Run(source, "Snippet.m(3)"), Is.EqualTo(365));
      Assert.That(Run(source, "Snippet.m(3, 1)"), Is.EqualTo(315));
      Assert.That(Run(source, "Snippet.all()"), Is.EqualTo(12));
      Assert.That(Run(source, "Snippet.h(1, c: 7)"), Is.EqualTo(117));
    });
  }

  // A constructor's constant default; a method's default; a vararg ends the defaults before it.
  [Test]
  public void ConstructorsAndMethods_TakeDefaultsToo() {
    const string source = "class P(val x: Int, val y: Int = 4) {\n  fun scaled(k: Int = 3): Int = (x + y) * k\n}\nfun sum(vararg n: Int): Int = n.sum()";
    Assert.Multiple(() => {
      Assert.That(Run(source, "new P(1).scaled()"), Is.EqualTo(15));
      Assert.That(Run(source, "new P(1, 1).scaled(2)"), Is.EqualTo(4));
    });
  }

  // Before C# 4 no parameter is optional: an overload stands for each default, and every profile compiles the file.
  [TestCase("net2.0", "2")]
  [TestCase("net3.5", "3")]
  [TestCase("net4.6", "6")]
  [TestCase("net10.0", "14.0")]
  public void EveryProfile_CompilesTheDefaults(string profile, string language) {
    const string source = "class P(val x: Int, val y: Int = 4) {\n  fun scaled(k: Int = 3): Int = (x + y) * k\n}\nfun f(a: Int, b: Int = 2, c: Int = 3): Int = a + b + c\nfun g(a: Int, b: Int = a + 1): Int = a * b";
    var text = CSharp(source, Profile(profile));
    Assert.Multiple(() => {
      Assert.That(GeneratedCSharp.ComplaintsFor(text, profile, language), Is.Empty, text);
      Assert.That(text.Contains("int b = 2"), Is.EqualTo(language is not ("2" or "3")), text);
    });
  }

  [TestCase("net2.0")]
  [TestCase("net3.5")]
  public void BeforeCSharp4_OverloadsPassTheConstants(string profile) {
    var text = CSharp("fun f(a: Int, b: Int = 2, c: Int = 3): Int = a + b + c\nclass P(val x: Int, val y: Int = 4)", Profile(profile));
    Assert.Multiple(() => {
      Assert.That(text, Does.Contain("public static int f(int a, int b) {").And.Contain("return f(a, b, 3);"));
      Assert.That(text, Does.Contain("public static int f(int a) {").And.Contain("return f(a, 2, 3);"));
      Assert.That(text, Does.Contain("public P(int x) : this(x, 4)"));
    });
  }

  // A const val is a constant, a val of a constant read-only: of the file, of an object and of a companion.
  [Test]
  public void ConstVals_AreConstantsAndValsReadOnly() {
    const string source = "const val K = 3\nval V = 4\nobject O {\n  const val L = 7L\n  val W = \"w\"\n  var counter = 0\n}\nclass C {\n  companion object {\n    const val NAME = \"c\"\n  }\n}";
    var text = CSharp(source);
    var compiled = GeneratedCSharp.Compile(text, false);
    FieldInfo Field(Type type, string name) => type.GetField(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)!;
    var module = compiled.Type("Snippet");
    Assert.Multiple(() => {
      Assert.That(text, Does.Contain("public const int K = 3;").And.Contain("public static readonly int V = 4;"));
      Assert.That(Field(compiled.Type("O"), "L").IsLiteral && Field(compiled.Type("O"), "L").IsPublic, Is.True);
      Assert.That(Field(compiled.Type("O"), "W").IsInitOnly, Is.True);
      Assert.That(Field(compiled.Type("O"), "counter").IsInitOnly || Field(compiled.Type("O"), "counter").IsLiteral, Is.False);
      Assert.That(Field(compiled.Type("C"), "NAME").IsLiteral, Is.True);
      Assert.That(Field(module, "K").IsLiteral && Field(module, "V").IsInitOnly, Is.True);
    });
  }

  // A private member stays private: of the module's object, of a class, of a private companion; private nested types too.
  [Test]
  public void PrivateMembers_StayPrivate() {
    const string source = "object Tools {\n  private val TABLE = intArrayOf(1, 2, 3)\n  private fun twice(x: Int) = x * 2\n  fun f(i: Int): Int = twice(TABLE[i])\n  data class Range(val lo: Int)\n}\n";
    var compiled = GeneratedCSharp.Compile(CSharp(source, file: "Tools.kt"), false);
    var tools = compiled.Type("Tools");
    var classSource = "class Splitter {\n  private val buffer = IntArray(4)\n  private fun at(i: Int): Int = buffer[i] + UNSET\n  fun read(i: Int): Int = at(i)\n  private class Hidden(val v: Int)\n  fun hidden(): Int = Hidden(3).v\n  private companion object {\n    const val UNSET = -1\n  }\n}";
    var splitter = GeneratedCSharp.Compile(CSharp(classSource), false).Type("Splitter");
    Assert.Multiple(() => {
      Assert.That(tools.GetMethod("twice", BindingFlags.NonPublic | BindingFlags.Static)!.IsPrivate, Is.True);
      Assert.That(tools.GetField("TABLE", BindingFlags.NonPublic | BindingFlags.Static)!.IsPrivate, Is.True);
      Assert.That(tools.GetMethod("f")!.Invoke(null, [2]), Is.EqualTo(6));
      Assert.That(splitter.GetMethod("at", BindingFlags.NonPublic | BindingFlags.Instance)!.IsPrivate, Is.True);
      Assert.That(splitter.GetField("UNSET", BindingFlags.NonPublic | BindingFlags.Static) is { IsPrivate: true, IsLiteral: true }, Is.True);
      Assert.That(splitter.GetNestedType("Hidden", BindingFlags.NonPublic)!.IsNestedPrivate, Is.True);
    });
  }

  // A private variable that nothing reads is internal, as C# warns of a private field only assigned (CS0414);
  // one that is read stays private. Compile fails on any warning, so compiling is half of the check.
  [Test]
  public void APrivateVariableNothingReads_IsInternal() {
    const string source = "private var last = 0\nprivate var kept = 0\nobject Counter {\n  private var hits = 0\n  fun hit() { hits = 1 }\n}\nfun note(x: Int): Int { last = x; kept = x; return kept }\n";
    var compiled = GeneratedCSharp.Compile(CSharp(source), false);
    const BindingFlags hidden = BindingFlags.NonPublic | BindingFlags.Static;
    Assert.Multiple(() => {
      Assert.That(compiled.Type("Counter").GetField("hits", hidden)!.IsAssembly, Is.True);
      Assert.That(compiled.Method("note").DeclaringType!.GetField("last", hidden)!.IsAssembly, Is.True);
      Assert.That(compiled.Method("note").DeclaringType!.GetField("kept", hidden)!.IsPrivate, Is.True);
      Assert.That(compiled.Method("note").Invoke(null, [4]), Is.EqualTo(4));
    });
  }

  // A type nested in the module's object, in a class and in an interface stays nested, under its Kotlin name.
  [Test]
  public void NestedTypes_StayNested() {
    const string cdef = "object Cdef {\n  data class Params(val primary: Int, val damping: Int)\n  fun params(s: Int): Params = Params(s, 3)\n}";
    const string splitter = "class FrameSplitter {\n  sealed interface Probe {\n    data object NotAFrame : Probe\n    data class Frame(val size: Int) : Probe\n  }\n  fun probe(n: Int): Probe = if (n > 0) Probe.Frame(n) else Probe.NotAFrame\n}";
    Assert.Multiple(() => {
      Assert.That(Run(cdef, "Cdef.@params(4).Equals(new Cdef.Params(4, 3))", "Cdef.kt"), Is.EqualTo(true));
      Assert.That(CSharp(cdef, file: "Cdef.kt"), Does.Contain("  public sealed class Params : global::System.IEquatable<Cdef.Params> {").And.Not.Contain("class Cdef_Params"));
      Assert.That(Run(splitter, "new FrameSplitter().probe(2).Equals(new FrameSplitter.Probe.Frame(2)) && ReferenceEquals(new FrameSplitter().probe(0), FrameSplitter.Probe.NotAFrame.Instance)"), Is.EqualTo(true));
    });
  }

  // Before C# 8 an interface holds no type: the types of a sealed interface stand beside it; a class still holds its own.
  [TestCase("net2.0", "2", false)]
  [TestCase("net4.6", "6", false)]
  [TestCase("net10.0", "14.0", true)]
  public void EveryProfile_CompilesTheNestedTypes(string profile, string language, bool inInterface) {
    const string source = "class FrameSplitter {\n  sealed interface Probe {\n    data object NotAFrame : Probe\n    data class Frame(val size: Int) : Probe\n  }\n  class Plain(val n: Int)\n  fun probe(n: Int): Probe = if (n > 0) Probe.Frame(Plain(n).n) else Probe.NotAFrame\n}";
    var text = CSharp(source, Profile(profile));
    Assert.Multiple(() => {
      Assert.That(GeneratedCSharp.ComplaintsFor(text, profile, language), Is.Empty, text);
      Assert.That(text.Contains("FrameSplitter.Probe.Frame"), Is.EqualTo(inInterface), text);
      Assert.That(text, Does.Contain("FrameSplitter.Plain"));
    });
  }

  // Two nested types of one name in two classes, and one named like a type of the file: each keeps a name of its own.
  [Test]
  public void NestedNames_StayUnique() {
    const string source = "class Item(val v: Int)\nclass A {\n  class Item(val a: Int)\n  class Node(val n: Int)\n  fun f(): Int = Item(1).a + Node(2).n\n}\nclass B {\n  class Node(val m: Int)\n  fun g(): Int = Node(3).m\n}\nfun top(): Int = Item(4).v + A().f() + B().g()";
    Assert.That(Run(source, "Snippet.top()"), Is.EqualTo(10));
  }

  // C# that reads a private member, or assigns a const, does not compile.
  [TestCase("object Tools {\n  private fun twice(x: Int) = x * 2\n  fun f(x: Int) = twice(x)\n}", "Tools.twice(1)", "CS0122")]
  [TestCase("const val K = 3\nfun f(): Int = K", "Snippet.K = 4", "CS0131")]
  [TestCase("class C {\n  private companion object {\n    const val UNSET = -1\n  }\n  fun f(): Int = UNSET\n}", "C.UNSET", "CS0122")]
  public void ACallerBreakingTheApi_DoesNotCompile(string source, string statement, string error) {
    var text = CSharp(source) + "\npublic sealed class Caller {\n  public static void Run() {\n    " + statement + ";\n  }\n}\n";
    if (source.StartsWith("object Tools", StringComparison.Ordinal))
      text = CSharp(source, file: "Tools.kt") + "\npublic sealed class Caller {\n  public static void Run() {\n    " + statement + ";\n  }\n}\n";

    Assert.That(() => GeneratedCSharp.Compile(text, false), Throws.InvalidOperationException.With.Message.Contains(error));
  }

}
