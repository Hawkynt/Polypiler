using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary>
/// <c>requireNotNull</c> and <c>checkNotNull</c> (#4266): the value, or Kotlin's exception with <c>Required value was null.</c>
/// or the message of the trailing lambda, which only a null evaluates. The outcomes are those of <c>kotlinc</c> 2.4.21.
/// </summary>
[TestFixture]
public sealed class KotlinRequireNotNullTests {

  private const string Find = "fun find(a: Int): String? = if (a > 0) \"v$a\" else null\n";

  private static IrModule Import(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", Find + source);
    return result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
  }

  private static string Run(string source, int a) => PrototypeFixture.InterpretedOutcome(Import(source), new PrototypeCall("f", [a]));

  private const string Value = "fun f(a: Int): String = try { requireNotNull(find(a)).length.toString() } catch (e: IllegalArgumentException) { \"iae ${e.message}\" }";
  private const string Lazy = "fun f(a: Int): String = try { requireNotNull(find(a)) { \"no $a\" } } catch (e: IllegalArgumentException) { \"iae ${e.message}\" }";
  private const string State = "fun f(a: Int): String = try { checkNotNull(find(a)) } catch (e: IllegalStateException) { \"ise ${e.message}\" }";
  private const string StateLazy = "fun f(a: Int): String = try { checkNotNull(find(a)) { \"gone $a\" } } catch (e: IllegalStateException) { \"ise ${e.message}\" }";
  private const string Smart = "fun f(a: Int): String { val s = find(a); return try { requireNotNull(s); s.uppercase() } catch (e: IllegalArgumentException) { \"iae ${e.message}\" } }";
  private const string Once = "var n = 0\nfun counted(a: Int): String? { n++; return find(a) }\nfun f(a: Int): String { val v = requireNotNull(counted(a + 1)); return \"$v $n\" }";
  private const string Number = "fun f(a: Int): Int = try { requireNotNull(if (a > 0) a * 2 else null) } catch (e: IllegalArgumentException) { -1 }";

  // The value and the exception of each; the message of a lambda; the statement and Kotlin's smart cast after it; one evaluation; a number.
  [TestCase(Value, 3, "2")]
  [TestCase(Value, 0, "iae Required value was null.")]
  [TestCase(Lazy, 3, "v3")]
  [TestCase(Lazy, 0, "iae no 0")]
  [TestCase(State, 3, "v3")]
  [TestCase(State, 0, "ise Required value was null.")]
  [TestCase(StateLazy, 3, "v3")]
  [TestCase(StateLazy, 0, "ise gone 0")]
  [TestCase(Smart, 3, "V3")]
  [TestCase(Smart, 0, "iae Required value was null.")]
  [TestCase(Once, 2, "v3 1")]
  [TestCase(Number, 4, "8")]
  [TestCase(Number, 0, "-1")]
  public void RequireNotNullAndCheckNotNull_HaveKotlinsMeaning(string source, int a, string expected)
    => Assert.That(Run(source, a), Is.EqualTo(expected));

  [Test]
  public void AMessageOfStatements_IsRefusedByName() {
    var result = KotlinFrontend.Import("Snippet.kt", Find + "fun f(a: Int): String = requireNotNull(find(a)) { val t = \"x\"; t }");
    Assert.That(string.Join("\n", result.Diagnostics.Select(diagnostic => diagnostic.Message)), Does.Contain("the message of requireNotNull is one expression"));
  }

  [Test]
  public void InCSharp_TheValuesAndTheExceptionsAreKotlins() {
    var names = new[] { "g1", "g2", "g3", "g4", "g5" };
    var sources = new[] { Value, Lazy, State, StateLazy, Smart };
    var source = string.Join("\n", sources.Select((text, index) => text.Replace("fun f(", $"fun {names[index]}("))) + "\nfun f(): String = "
      + string.Join(" + \"|\" + ", names.Select(name => $"{name}(0) + \",\" + {name}(3)"));
    var text = LegalizedCSharp.Emit(Import(source), CSharpProfile.Default)[0].Content;
    Assert.That(GeneratedCSharp.Compile(text, false).Method("f").Invoke(null, []),
      Is.EqualTo("iae Required value was null.,2|iae no 0,v3|ise Required value was null.,v3|ise gone 0,v3|iae Required value was null.,V3"));
  }
}
