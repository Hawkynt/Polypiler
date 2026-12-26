using System;
using NUnit.Framework;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary>
/// The <c>Char</c> properties of the file and of an object in the Kotlin frontend (#3187): a character
/// in a string, never its number, whether the property is a constant or computed, declared or inferred.
/// What a snippet computes in the interpreter, with <c>kotlinc</c>'s results.
/// </summary>
[TestFixture]
public sealed class KotlinCharPropertiesTests {

  private static IrModule Import(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    return result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
  }

  private static string Run(string source, int a)
    => PrototypeFixture.InterpretedOutcome(Import(source), new PrototypeCall("f", [a]));

  // Declared and inferred, a constant and a computed one, in a concatenation and a template.
  [TestCase("private val c: Char = 'a'\nfun f(a: Int): String = \"x\" + c + a", 1, "xa1")]
  [TestCase("private val d = 'a' + 1\nfun f(a: Int): String = \"x\" + d + a", 1, "xb1")]
  [TestCase("val c: Char = 'a'\nprivate val d = 'a' + 1\nfun f(a: Int): String = \"t$c$d$a\"", 2, "tab2")]
  [TestCase("private val c = 'a' + \"x\".length\nfun f(a: Int): String = \"\" + c", 0, "b")]
  [TestCase("private var c: Char = 'a'\nfun f(a: Int): String {\n  c = 'r' + a\n  return \"\" + c\n}", 1, "s")]
  [TestCase("private val c: Char = 'a'\nfun f(a: Int): String = \"\" + (c + a)", 1, "b")]
  public void ACharPropertyOfTheFile_IsACharacter(string source, int a, string expected)
    => Assert.That(Run(source, a), Is.EqualTo(expected));

  // A property of an object, a val and a var a function assigns.
  [TestCase("object O { val c: Char = 'q' }\nfun f(a: Int): String = \"\" + O.c + a", 0, "q0")]
  [TestCase("object O { var v: Char = 'q' }\nfun f(a: Int): String {\n  O.v = 'r'\n  return \"\" + O.v + a\n}", 0, "r0")]
  public void ACharPropertyOfAnObject_IsACharacter(string source, int a, string expected)
    => Assert.That(Run(source, a), Is.EqualTo(expected));

  // The first and the last code unit: one character each, not 0 and 65535.
  [TestCase("private val z: Char = '\\u0000'\nfun f(a: Int): String = \"\" + (\"\" + z).length + \" \" + (\"\" + z)[a].code", 0, "1 0")]
  [TestCase("private val m: Char = '\\uffff'\nfun f(a: Int): String = \"\" + (\"\" + m).length + \" \" + (\"\" + m)[a].code", 0, "1 65535")]
  public void TheBoundsOfAChar_AreOneCharacter(string source, int a, string expected)
    => Assert.That(Run(source, a), Is.EqualTo(expected));

  // The distance of two characters is an Int, and so is a Char's code.
  [TestCase("private val n = 'b' - 'a'\nfun f(a: Int): String = \"n\" + n + a", 0, "n10")]
  [TestCase("private val c: Char = 'a'\nfun f(a: Int): String = \"\" + (c.code + a)", 1, "98")]
  public void AnIntOfChars_StaysANumber(string source, int a, string expected)
    => Assert.That(Run(source, a), Is.EqualTo(expected));

}
