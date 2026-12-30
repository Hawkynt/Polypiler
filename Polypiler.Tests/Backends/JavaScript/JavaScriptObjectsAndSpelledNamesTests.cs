using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.JavaScript;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Backends.JavaScript;

/// <summary>
/// A class no constructor of the IR makes, a Kotlin <c>object</c>, and a function whose name in the IR is no
/// identifier of JavaScript, an extension function or the <c>equals</c> of a data class (#4024): each written as
/// a module that parses at its level. Every expected value is what kotlinc 2.4.21 on openjdk 27 printed.
/// </summary>
[TestFixture]
public sealed class JavaScriptObjectsAndSpelledNamesTests {

  internal const string Object = "object O {\n  fun call(x: Int): Int = x + 1\n}\nfun f(): Int = O.call(3)";
  internal const string Nested = "object Outer {\n  object Inner {\n    fun call(x: Int): Int = x + 1\n  }\n}\nfun f(): Int = Outer.Inner.call(3)";
  internal const string NestedCallsOuter = "object Outer {\n  fun twice(x: Int): Int = x * 2\n  object Inner {\n    fun call(x: Int): Int = twice(x) + 1\n  }\n}\nfun f(): Int = Outer.Inner.call(3)";
  internal const string InClass = "class C {\n  object Inner {\n    fun call(x: Int): Int = x + 1\n  }\n}\nfun f(): Int = C.Inner.call(3)";
  internal const string ObjectOfClass = "class P(val a: Int)\nobject O { val p = P(3) }\nfun f(): Int = O.p.a";
  internal const string Extension = "class P(val a: Int)\nfun P.twice(): Int = a * 2\nfun f(): Int = P(3).twice()";
  internal const string ExtensionProperty = "class P(val a: Int)\nval P.doubled: Int get() = a * 2\nfun f(): Int = P(3).doubled";
  internal const string DataEquals = "data class D(val a: Int)\nfun f(): Boolean = D(1) == D(1) && D(1) != D(2)";
  internal const string PairEquals = "fun f(): Boolean = Pair(1, 2) == Pair(1, 2) && Pair(1, 2) != Pair(2, 1)";
  internal const string SpelledTaken = "class P(val a: Int)\nfun P.twice(): Int = a * 2\nfun `P$twice`(): Int = 10\nfun f(): Int = P(3).twice() + `P$twice`()";

  internal static IrModule Import(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    return result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
  }

  internal static string Emit(string source, JavaScriptProfile profile) => LegalizedJavaScript.Emit(Import(source), profile).Single().Content;

  [TestCase(Object)]
  [TestCase(Nested)]
  [TestCase(NestedCallsOuter)]
  [TestCase(InClass)]
  [TestCase(ObjectOfClass)]
  [TestCase(Extension)]
  [TestCase(ExtensionProperty)]
  [TestCase(DataEquals)]
  [TestCase(PairEquals)]
  public void TheModule_ParsesAtEveryLevel(string source) => Assert.Multiple(() => {
    foreach (var level in (string[])["es5", "es2015", "es2022"]) {
      var profile = JavaScriptProfile.Parse(level, level == "es5" ? "cjs" : "esm", null, false);
      Assert.That(GeneratedJavaScript.Problems(Emit(source, profile), profile), Is.Empty, level);
    }
  });

  [Test]
  public void AnObjectOfFunctions_HasAConstructorOfNoParameters()
    => Assert.That(Emit(Object, JavaScriptProfile.Default), Does.Contain("class O {").And.Contain("constructor() {"));

  [TestCase(Extension, "P$twice")]
  [TestCase(ExtensionProperty, "P$doubled")]
  [TestCase(DataEquals, "D$equals")]
  public void ANameThatIsNoIdentifier_IsSpelledWithADollar(string source, string spelled) {
    var text = Emit(source, JavaScriptProfile.Default);
    Assert.Multiple(() => {
      Assert.That(text, Does.Contain($"function {spelled}("));
      Assert.That(text, Does.Not.Match(@"function [\w$]+\.[\w$]"));
    });
  }

  /// <summary>A name the spelling would take is the module's own already: the spelled one gets another dollar.</summary>
  [Test]
  public void ASpelledNameTheModuleHas_IsNotTakenTwice() {
    var text = Emit(SpelledTaken, JavaScriptProfile.Default);
    Assert.That(text, Does.Contain("function P$twice$(").And.Contain("function P$twice("));
  }
}

/// <summary>The modules of <see cref="JavaScriptObjectsAndSpelledNamesTests"/> run on node: kotlinc's values (#4024).</summary>
[TestFixture, Category("EndToEnd")]
public sealed class JavaScriptObjectsAndSpelledNamesEndToEndTests {

  [TestCase(JavaScriptObjectsAndSpelledNamesTests.Object, "4")]
  [TestCase(JavaScriptObjectsAndSpelledNamesTests.Nested, "4")]
  [TestCase(JavaScriptObjectsAndSpelledNamesTests.NestedCallsOuter, "7")]
  [TestCase(JavaScriptObjectsAndSpelledNamesTests.InClass, "4")]
  [TestCase(JavaScriptObjectsAndSpelledNamesTests.ObjectOfClass, "3")]
  [TestCase(JavaScriptObjectsAndSpelledNamesTests.Extension, "6")]
  [TestCase(JavaScriptObjectsAndSpelledNamesTests.ExtensionProperty, "6")]
  [TestCase(JavaScriptObjectsAndSpelledNamesTests.DataEquals, "true")]
  [TestCase(JavaScriptObjectsAndSpelledNamesTests.PairEquals, "true")]
  [TestCase(JavaScriptObjectsAndSpelledNamesTests.SpelledTaken, "16")]
  public void OnNode_TheModuleGivesKotlincsValue(string source, string expected) {
    var directory = Directory.CreateTempSubdirectory("polypiler-objects-").FullName;
    try {
      var module = Path.Combine(directory, "snippet.mjs");
      File.WriteAllText(module, JavaScriptObjectsAndSpelledNamesTests.Emit(source, JavaScriptProfile.Default));
      File.WriteAllText(Path.Combine(directory, "run.mjs"), $"const m = await import({JsonSerializer.Serialize(new Uri(module).AbsoluteUri)});\nconsole.log(String(m.f()));\n");
      using var node = Process.Start(new ProcessStartInfo("node", [Path.Combine(directory, "run.mjs")]) { RedirectStandardOutput = true, RedirectStandardError = true })!;
      var output = node.StandardOutput.ReadToEnd();
      var error = node.StandardError.ReadToEnd();
      node.WaitForExit();
      Assert.That(output.TrimEnd(), Is.EqualTo(expected), error);
    } finally {
      Directory.Delete(directory, true);
    }
  }
}
