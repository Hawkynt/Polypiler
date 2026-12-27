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

  private const string ClassReceiver = "class Box(val v: Int)\nfun f(p: String): String = Box(1).apply { }.v.toString()";
  private const string IntReceiver = "fun f(p: String): String = 3.run { toString() }";
  private const string Parameter = "fun f(p: String): String = with(File(p)) { x -> name }";
  private const string WithArguments = "fun f(p: String): String = with(File(p), File(p)) { name }";

  [TestCase(ClassReceiver, "apply of a ", TestName = "ClassReceiver")]
  [TestCase(IntReceiver, "run of a ", TestName = "IntReceiver")]
  [TestCase(Parameter, "with with a lambda of parameters is outside the imported subset", TestName = "Parameter")]
  [TestCase(WithArguments, "with with these arguments is outside the imported subset: it takes a receiver and a lambda", TestName = "WithArguments")]
  public void AReceiverTheSubsetDoesNotKnow_IsRefusedByName(string source, string named)
    => Assert.That(Diagnostics(source), Does.Contain(named).And.Contains(named.EndsWith("of a ", StringComparison.Ordinal) ? Sees : named));

  private const string Sees = "whose lambda sees its receiver as this, is outside the imported subset: a File's and a StringBuilder's are in it";
}
