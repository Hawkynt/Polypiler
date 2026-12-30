using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary>
/// <c>run</c>, <c>apply</c> and <c>with</c> over a <c>java.util.Properties</c> (#4032): the members of #4007 unqualified in
/// the lambda, in lambdas inlined in it too, as MediaDroyd's <c>Properties().apply { file.inputStream().use { load(it) } }</c>
/// has them. Every expected text is what kotlinc 2.4.21 on openjdk 27 printed for the same code, the file case under a
/// temporary folder that is <c>/fixed/pr</c> of the fixed host here.
/// </summary>
[TestFixture]
public sealed class KotlinPropertiesReceiverTests {

  private const string Imports = "import java.io.ByteArrayInputStream\nimport java.io.File\nimport java.util.Properties\n";

  private static readonly Dictionary<string, string> _none = [];

  private static IrModule Import(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", Imports + source);
    return result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
  }

  private static string Run(string source, string argument)
    => (string)IrInterpreter.InstantiateHosted(Import(source), new FixedHost([], _none)).Call("f", [argument])!;

  private static string Diagnostics(string source) => string.Join("\n", KotlinFrontend.Import("Snippet.kt", Imports + source).Diagnostics.Select(diagnostic => diagnostic.ToString()));

  private const string Applied = "fun f(p: String): String {\n  val q = Properties().apply { setProperty(\"a\", \"1\"); setProperty(\"b\", p) }\n  return \"${q.size} ${q.getProperty(\"b\")}\"\n}";
  private const string Made = "fun made(t: String): Properties = Properties().apply {\n  setProperty(\"title\", t)\n  setProperty(\"state\", \"DONE\")\n}\nfun f(p: String): String = made(p).run { getProperty(\"title\") + \" \" + getProperty(\"state\") + \" \" + size }";
  private const string Loaded = "fun f(p: String): String {\n  val q = Properties().apply { ByteArrayInputStream(p.toByteArray()).use { load(it) } }\n  return q.getProperty(\"a\") + \" \" + q.getProperty(\"b\")\n}";
  private const string FromFile = "fun f(p: String): String {\n  val file = File(p, \"s.properties\")\n  val before = Properties().apply { if (file.exists()) file.inputStream().use { load(it) } }.size\n  File(p).mkdirs()\n  file.writeText(\"k=v\")\n  val after = Properties().apply { if (file.exists()) file.inputStream().use { load(it) } }\n  return \"$before ${after.getProperty(\"k\")}\"\n}";
  private const string Branches = "fun f(p: String): String {\n  val opt: String? = if (p.isEmpty()) null else p\n  val q = Properties().apply {\n    if (p.length > 1) setProperty(\"x\", \"y\")\n    opt?.also { setProperty(\"o\", it) }\n  }\n  return \"${q.getProperty(\"x\")} ${q.getProperty(\"o\")} ${q.size}\"\n}";
  private const string BranchesLet = "fun f(p: String): String {\n  val opt: String? = if (p.isEmpty()) null else p\n  val q = Properties().apply {\n    if (p.length > 1) setProperty(\"x\", \"y\")\n    opt?.let { setProperty(\"o\", it) }\n  }\n  return \"${q.getProperty(\"x\")} ${q.getProperty(\"o\")} ${q.size}\"\n}";
  private const string Cache = "fun f(p: String): String {\n  val message: String? = if (p.length > 1) p else null\n  val q = Properties().apply {\n    setProperty(\"title\", \"t\")\n    message?.let { setProperty(\"message\", it) }\n  }\n  return \"${q.getProperty(\"message\")} ${q.size}\"\n}";
  private const string RunWith = "fun f(p: String): String {\n  val q = Properties()\n  q.setProperty(\"a\", p)\n  val r = q.run { getProperty(\"a\") + size }\n  val w = with(q) { containsKey(\"a\") && !isEmpty() }\n  return \"$r $w\"\n}";
  private const string This = "fun f(p: String): String {\n  val q = Properties().apply {\n    this.setProperty(\"t\", p)\n    this@apply.remove(\"t\")\n  }\n  return \"${q.getProperty(\"t\")} ${q.isEmpty()}\"\n}";
  private const string Names = "fun f(p: String): String = Properties().run {\n  setProperty(\"b\", p)\n  setProperty(\"a\", p)\n  stringPropertyNames().sortedBy { it }.joinToString()\n}";
  private const string Previous = "fun f(p: String): String = Properties().run {\n  setProperty(\"k\", \"1\")\n  val old = setProperty(\"k\", p)\n  \"$old ${getProperty(\"k\")} ${getProperty(\"z\", \"d\")} ${remove(\"k\")} $size\"\n}";
  private const string Hidden = "fun f(p: String): String {\n  var log = \"\"\n  val q = Properties().apply {\n    fun setProperty(a: String, b: String) { log += a + b }\n    setProperty(\"k\", p)\n  }\n  return \"$log ${q.size}\"\n}";
  private const string Inner = "fun f(p: String): String {\n  val sb = StringBuilder()\n  val q = Properties().apply { StringBuilder(p).apply { setProperty(\"n\", length.toString()); sb.append(this) } }\n  return \"${q.getProperty(\"n\")} $sb\"\n}";
  private const string Outer = "fun f(p: String): String = StringBuilder(\"<\").apply { Properties().apply { setProperty(\"a\", p); append(getProperty(\"a\")) } }.append(\">\").toString()";

  [TestCase(Applied, "2", "2 2", TestName = "{m}(Applied)")]
  [TestCase(Made, "x", "x DONE 2", TestName = "{m}(Made)")]
  [TestCase(Loaded, "a=1\nb=2", "1 2", TestName = "{m}(Loaded)")]
  [TestCase(FromFile, "/fixed/pr", "0 v", TestName = "{m}(FromFile)")]
  [TestCase(Branches, "ab", "y ab 2", TestName = "{m}(Branches, two)")]
  [TestCase(Branches, "", "null null 0", TestName = "{m}(Branches, empty)")]
  [TestCase(BranchesLet, "ab", "y ab 2", TestName = "{m}(BranchesLet, ab)")]
  [TestCase(BranchesLet, "", "null null 0", TestName = "{m}(BranchesLet, empty)")]
  [TestCase(BranchesLet, "x", "null x 1", TestName = "{m}(BranchesLet, x)")]
  [TestCase(Cache, "ab", "ab 2", TestName = "{m}(Cache, ab)")]
  [TestCase(Cache, "", "null 1", TestName = "{m}(Cache, empty)")]
  [TestCase(RunWith, "1", "11 true", TestName = "{m}(RunWith)")]
  [TestCase(This, "v", "null true", TestName = "{m}(This)")]
  [TestCase(Names, "1", "a, b", TestName = "{m}(Names)")]
  [TestCase(Previous, "2", "1 2 d 2 0", TestName = "{m}(Previous)")]
  [TestCase(Hidden, "v", "kv 0", TestName = "{m}(Hidden)")]
  [TestCase(Inner, "abc", "3 abc", TestName = "{m}(Inner)")]
  [TestCase(Outer, "q", "<q>", TestName = "{m}(Outer)")]
  public void TheMembersOfTheProperties_AreTheLambdasOwn_AsUnderKotlinc(string source, string argument, string expected)
    => Assert.That(Run(source, argument), Is.EqualTo(expected));

  [Test]
  public void InCSharp_TheMembersOfTheProperties_AreTheLambdasOwn() {
    var source = Imports + Applied.Replace("fun f(", "fun g(", StringComparison.Ordinal) + "\n" + Loaded.Replace("fun f(", "fun h(", StringComparison.Ordinal)
      + "\nfun f(): String = g(\"2\") + \"|\" + h(\"a=1\\nb=2\")";
    var result = KotlinFrontend.Import("Snippet.kt", source);
    var text = LegalizedCSharp.Emit(result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics)), CSharpProfile.Default)[0].Content;
    Assert.That(GeneratedCSharp.Compile(text, false).Method("f").Invoke(null, []), Is.EqualTo("2 2|1 2"));
  }

  private const string Store = "fun store(o: Int, c: String) { }\nfun f(p: String): String = Properties().run { store(System.out, p); \"x\" }";
  private const string Keys = "fun keys(): String = \"top\"\nfun f(p: String): String = Properties().run { keys().toString() }";
  private const string ForEach = "fun f(p: String): String { var n = 0; Properties().apply { forEach { _, _ -> n++ } }; return n.toString() }";
  private const string RemoveValue = "fun f(p: String): String = Properties().run { remove(\"k\", p).toString() }";
  private const string MaybeNull = "fun f(p: String): String {\n  val q: Properties? = if (p.isEmpty()) null else Properties()\n  return with(q) { \"x\" }\n}";
  private const string Entries = "val entries = 9\nfun f(p: String): String = Properties().run { entries.toString() }";

  [TestCase(Store, "the member 'store' of java.util.Properties is outside the imported subset", TestName = "{m}(store)")]
  [TestCase(Keys, "the member 'keys' of java.util.Properties is outside the imported subset", TestName = "{m}(keys)")]
  [TestCase(ForEach, "the member 'forEach' of java.util.Properties is outside the imported subset", TestName = "{m}(forEach)")]
  [TestCase(RemoveValue, "the member 'remove' of java.util.Properties is outside the imported subset", TestName = "{m}(remove of a value)")]
  [TestCase(MaybeNull, "with of a receiver that may be null is outside the imported subset", TestName = "{m}(may be null)")]
  [TestCase(Entries, "the member 'entries' of java.util.Properties is outside the imported subset", TestName = "{m}(entries)")]
  public void AMemberOfThePropertiesTheSubsetDoesNotHave_IsRefusedAndNotTakenFromOutside(string source, string named)
    => Assert.That(Diagnostics(source), Does.Contain(named));

  private const string Maybe = "fun maybe(p: String): Properties? { if (p.isEmpty()) return null; val q = Properties(); q.setProperty(\"a\", p); return q }\n";
  private const string ByCall = Maybe + "fun f(p: String): String { val q = maybe(p); if (q != null) return q.run { getProperty(\"a\") }; return \"none\" }";
  private const string InText = Maybe + "fun f(p: String): String { val q = maybe(p); val sb = StringBuilder(\"<\"); if (q != null) q.apply { sb.apply { append(getProperty(\"a\")) } }; return sb.toString() }";
  private const string InNewText = Maybe + "fun f(p: String): String { val q = maybe(p); return if (q != null) with(q) { StringBuilder(\"<\").run { append(getProperty(\"a\")); toString() } } else \"none\" }";
  private const string InBuiltText = Maybe + "fun f(p: String): String { val q = maybe(p); return if (q != null) with(q) { buildString { append(getProperty(\"a\")) } } else \"none\" }";
  private const string InFile = Maybe + "fun f(p: String): String { val q = maybe(p); return if (q != null) with(q) { File(\"/x\").run { name + size } } else \"none\" }";
  private const string SameName = Maybe + "fun f(p: String): String { val q = maybe(p); return if (q != null) with(q) { val size = size; for (i in 1..size) setProperty(\"k$i\", \"v\"); \"$size\" } else \"none\" }";
  private const string InLocalFunction = Maybe + "fun f(p: String): String { val q = maybe(p); return if (q != null) with(q) { fun n(): Int = size; \"${n()}\" } else \"none\" }";
  private const string InCatch = Maybe + "fun f(p: String): String { val q = maybe(p); return if (q != null) with(q) { try { \"x\".toInt().toString() } catch (e: NumberFormatException) { getProperty(\"a\") } } else \"none\" }";

  [TestCase(ByCall, "v", "v", TestName = "{m}(ByCall)")]
  [TestCase(ByCall, "", "none", TestName = "{m}(ByCall, null)")]
  [TestCase(InText, "v", "<v", TestName = "{m}(InText)")]
  [TestCase(InText, "", "<", TestName = "{m}(InText, null)")]
  [TestCase(InNewText, "v", "<v", TestName = "{m}(InNewText)")]
  [TestCase(InBuiltText, "v", "v", TestName = "{m}(InBuiltText)")]
  [TestCase(InFile, "v", "x1", TestName = "{m}(InFile)")]
  [TestCase(SameName, "v", "1", TestName = "{m}(SameName)")]
  [TestCase(InLocalFunction, "v", "1", TestName = "{m}(InLocalFunction)")]
  [TestCase(InCatch, "v", "v", TestName = "{m}(InCatch)")]
  public void AReceiverOnlyASmartCastMakesNoNull_IsProvenByAMemberNothingElseHas(string source, string argument, string expected)
    => Assert.That(Run(source, argument), Is.EqualTo(expected));

  // kotlinc takes each of these for a null, too: the function or the property is another's.
  private const string OfTheClass = Maybe + "class C { fun isEmpty(): Boolean = false\n fun t(q: Properties?): Boolean = q.run { isEmpty() } }\nfun f(p: String): String = C().t(maybe(p)).toString()";
  private const string OfAnObject = Maybe + "object O { fun isEmpty(): Boolean = false\n fun t(q: Properties?): Boolean = q.run { isEmpty() } }\nfun f(p: String): String = O.t(maybe(p)).toString()";
  private const string OfAFurther = Maybe + "fun f(p: String): String { val q = maybe(p); return StringBuilder(p).run { with(q) { isEmpty() } }.toString() }";
  private const string OfAnInner = Maybe + "fun f(p: String): String { val q = maybe(p); return with(q) { StringBuilder(\"x\").run { isEmpty() } }.toString() }";
  private const string ThisOfAnInner = Maybe + "fun f(p: String): String { val q = maybe(p); return with(q) { StringBuilder(\"x\").run { this.length } }.toString() }";
  private const string OfABuilder = Maybe + "fun f(p: String): String { val q = maybe(p); return with(q) { buildList { add(1); add(size) } }.toString() }";
  private const string OfAnUnknown = Maybe + "fun text(): StringBuilder = StringBuilder(\"x\")\nfun f(p: String): String { val q = maybe(p); return with(q) { text().run { isEmpty() } }.toString() }";
  private const string OfALocal = Maybe + "fun f(p: String): String { val q = maybe(p); return with(q) { fun isEmpty(): Boolean = false; isEmpty() }.toString() }";
  private const string OfALocalValue = Maybe + "fun f(p: String): String { val q = maybe(p); return with(q) { val size = 3; size }.toString() }";
  private const string OfAnyValue = Maybe + "fun f(p: String): String { val q = maybe(p); return with(q) { this.toString() } }";
  private const string OfAnExtension = Maybe + "fun Properties?.n(): Int = 7\nfun f(p: String): String { val q = maybe(p); return with(q) { this.n() }.toString() }";
  private const string OfALoop = Maybe + "fun f(p: String): String { val q = maybe(p); return with(q) { var n = 0; for (size in 1..3) n += size; n }.toString() }";

  [TestCase(OfTheClass, TestName = "{m}(class)")]
  [TestCase(OfAnObject, TestName = "{m}(object)")]
  [TestCase(OfAFurther, TestName = "{m}(receiver further out)")]
  [TestCase(OfAnInner, TestName = "{m}(inner receiver)")]
  [TestCase(ThisOfAnInner, TestName = "{m}(this of an inner receiver)")]
  [TestCase(OfABuilder, TestName = "{m}(inner builder)")]
  [TestCase(OfAnUnknown, TestName = "{m}(inner receiver of a call)")]
  [TestCase(OfALocal, TestName = "{m}(local function)")]
  [TestCase(OfALocalValue, TestName = "{m}(local value)")]
  [TestCase(OfAnyValue, TestName = "{m}(function of every value)")]
  [TestCase(OfAnExtension, TestName = "{m}(extension of a nullable type)")]
  [TestCase(OfALoop, TestName = "{m}(loop variable)")]
  public void ANameSomethingElseMayHave_ProvesNoReceiver(string source)
    => Assert.That(Diagnostics(source), Does.Contain("of a receiver that may be null is outside the imported subset"));
}
