using System.Collections.Generic;
using NUnit.Framework;
using Polypiler.Tests.Frontends.Kotlin.Support;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary><c>c.isISOControl()</c> and <c>Char::isISOControl</c> (#4997). The outcomes are those of <c>kotlinc</c> 2.4.21.</summary>
[TestFixture]
public sealed class KotlinControlCharactersTests {

  private static readonly (string Name, string Source, (int Argument, string Value)[] Outcomes)[] _snippets = [
    ("a code", "fun f(a: Int): String = \"${a.toChar().isISOControl()}\"", [(0, "true"), (9, "true"), (31, "true"), (32, "false"), (65, "false"), (126, "false"), (127, "true"), (159, "true"), (160, "false"), (65535, "false")]),
    ("a reference", "fun f(a: Int): String = \"a\\tb\\u0085c${a.toChar()}\".filterNot(Char::isISOControl)", [(7, "abc"), (100, "abcd")]),
    ("a loop", "fun f(a: Int): String { val b = StringBuilder(); for (c in \"x\\ny${a.toChar()}\") b.append(if (c in \"x\" || c.isISOControl()) ' ' else c); return b.toString() }", [(65, "  yA"), (31, "  y ")])
  ];

  private static IEnumerable<TestCaseData> Snippets() => KotlinOutcomes.Cases(_snippets);

  [TestCaseSource(nameof(Snippets))]
  public void AControlCharacter_IsTheJvms(string source, int argument, string expected) => KotlinOutcomes.Check(source, argument, expected);

  [TestCase("fun f(a: Int): Boolean = a.toChar().isSurrogate()", "the member 'isSurrogate' of a Char is outside the imported subset")]
  public void AnotherCategory_IsRefusedByName(string source, string message)
    => Assert.That(() => KotlinOutcomes.Import(source), Throws.InvalidOperationException.With.Message.Contains(message));
}
