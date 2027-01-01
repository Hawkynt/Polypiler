using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Cli;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary>
/// An object, a companion and an object with supertypes are initialized on their first use, as Kotlin
/// initializes them (#3879): a read of a static, a call of a function, an instance of a companion's class.
/// The side effects of the initializers happen there, once, and an object never used is never
/// initialized; an <c>init</c> block runs in source order with the properties around it. The C# is
/// compiled and run; the lines it prints are those kotlinc 2.4.21 prints for the same program with
/// <c>main</c> for <c>f</c>.
/// </summary>
[TestFixture, NonParallelizable]
public sealed class KotlinObjectInitTests {

  private static IrModule Import(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    return result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
  }

  /// <summary>The lines <c>f</c> of the program prints in C#, each ended by '~'.</summary>
  private static string Printed(string source) {
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(Import(source), CSharpProfile.Default)[0].Content, false);
    using var output = new StringWriter(CultureInfo.InvariantCulture) { NewLine = "~" };
    var previous = Console.Out;
    try {
      Console.SetOut(output);
      compiled.Method("f").Invoke(null, []);
    } finally {
      Console.SetOut(previous);
    }

    return output.ToString();
  }

  // An object whose superclass prints where it is constructed (#3967), as kotlinc 2.4.21 on JDK 27 prints it: after the line
  // before its first use, and never where nothing uses it.
  private const string Derived = "abstract class B(val k: Int) {\n  init { println(\"B \" + k) }\n  abstract fun v(): Int\n}\n"
    + "fun k(): Int {\n  println(\"k\")\n  return 3\n}\nobject O : B(k()) {\n  init { println(\"O\") }\n  override fun v(): Int = k + P.v()\n}\n"
    + "object P : B(5) {\n  override fun v(): Int = k\n}\nobject U : B(9) {\n  override fun v(): Int = 0\n}\n"
    + "fun f() {\n  println(\"main\")\n  val o: B = O\n  println(\"made\")\n  println(o.v())\n  println(O.v())\n}";

  private const string DerivedPrints = "main~k~B 3~O~made~B 5~8~8~";

  [Test]
  public void AnObjectWithASuperclass_IsMadeOnItsFirstUse() {
    var lines = new List<string>();
    IrInterpreter.Instantiate(Import(Derived), lines.Add).Call("f");
    Assert.Multiple(() => {
      Assert.That(string.Concat(lines.Select(line => line + "~")), Is.EqualTo(DerivedPrints), "the interpreter");
      Assert.That(Printed(Derived), Is.EqualTo(DerivedPrints), "C#");
    });
  }

  [Test, Category("EndToEnd")]
  public void OnNode_AnObjectWithASuperclass_IsMadeOnItsFirstUse() {
    var directory = Directory.CreateTempSubdirectory("polypiler-instances-").FullName;
    try {
      using var error = new StringWriter(CultureInfo.InvariantCulture);
      var written = TranslateCommand.Emit(Import(Derived), new Dictionary<string, string> { ["--to"] = "javascript", ["--output"] = directory }, TextWriter.Null, error);
      Assert.That(written, Is.Zero, error.ToString());
      var runner = Path.Combine(directory, "run.mjs");
      File.WriteAllText(runner, $"const m = await import({JsonSerializer.Serialize(new Uri(Directory.GetFiles(directory, "*.mjs")[0]).AbsoluteUri)});\nm.f();\n");
      using var node = Process.Start(new ProcessStartInfo("node", [runner]) { RedirectStandardOutput = true, RedirectStandardError = true })!;
      var problems = node.StandardError.ReadToEndAsync();
      var output = node.StandardOutput.ReadToEnd();
      node.WaitForExit();
      Assert.That(output.ReplaceLineEndings("~"), Is.EqualTo(DerivedPrints), problems.Result);
    } finally {
      Directory.Delete(directory, true);
    }
  }

  private const string Objects = "object E {\n  val a = N.b.also { println(\"E.a \" + it) } + 1\n}\n\nobject N {\n  val b = 41.also { println(\"N.b \" + it) }\n}\n\n"
    + "object Never {\n  val c = 3.also { println(\"Never.c \" + it) }\n}\n\n";

  // The object read first prints after the line before its use; the one it reads before it; one never used never.
  [Test]
  public void AnObject_IsInitializedOnItsFirstUse()
    => Assert.That(Printed(Objects + "fun f() {\n  println(\"main\")\n  println(E.a)\n}"), Is.EqualTo("main~N.b 41~E.a 41~42~"));

  // A second use initializes nothing again.
  [Test]
  public void AnObjectUsedTwice_IsInitializedOnce()
    => Assert.That(Printed(Objects + "fun f() {\n  println(E.a)\n  println(E.a)\n}"), Is.EqualTo("N.b 41~E.a 41~42~42~"));

  // A call of a function of the object is a use of it, before its arguments.
  [Test]
  public void ACallOfAFunction_InitializesTheObject()
    => Assert.That(Printed("object O {\n  val x = 1.also { println(\"O \" + it) }\n  fun g(): Int = 2\n}\n\nfun f() {\n  println(\"before g\")\n  println(O.g())\n  println(O.x)\n}"),
      Is.EqualTo("before g~O 1~2~1~"));

  // init blocks run in source order with the properties around them; a val without an initializer they assign.
  [Test]
  public void InitBlocks_RunInSourceOrder()
    => Assert.That(Printed("object I {\n  val a: Int\n  val b: String\n  init {\n    println(\"I init\")\n    a = 5\n  }\n  var c = 1\n  init {\n    c = 2\n    b = \"b$c\"\n  }\n}\n\n"
      + "fun f() {\n  println(\"before I\")\n  println(\"${I.a} ${I.b} ${I.c}\")\n}"), Is.EqualTo("before I~I init~5 b2 2~"));

  // An init block before a property's initializer: the initializer has the last word, as in Kotlin.
  [Test]
  public void APropertyAfterAnInitBlock_KeepsItsInitializer()
    => Assert.That(Printed("object W {\n  init {\n    println(\"W\")\n  }\n  var x = 1\n}\n\nfun f() {\n  W.x = W.x + 1\n  println(W.x)\n}"), Is.EqualTo("W~2~"));

  // A companion is initialized with its class: by the first instance, before the next line.
  [Test]
  public void ACompanion_IsInitializedByTheFirstInstance()
    => Assert.That(Printed("class C(val n: Int) {\n  companion object {\n    val k = 10.also { println(\"C.k \" + it) }\n  }\n}\n\nfun f() {\n  println(\"main\")\n  val c = C(1)\n  println(\"made\")\n  println(c.n + C.k)\n}"),
      Is.EqualTo("main~C.k 10~made~11~"));

  // An object with supertypes makes its instance on its first use in C#.
  [Test]
  public void AnObjectWithSupertypes_IsMadeOnItsFirstUse()
    => Assert.That(Printed("interface Shape {\n  fun area(): Int\n}\n\nobject Square : Shape {\n  init {\n    println(\"Square\")\n  }\n  override fun area(): Int = 4\n}\n\n"
      + "fun f() {\n  println(\"before Square\")\n  val s: Shape = Square\n  println(s.area())\n}"), Is.EqualTo("before Square~Square~4~"));

  // A const val is the constant: reading it initializes nothing.
  [Test]
  public void AConstVal_InitializesNothing()
    => Assert.That(Printed("object K {\n  const val LIMIT = 7\n  val x = 1.also { println(\"K \" + it) }\n}\n\nfun f() {\n  println(K.LIMIT)\n}"), Is.EqualTo("7~"));

  // Every initializer pure: the object has no initializer of its own and no guard, and prints what
  // kotlinc prints for the same program.
  [Test]
  public void APureObject_HasNoInitializer() {
    const string source = "object K {\n  val a = 2 * 21\n  val s = \"x\" + a\n}\n\nfun f() {\n  println(K.a)\n  println(K.s)\n}";
    var module = Import(source);
    Assert.Multiple(() => {
      Assert.That(module.Functions.Where(function => function.Name.EndsWith(".kotlin_initialize", StringComparison.Ordinal)), Is.Empty);
      Assert.That(module.Globals.Where(global => global.Name.EndsWith(".kotlin_initialized", StringComparison.Ordinal)), Is.Empty);
      Assert.That(Printed(source), Is.EqualTo("42~x42~"));
    });
  }

  // An initializer with an effect keeps its object lazy: the guard runs at the first use, after the
  // lines before it, in the order of #3879.
  [Test]
  public void AnEffectfulInitializer_KeepsTheObjectLazy() {
    const string source = "object K {\n  val a = 1.also { println(\"K.a \" + it) }\n}\n\nfun f() {\n  println(\"m\")\n  println(K.a)\n}";
    var module = Import(source);
    Assert.Multiple(() => {
      Assert.That(module.Functions.Select(function => function.Name), Has.Member("K.kotlin_initialize"));
      Assert.That(module.Globals.Select(global => global.Name), Has.Member("K.kotlin_initialized"));
      Assert.That(Printed(source), Is.EqualTo("m~K.a 1~1~"));
    });
  }

  // An initializer that reads a top-level `var` reads mutable state: the value is made at the first use
  // of the object, after the write, as kotlinc makes it - not when the module is loaded.
  [Test]
  public void AnInitializerThatReadsAVariable_StaysLazy() {
    const string source = "var top = 1\nobject K {\n  val a = top + 1\n}\n\nfun f() {\n  top = 5\n  println(K.a)\n}";
    Assert.That(Printed(source), Is.EqualTo("6~"));
  }

  // An empty `init` block of an object whose initializers are all pure adds nothing: the object stays
  // eager, with no initializer and no guard.
  // Objects and a companion that read variables, elements and a list of the file, of another object and of their own, as kotlinc 2.4.21 prints them.
  private const string Readers = "var count = 1\n"
    + "val table = intArrayOf(1, 2, 3)\n"
    + "val names = mutableListOf(\"a\")\n"
    + "object C { val at = count; val n = table.size }\n"
    + "object D { val at = count; val list = intArrayOf(count, 2, 3); init { count += 10 }; val after = count }\n"
    + "object T { val first = table[0]; val many = names.size; val text = \"c$count\" }\n"
    + "object V { var v = 1 }\n"
    + "object W { val w = V.v + 1 }\n"
    + "class K { companion object { val at = count * 2; val fix = 7 } }\n"
    + "object Own { var a = 1; val b = a + 1; init { a = 5 }; val c = a; val arr = intArrayOf(a, 1) }\n"
    + "object Lazy { val x = count; fun g() = x + 1 }\n"
    + "object Two { val x = Lazy.x + count }\n"
    + "fun f() {\n"
    + "count = 4; println(C.at); println(C.n)\n"
    + "  println(D.at); println(D.list[0]); println(D.after); println(count)\n"
    + "  table[0] = 9; names.add(\"b\"); println(T.first); println(T.many); println(T.text)\n"
    + "  V.v = 6; println(W.w)\n"
    + "  println(K.at); println(K.fix)\n"
    + "  Own.a = 8; println(Own.b); println(Own.c); println(Own.arr[0]); println(Own.a)\n"
    + "  count = 30; println(Lazy.g()); count = 31; println(Lazy.x); println(Two.x)\n"
    + "}\n";

  private const string ReadersPrint = "4~3~4~4~14~14~9~2~c14~7~28~7~2~5~5~8~31~30~61~";

  [Test]
  public void AnObjectThatReadsWhatMayChange_ReadsItOnItsFirstUse() {
    var lines = new List<string>();
    IrInterpreter.Instantiate(Import(Readers), lines.Add).Call("f");
    Assert.That(string.Concat(lines.Select(line => line + "~")), Is.EqualTo(ReadersPrint), "the interpreter");
    Assert.That(Printed(Readers), Is.EqualTo(ReadersPrint), "C#");
  }

  /// <summary>A property that reads a <c>val</c>, an array itself or an earlier static of its object needs no first use.</summary>
  [TestCase("val n = 3\nobject O { val p = n + 1 }")]
  [TestCase("val t = intArrayOf(1, 2)\nobject O { val p = t }\nfun g() { t[0] = 5 }")]
  [TestCase("object O { var a = 1; val p = a + 1 }")]
  public void APropertyThatReadsNothingThatChanges_StaysStatic(string source)
    => Assert.That(Import(source).Functions.Select(function => function.Name), Has.None.Contains("kotlin_initialize"));

  [Test]
  public void AnEmptyInitBlockOfAPureObject_KeepsItEager() {
    const string source = "object K {\n  val a = 2 * 21\n  val s = \"x\" + a\n  init {\n  }\n}\n\nfun f() {\n  println(K.a)\n  println(K.s)\n}";
    var module = Import(source);
    Assert.Multiple(() => {
      Assert.That(module.Functions.Where(function => function.Name.EndsWith(".kotlin_initialize", StringComparison.Ordinal)), Is.Empty);
      Assert.That(Printed(source), Is.EqualTo("42~x42~"));
    });
  }

  // An initializer that gives only pure values to the statics of the object itself needs no guard: the
  // module's initializer gives the values, and the object keeps no initializer of its own.
  [Test]
  public void AnInitializerOfPureAssignments_HasNoGuard() {
    const string source = "object K {\n  val a: Int\n  init {\n    a = 42\n  }\n}\n\nfun f() {\n  println(K.a)\n}";
    var module = Import(source);
    Assert.Multiple(() => {
      Assert.That(module.Functions.Where(function => function.Name.EndsWith(".kotlin_initialize", StringComparison.Ordinal)), Is.Empty);
      Assert.That(module.Globals.Where(global => global.Name.EndsWith(".kotlin_initialized", StringComparison.Ordinal)), Is.Empty);
      Assert.That(Printed(source), Is.EqualTo("42~"));
    });
  }

  // The initializer of a property of the file reaches the object through a function: the object's values
  // are there before it runs, whichever of the two the file declares first.
  [TestCase("var seen = 0\nval t = g().also { seen = it }\nobject K {\n  val a: Int\n  init {\n    a = 42\n  }\n}\nfun g(): Int = K.a\n\nfun f() {\n  println(t)\n}", TestName = "{m}(declared below)")]
  [TestCase("object K {\n  val a: Int\n  init {\n    a = 42\n  }\n}\nfun g(): Int = K.a\nvar seen = 0\nval t = g().also { seen = it }\n\nfun f() {\n  println(t)\n}", TestName = "{m}(declared above)")]
  public void APureObject_HasItsValuesBeforeThePropertiesOfTheFile(string source)
    => Assert.That(Printed(source), Is.EqualTo("42~"));

  // The object's initializer reads a property of the file, which has its value by then.
  [Test]
  public void AnObjectThatReadsAPropertyOfTheFile_SeesItsValue()
    => Assert.That(Printed("fun g(): Int = 41\nval t = g()\nobject K {\n  val a: Int\n  init {\n    a = t + 1\n  }\n}\n\nfun f() {\n  println(K.a)\n}"), Is.EqualTo("42~"));

  // An init block that reads an object declared further down initializes that one inside its own.
  [Test]
  public void AnInitBlock_ReadsALaterObject()
    => Assert.That(Printed("object E {\n  val a: Int\n  init {\n    println(\"E init\")\n    a = N.b + 1\n  }\n}\n\nobject N {\n  val b: Int\n  init {\n    println(\"N init\")\n    b = 41\n  }\n}\n\nfun f() {\n  println(\"main\")\n  println(E.a)\n}"),
      Is.EqualTo("main~E init~N init~42~"));

  // The superclass is initialized before its subclass, by an instance and by a function of the companion alike.
  [TestCase("val d = D(1)\n  println(\"made\")", "m~B.k 5~D.j 6~made~")]
  [TestCase("println(D.g())", "m~B.k 5~D.j 6~3~")]
  public void ASuperclass_IsInitializedFirst(string use, string expected)
    => Assert.That(Printed("open class B(val n: Int) {\n  companion object {\n    val k = 5.also { println(\"B.k \" + it) }\n  }\n}\n\nclass D(n: Int) : B(n) {\n  companion object {\n    val j = 6.also { println(\"D.j \" + it) }\n    fun g(): Int = 3\n  }\n}\n\n"
      + "fun f() {\n  println(\"m\")\n  " + use + "\n}"), Is.EqualTo(expected));

  // The constructor of the superclass of an object reads the companion, whichever of the two a target makes first.
  [Test]
  public void TheSuperclassOfAnObject_IsInitializedBeforeItsConstructorReadsIt()
    => Assert.That(Printed("open class B(val n: Int) {\n  val w = n + k\n  companion object {\n    val k = 5.also { println(\"B.k \" + it) }\n  }\n}\n\nobject Q : B(3)\n\nfun f() {\n  println(\"m\")\n  println(Q.w)\n}"), Is.EqualTo("m~B.k 5~8~"));

  // A reference to a function or a property holds the object, so making it initializes the object.
  [TestCase("O::g", "Int")]
  [TestCase("O::x", "")]
  public void AReference_InitializesTheObject(string reference, string parameter)
    => Assert.That(Printed("object O {\n  val x = 1.also { println(\"O \" + it) }\n  fun g(n: Int): Int = n\n}\n\nfun ap(h: (" + parameter + ") -> Int): Int {\n  println(\"ap\")\n  return h(" + (parameter.Length > 0 ? "1" : "") + ")\n}\n\nfun f() {\n  println(\"m\")\n  println(ap(" + reference + "))\n}"),
      Is.EqualTo("m~O 1~ap~1~"));

  // A read that initializes the object first keeps the type Char, as does one an init block assigns.
  [Test]
  public void AChar_StaysACharacter()
    => Assert.That(Printed("object O {\n  val c = 'x'.also { println(\"O \" + it) }\n  val d: Char\n  init {\n    d = 'y'\n  }\n}\n\nfun f() {\n  println(O.c)\n  println(\"${O.d}\")\n}"), Is.EqualTo("O x~x~y~"));

  // An init block names the object this; a nullable property has no value before it.
  [Test]
  public void AnInitBlock_AssignsThroughThisAndANullable()
    => Assert.That(Printed("class V(val n: Int)\n\nobject O {\n  var a: Int\n  val v: V?\n  init {\n    this.a = 4\n    this.a += 1\n    this.g()\n    v = V(3)\n  }\n  fun g() {\n    println(\"g\" + a)\n  }\n}\n\nfun f() {\n  println(O.a)\n  println(O.v?.n ?: 0)\n}"), Is.EqualTo("g5~5~3~"));

  // Statics are assigned in source order: a function the first one calls reads the later ones at zero, a const val at its value.
  [TestCase("val a = g()\n  val z = 5\n  const val c = 7\n  fun g(): Int = z * 100 + c", "7~5~")]
  [TestCase("val a = g()\n  var z = 5\n  fun g(): Int {\n    z = 9\n    return 1\n  }", "1~5~")]
  public void Statics_AreAssignedInSourceOrder(string members, string expected)
    => Assert.That(Printed("object O {\n  " + members + "\n}\n\nfun f() {\n  println(O.a)\n  println(O.z)\n}"), Is.EqualTo(expected));

  // An init block fills an array the object makes.
  [Test]
  public void AnInitBlock_FillsAnArray()
    => Assert.That(Printed("object O {\n  val t = IntArray(5)\n  init {\n    println(\"fill\")\n    for (i in 0 until 5) t[i] = i * i\n  }\n}\n\nfun f() {\n  println(\"m\")\n  println(O.t[4])\n}"), Is.EqualTo("m~fill~16~"));

  // A class in the object steps its property, after its initializer.
  [Test]
  public void AStep_InAClassOfTheObject()
    => Assert.That(Printed("object O {\n  var x = 1.also { println(\"O \" + it) }\n  class P {\n    fun q(): Int = x++\n  }\n}\n\nfun f() {\n  val p = O.P()\n  println(\"p\")\n  println(p.q())\n  println(O.x)\n}"), Is.EqualTo("p~O 1~1~2~"));

  // The statements move out of the module's initializer into the object's, a static method of its class.
  [Test]
  public void TheObjectsStatements_AreItsOwnInitializer() {
    var module = Import(Objects + "fun f(): Int = E.a");
    var initializers = module.Functions.Where(function => function.Name.EndsWith(".kotlin_initialize", StringComparison.Ordinal)).Select(function => function.Name).ToList();
    Assert.Multiple(() => {
      Assert.That(initializers, Is.EquivalentTo(new[] { "E.kotlin_initialize", "N.kotlin_initialize", "Never.kotlin_initialize" }));
      Assert.That(module.Initializer, Is.Null);
      Assert.That(module.Globals.Select(global => global.Name), Has.Member("E.kotlin_initialized"));
    });
  }

  // An init block of the file's own object, and an array property an init block assigns, are refused.
  [TestCase("object Snippet {\n  init {\n    println(1)\n  }\n}\nfun f(): Int = 1", "an init block of the file's object")]
  [TestCase("enum class E {\n  P;\n  companion object {\n    init {\n      println(1)\n    }\n  }\n}\nfun f(): Int = 1", "the companion of an enum class")]
  [TestCase("object A {\n  val xs: IntArray\n  init {\n    xs = IntArray(2)\n  }\n}\nfun f(): Int = A.xs.size", "the array property 'xs' that an init block assigns")]
  public void OutsideTheSubset_IsRefused(string source, string message) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    Assert.Multiple(() => {
      Assert.That(result.Module, Is.Null);
      Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains(message), string.Join(Environment.NewLine, result.Diagnostics));
    });
  }

}
