using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary>
/// <c>run</c>, <c>apply</c> and <c>with</c> over a <c>java.io.File</c> and a <c>StringBuilder</c> (#3760): what a snippet
/// computes in the interpreter against a fixed host, with what <c>kotlinc</c> 2.4.21 on JDK 27 printed for the same
/// code under a temporary folder, which is the fixed host's working directory <c>/fixed</c> here: an absolute path to a folder that exists, as kotlinc's was (a folder outside it, such as kotlinc's own under
/// <c>/tmp</c>, does not exist in the fixed host: #3801) (the builders' cases take text instead, their values kotlinc's
/// with its folder taken out); and what is refused.
/// </summary>
[TestFixture]
public sealed class KotlinScopeReceiversTests {

  private const string Imports = "import java.io.File\n";

  private static readonly Dictionary<string, string> _none = [];

  private static string Run(string source, string path) {
    var result = KotlinFrontend.Import("Snippet.kt", Imports + source);
    var module = result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
    return (string)IrInterpreter.InstantiateHosted(module, new FixedHost([], _none)).Call("f", [path])!;
  }

  private static string Diagnostics(string source) => string.Join("\n", KotlinFrontend.Import("Snippet.kt", Imports + source).Diagnostics.Select(diagnostic => diagnostic.ToString()));

  private const string Applied = "fun f(p: String): String {\n  val d = File(p, \"shaders\").apply { mkdirs() }\n  return \"${d.path} ${d.isDirectory} ${File(p, \"shaders\").apply { mkdirs() }.isDirectory}\"\n}";
  private const string Ran = "fun f(p: String): String {\n  File(p).mkdirs()\n  return File(p, \"a.txt\").run { writeText(\"hi\"); readText() + \" \" + name + \" \" + extension }\n}";
  private const string With = "fun f(p: String): String = with(File(p, \"x/y.kt\")) { \"$name $nameWithoutExtension $parent ${this.path}\" }";
  private const string Also = "fun f(p: String): String = File(p, \"z\").also { it.mkdirs() }.isDirectory.toString()";
  private const string Shadowed = "val name = \"top\"\nfun f(p: String): String {\n  val outer = File(p, \"in.txt\").run { name }\n  val path = \"local\"\n  val inner = File(p, \"in.txt\").run { path }\n  return \"$outer $inner $name\"\n}";
  private const string This = "fun f(p: String): String = File(p, \"b.c\").apply { mkdirs() }.run { \"${this.name} ${this@run.extension} ${this.isDirectory}\" }";
  private const string Safe = "fun f(p: String): String {\n  val none: File? = if (p.isEmpty()) null else File(p)\n  return \"${none?.apply { mkdirs() }?.isDirectory} ${none?.run { name }}\"\n}";
  private const string SafeSome = "fun f(p: String): String {\n  val some: File? = if (p.isEmpty()) null else File(p, \"k\")\n  return \"${some?.apply { mkdirs() }?.isDirectory} ${some?.run { name }}\"\n}";
  private const string Builder = "fun f(p: String): String = StringBuilder(\"a\").apply { append(p); append(length) }.toString()";
  private const string BuilderRun = "fun f(p: String): String {\n  val sb = StringBuilder(p)\n  val n = sb.run { append(\"!\"); reverse(); length }\n  return \"$n $sb\"\n}";
  private const string BuilderWith = "fun f(p: String): String = with(StringBuilder()) { append(p); append(p.length); toString() }";
  private const string Nested = "fun f(p: String): String = StringBuilder().apply { File(p, \"n.md\").apply { append(name); append(extension) } }.toString()";
  private const string NestedLength = "fun f(p: String): String = StringBuilder(\"12\").run { StringBuilder(\"abc\").run { \"$length\" } + length }";
  private const string Escaped = "fun keep(f: File): String = f.name\nfun f(p: String): String = File(p, \"e\").run { keep(this) }";
  private const string LocalFun = "fun f(p: String): String = File(p, \"lf.txt\").run {\n  fun twice() = name + name\n  twice()\n}";
  private const string Texts = "fun f(p: String): String = File(p, \"t\").run { toString().endsWith(\"/t\").toString() + \" \" + (hashCode() == File(p, \"t\").hashCode()) }";
  private const string InnerText = "fun f(p: String): String = buildString { append(\"<\"); File(p, \"i\").run { append(toString().endsWith(\"/i\")) }; append(\">\") }";
  private const string OuterText = "fun f(p: String): String = File(p, \"j\").run { buildString { append(\"x\"); append(toString()) } }";
  private const string Unit = "fun f(p: String): String {\n  var out = \"\"\n  File(p, \"u\").run { out = name }\n  return out\n}";

  [TestCase(Applied, "/fixed/w", "/fixed/w/shaders true true", TestName = "Applied")]
  [TestCase(Ran, "/fixed/r", "hi a.txt txt", TestName = "Ran")]
  [TestCase(With, "/fixed/q", "y.kt y /fixed/q/x /fixed/q/x/y.kt", TestName = "With")]
  [TestCase(Also, "/fixed/s", "true", TestName = "Also")]
  [TestCase(Shadowed, "/fixed/t", "in.txt local top", TestName = "Shadowed")]
  [TestCase(This, "/fixed/u", "b.c c true", TestName = "This")]
  [TestCase(Safe, "", "null null", TestName = "Safe")]
  [TestCase(SafeSome, "/fixed/v", "true k", TestName = "SafeSome")]
  [TestCase(Builder, "xy", "axy3", TestName = "Builder")]
  [TestCase(BuilderRun, "ab", "3 !ba", TestName = "BuilderRun")]
  [TestCase(BuilderWith, "zz", "zz2", TestName = "BuilderWith")]
  [TestCase(Nested, "/fixed/o", "n.mdmd", TestName = "Nested")]
  [TestCase(NestedLength, "/fixed/o", "32", TestName = "NestedLength")]
  [TestCase(Escaped, "/fixed/o", "e", TestName = "Escaped")]
  [TestCase(LocalFun, "/fixed/o", "lf.txtlf.txt", TestName = "LocalFun")]
  [TestCase(Texts, "/fixed/o", "true true", TestName = "Texts")]
  [TestCase(InnerText, "/fixed/o", "<true>", TestName = "InnerText")]
  [TestCase(OuterText, "/fixed/o", "xx", TestName = "OuterText")]
  [TestCase(Unit, "/fixed/o", "u", TestName = "Unit")]
  public void TheReceiverOfTheLambda_IsItsThis_AsUnderKotlinc(string source, string path, string expected)
    => Assert.That(Run(source, path), Is.EqualTo(expected));

  private const string Logged = "var log = \"\"\nfun tr(s: String): String { log += s; return s }\nfun nul(b: Boolean): File? = if (b) null else File(\"nn/k.t\")\n";
  private const string RunAfter = Logged + "fun f(p: String): String { val r = tr(\"a\") + File(tr(p)).run { tr(\"c\"); name } + tr(\"d\"); return r + log }";
  private const string RunBetween = "fun f(p: String): String { var x = 1; val r = x + StringBuilder(p).run { x = 10; length } + x; return r.toString() }";
  private const string WithBetween = "fun f(p: String): String { var x = 1; val r = x + with(StringBuilder(p)) { x = 10; length } + x; return r.toString() }";
  private const string ApplyBetween = "fun f(p: String): String { val l = mutableListOf(1); val r = l.size + StringBuilder(p).apply { l.add(3) }.length + l.size; return r.toString() }";
  private const string RunArgument = Logged + "fun f(p: String): String = File(tr(p), File(tr(\"q\")).run { tr(\"r\"); name }).path + log";
  private const string SafeBetween = Logged + "fun f(p: String): String = tr(\"a\") + nul(p.isEmpty())?.run { tr(\"b\"); name } + tr(\"c\") + log";
  private const string CharBetween = Logged + "fun f(p: String): String = tr(\"a\") + StringBuilder(p).run { tr(\"b\"); get(1) } + log";
  private const string NullBetween = Logged + "fun f(p: String): String = tr(\"a\") + File(p).run { tr(\"b\"); parent } + log";
  private const string NullResult = "fun f(p: String): String { val s: String? = File(p).run { parent }; return s ?: \"none\" }";
  private const string NullFile = "fun f(p: String): String = (File(p).run { parentFile }?.run { name } ?: \"np\") + (with(File(\"z/a\")) { parentFile }?.run { name } ?: \"np\")";
  private const string Proven = Logged + "fun f(p: String): String { val f = nul(p.isEmpty()); if (f != null) return f.run { name } + with(f) { this.path }; return \"none\" }";
  private const string WrongCount = "fun reversed(a: Int, b: Int) = a + b\nfun canRead(n: Int) = n\nfun f(p: String): String = StringBuilder(p).run { reversed(1, 2) }.toString() + File(p).run { canRead(4) }";

  private const string RightOfElvis = Logged + "fun f(p: String): String { val n: String? = if (p.isEmpty()) null else p; return (n ?: File(\"a\").run { tr(\"x\"); name }) + log }";

  [TestCase(RightOfElvis, "v", "v", TestName = "RightOfElvis")]
  [TestCase(RightOfElvis, "", "ax", TestName = "RightOfElvisNull")]
  [TestCase(RunAfter, "b", "abdabcd", TestName = "RunAfter")]
  [TestCase(RunBetween, "ab", "13", TestName = "RunBetween")]
  [TestCase(WithBetween, "ab", "13", TestName = "WithBetween")]
  [TestCase(ApplyBetween, "ab", "5", TestName = "ApplyBetween")]
  [TestCase(RunArgument, "p", "p/qpqr", TestName = "RunArgument")]
  [TestCase(SafeBetween, "x", "ak.tcabc", TestName = "SafeBetween")]
  [TestCase(SafeBetween, "", "anullcac", TestName = "SafeBetweenNull")]
  [TestCase(CharBetween, "xy", "ayab", TestName = "CharBetween")]
  [TestCase(NullBetween, "d", "anullab", TestName = "NullBetween")]
  public void TheLambda_RunsWhereItStandsInItsExpression(string source, string path, string expected)
    => Assert.That(Run(source, path), Is.EqualTo(expected));

  private const string ProvenText = "fun f(p: String): String { val b: StringBuilder? = if (p.isEmpty()) null else StringBuilder(p); if (b != null) return b.run { append(\"!\"); \"$this$length\" } + with(b) { length }; return \"none\" }";

  [TestCase(ProvenText, "ab", "ab!33", TestName = "ProvenText")]
  [TestCase(NullResult, "a", "none", TestName = "NullResult")]
  [TestCase(NullResult, "b/a", "b", TestName = "NullResultSome")]
  [TestCase(NullFile, "a", "npz", TestName = "NullFile")]
  [TestCase(Proven, "x", "k.tnn/k.t", TestName = "Proven")]
  [TestCase(Proven, "", "none", TestName = "ProvenNull")]
  public void ANullTheLambdaGives_StaysNull(string source, string path, string expected)
    => Assert.That(Run(source, path), Is.EqualTo(expected));

  [Test]
  public void AFunctionOfTheFile_TakesACallNoMemberOfTheReceiverHasTheArgumentsOf() => Assert.That(Run(WrongCount, "ab"), Is.EqualTo("34"));

  private const string OwnWith = "class Box { fun with(f: File, g: () -> String) = \"own\" + g()\n fun g(p: String): String = with(File(p)) { \"!\" } }\nfun f(p: String): String = Box().g(p)";

  [Test]
  public void AFunctionOfTheProgramNamedWith_IsCalled() => Assert.That(Run(OwnWith, "a"), Is.EqualTo("own!"));

  private const string FileFunction = "fun canRead(): String = \"top\"\nfun f(p: String): String = File(p).run { canRead().toString() }";
  private const string FileExtension = "fun resolve(s: String): String = s\nfun f(p: String): String = with(File(p)) { resolve(\"y\").toString() }";
  private const string FileProperty = "val freeSpace = 9L\nfun f(p: String): String = File(p).run { freeSpace.toString() }";
  private const string TextFunction = "fun substring(a: Int): String = \"top\"\nfun f(p: String): String = StringBuilder(p).run { substring(1) }";
  private const string TextProperty = "val lastIndex = 9\nfun f(p: String): String = StringBuilder(p).run { lastIndex.toString() }";
  private const string TextTrailing = "fun count(g: (Char) -> Boolean): Int = 9\nfun f(p: String): String = StringBuilder(p).run { count { it == 'a' }.toString() }";
  private const string ClassFunction = "class Box { fun canWrite() = \"box\"\n fun g(p: String): String = File(p).run { canWrite().toString() } }\nfun f(p: String): String = Box().g(p)";
  private const string BuiltText = "fun substring(a: Int): String = \"top\"\nfun f(p: String): String = buildString { append(p); append(substring(1)) }";
  private const string OuterMember = "fun f(p: String): String = File(p).run { StringBuilder(p).run { startsWith(\"a\") } }.toString()";

  [TestCase(FileFunction, "the member 'canRead' of java.io.File is outside the imported subset", TestName = "FileFunction")]
  [TestCase(FileExtension, "the member 'resolve' of java.io.File is outside the imported subset", TestName = "FileExtension")]
  [TestCase(FileProperty, "the member 'freeSpace' of java.io.File is outside the imported subset", TestName = "FileProperty")]
  [TestCase(TextFunction, "the member 'substring' of StringBuilder is outside the imported subset", TestName = "TextFunction")]
  [TestCase(TextProperty, "the member 'lastIndex' of StringBuilder is outside the imported subset", TestName = "TextProperty")]
  [TestCase(TextTrailing, "the member 'count' of StringBuilder is outside the imported subset", TestName = "TextTrailing")]
  [TestCase(ClassFunction, "the member 'canWrite' of java.io.File is outside the imported subset", TestName = "ClassFunction")]
  [TestCase(BuiltText, "the member 'substring' of StringBuilder is outside the imported subset", TestName = "BuiltText")]
  [TestCase(OuterMember, "the member 'startsWith' of StringBuilder is outside the imported subset", TestName = "OuterMember")]
  public void AMemberOfTheReceiverTheSubsetDoesNotHave_IsRefusedAndNotTakenFromOutside(string source, string named)
    => Assert.That(Diagnostics(source), Does.Contain(named));

  private const string MaybeCall = Logged + "fun f(p: String): String = with(nul(p.isEmpty())) { this?.name ?: \"none\" }";
  private const string MaybeName = Logged + "fun f(p: String): String { val g = nul(p.isEmpty()); return g.run { this?.name ?: \"none\" } }";
  private const string MaybeUnused = Logged + "val name = \"top\"\nfun f(p: String): String { val g = nul(p.isEmpty()); return with(g) { name } }";

  private const string MaybeOfTheClass = Logged + "class C { fun exists(): Boolean = false\n fun t(g: File?): Boolean = g.run { exists() } }\nfun f(p: String): String = C().t(nul(p.isEmpty())).toString()";
  private const string MaybeInner = Logged + "fun f(p: String): String { val g = nul(p.isEmpty()); return with(g) { StringBuilder(p).run { \"${this.length}\" } } }";

  [TestCase(MaybeOfTheClass, "run of a receiver that may be null is outside the imported subset", TestName = "MaybeOfTheClass")]
  [TestCase(MaybeInner, "with of a receiver that may be null is outside the imported subset", TestName = "MaybeInner")]
  [TestCase(MaybeCall, "with of a receiver that may be null is outside the imported subset", TestName = "MaybeCall")]
  [TestCase(MaybeName, "run of a receiver that may be null is outside the imported subset", TestName = "MaybeName")]
  [TestCase(MaybeUnused, "with of a receiver that may be null is outside the imported subset", TestName = "MaybeUnused")]
  public void AReceiverThatMayBeNull_IsRefusedByName(string source, string named) => Assert.That(Diagnostics(source), Does.Contain(named));

  private const string ClassReceiver = "class Box(val v: Int)\nfun f(p: String): String = Box(1).apply { }.v.toString()";
  private const string IntReceiver = "fun f(p: String): String = 3.run { toString() }";
  private const string Parameter = "fun f(p: String): String = with(File(p)) { x -> name }";
  private const string WithArguments = "fun f(p: String): String = with(File(p), File(p)) { name }";

  [TestCase(ClassReceiver, "apply of a Box", TestName = "ClassReceiver")]
  [TestCase(IntReceiver, "run of an Int", TestName = "IntReceiver")]
  [TestCase(Parameter, "with with a lambda of parameters is outside the imported subset", TestName = "Parameter")]
  [TestCase(WithArguments, "with with these arguments is outside the imported subset: it takes a receiver and a lambda", TestName = "WithArguments")]
  public void AReceiverTheSubsetDoesNotKnow_IsRefusedByName(string source, string named)
    => Assert.That(Diagnostics(source), Does.Contain(named).And.Contains(named.StartsWith("with with", StringComparison.Ordinal) ? named : Sees));

  private const string Sees = "whose lambda sees its receiver as this, is outside the imported subset: a File's, a StringBuilder's, a Properties' and a ByteBuffer's are in it";
}
