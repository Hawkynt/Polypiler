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
/// A property of an object or a companion with a <c>private set</c>, with or without <c>@Volatile</c> (#3568), as MediaDroyd's MpvShaders keeps its library.
/// </summary>
[TestFixture]
public sealed class KotlinObjectSettersTests {

  private static IrModule Import(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    return result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
  }

  private static object? Run(string source) => IrInterpreter.InstantiateHosted(Import(source), new FixedHost([], new Dictionary<string, string>())).Call("f", []);

  private static object? RunCSharp(string source) {
    var code = LegalizedCSharp.Emit(Import(source), CSharpProfile.Default)[0].Content;
    return GeneratedCSharp.Compile(code, false).Method("f").Invoke(null, []);
  }

  private static string Refusal(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    Assert.That(result.Module, Is.Null);
    return string.Join(Environment.NewLine, result.Diagnostics);
  }

  // Each case's expected text is what kotlinc 2.4.21 on JDK 27 printed for the same function with a `main` that prints it.
  [TestCase("object private set", "object O {\n    @Volatile\n    var library: Map<String, Int> = emptyMap()\n        private set\n\n    var count: Int = 0\n        private set\n\n    fun load(n: Int) {\n        library = mapOf(\"a\" to n, \"b\" to n + 1)\n        count++\n    }\n}\n\nfun f(): String {\n  O.load(4)\n  O.load(5)\n  return \"${O.library} ${O.count}\"\n}\n", "{a=5, b=6} 2")]
  [TestCase("companion private set", "class C {\n  companion object {\n    var made: Int = 0\n      private set\n\n    fun make(): C {\n      made += 1\n      return C()\n    }\n  }\n}\n\nfun f(): String {\n  C.make()\n  C.make()\n  return \"\" + C.made\n}\n", "2")]
  [TestCase("never assigned", "object O {\n  var n: Int = 3\n    private set\n}\n\nfun f(): String = \"\" + O.n\n", "3")]
  public void ASnippet_IsKotlins(string name, string source, string expected)
    => Assert.That(Run(source), Is.EqualTo(expected), name);

  [TestCase("object private set", "object O {\n    @Volatile\n    var library: Map<String, Int> = emptyMap()\n        private set\n\n    var count: Int = 0\n        private set\n\n    fun load(n: Int) {\n        library = mapOf(\"a\" to n, \"b\" to n + 1)\n        count++\n    }\n}\n\nfun f(): String {\n  O.load(4)\n  O.load(5)\n  return \"${O.library} ${O.count}\"\n}\n", "{a=5, b=6} 2")]
  [TestCase("companion private set", "class C {\n  companion object {\n    var made: Int = 0\n      private set\n\n    fun make(): C {\n      made += 1\n      return C()\n    }\n  }\n}\n\nfun f(): String {\n  C.make()\n  C.make()\n  return \"\" + C.made\n}\n", "2")]
  [TestCase("never assigned", "object O {\n  var n: Int = 3\n    private set\n}\n\nfun f(): String = \"\" + O.n\n", "3")]
  public void ASnippet_RunsInCSharp(string name, string source, string expected)
    => Assert.That(RunCSharp(source), Is.EqualTo(expected), name);

  [TestCase("object O {\n  var n: Int = 3\n    private set\n}\n\nfun f(): String {\n  O.n = 4\n  return \"\"\n}\n", "'n's setter' is private in 'O'")]
  [TestCase("object O {\n  var n: Int = 3\n    set(value) { field = value + 1 }\n}\n\nfun f(): String = \"\" + O.n\n", "an accessor of the property 'n' of an object")]
  public void OutsideTheSubset_IsRefused(string source, string message)
    => Assert.That(Refusal(source), Does.Contain(message));

}
