using System;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary>
/// <c>String.compareTo</c> as the JDK gives it (#3190): the difference of the first UTF-16 code units that
/// differ, else of the lengths. The values are those of <c>kotlinc</c> 2.4.21.
/// </summary>
[TestFixture]
public sealed class KotlinStringCompareTests {

  private const string Source = "fun f(a: String, b: String): Int = a.compareTo(b)\nfun g(a: String, b: String): String = \"${a < b} ${a > b} ${a <= b}\"";

  private static IrModule Import() {
    var result = KotlinFrontend.Import("Snippet.kt", Source);
    return result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
  }

  // The first differing code units; a prefix either way; equal and empty strings; a surrogate pair against U+FFFF and another; Latin-1; NUL.
  [TestCase("a", "c", "-2")]
  [TestCase("c", "a", "2")]
  [TestCase("abc", "abd", "-1")]
  [TestCase("B", "a", "-31")]
  [TestCase("a", "B", "31")]
  [TestCase("ab", "abcd", "-2")]
  [TestCase("abcd", "ab", "2")]
  [TestCase("", "xyz", "-3")]
  [TestCase("xyz", "", "3")]
  [TestCase("same", "same", "0")]
  [TestCase("", "", "0")]
  [TestCase("\ud83d\ude00", "\uffff", "-10178")]
  [TestCase("\uffff", "\ud83d\ude00", "10178")]
  [TestCase("\ud83d\ude00", "\ud83d\ude01", "-1")]
  [TestCase("\u00e9", "z", "111")]
  [TestCase("Z", "z", "-32")]
  [TestCase("x\u0000", "x", "1")]
  public void CompareTo_IsTheJdksDifference(string a, string b, string expected)
    => Assert.That(PrototypeFixture.InterpretedOutcome(Import(), new PrototypeCall("f", [a, b])), Is.EqualTo(expected));

  // A lone surrogate is one code unit like any other; written in the source, as an attribute's string cannot hold one.
  [Test]
  public void ALoneSurrogate_IsOneCodeUnit() {
    var result = KotlinFrontend.Import("Snippet.kt", "fun f(): Int = \"a\\uD800\".compareTo(\"a\") * 10 + \"\\uD800\".compareTo(\"\\uDC00\")");
    var module = result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
    Assert.That(PrototypeFixture.InterpretedOutcome(module, new PrototypeCall("f", [])), Is.EqualTo("-1014"));
  }

  // The operators read the sign alone, as on the JVM.
  [TestCase("a", "c", "true false true")]
  [TestCase("ab", "abcd", "true false true")]
  [TestCase("B", "a", "true false true")]
  [TestCase("same", "same", "false false true")]
  public void TheOperators_ReadTheSign(string a, string b, string expected)
    => Assert.That(PrototypeFixture.InterpretedOutcome(Import(), new PrototypeCall("g", [a, b])), Is.EqualTo(expected));

  // The C# translation gives the same values, by code unit and without a culture.
  [TestCase("B", "a")]
  [TestCase("ab", "abcd")]
  [TestCase("\u00e9", "z")]
  [TestCase("\ud83d\ude00", "\uffff")]
  [TestCase("same", "same")]
  public void TheCSharp_GivesTheSameValue(string a, string b) {
    var module = Import();
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(module, CSharpProfile.Net100)[0].Content, false);
    Assert.That(compiled.Outcome(new PrototypeCall("f", [a, b])), Is.EqualTo(PrototypeFixture.InterpretedOutcome(module, new PrototypeCall("f", [a, b]))));
  }

}
