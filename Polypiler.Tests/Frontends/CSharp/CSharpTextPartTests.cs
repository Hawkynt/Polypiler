using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.CSharp;

/// <summary>Ranges of a string and the tests for the empty text (#4112), held against the C# compiler's build of the same source.</summary>
[TestFixture]
public sealed class CSharpTextPartTests {

  private static string Source(string members) => $"using System; public static class Snippet {{ {members} }}";

  private static IEnumerable<object[]> Ends() =>
    from text in new[] { "", "a", "ab", "abcd" } from start in Enumerable.Range(-1, 7) from end in Enumerable.Range(-1, 7) select new object[] { text, start, end };

  /// <summary>Test design 1 and 2: every form of a range, with ends inside, on and outside the text, which trap as <c>Substring</c> does in the IR.</summary>
  [TestCase("s[a..b]"), TestCase("s[a..]"), TestCase("s[..b]"), TestCase("s[..] + a + b"), TestCase("s[^a..b]"), TestCase("s[a..^b]"), TestCase("s[^a..^b]"), TestCase("s[^a..]"), TestCase("s[..^b]"), TestCase("s[(a)..(^(b))]"), TestCase("s[(byte)1..b]")]
  public void Ranges_GiveTheTextOfDotNet(string range) {
    var source = Source($"public static string F(string s, int a, int b) => {range};");
    var module = PrototypeFixture.Import("Snippet.cs", source);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var built = GeneratedCSharp.Compile(source, false).Method("F");
    Assert.Multiple(() => {
      foreach (var arguments in Ends()) {
        var call = new PrototypeCall("F", arguments);
        Assert.That(PrototypeFixture.InterpretedOutcome(module, call), Is.EqualTo(SpanFixtures.Outcome(built, call).Replace("trap: argument out of range", PrototypeFixture.Trap(IrTrap.IndexOutOfRange))), string.Join(", ", arguments));
      }
    });
  }

  /// <summary>Test design 3 and 4: the empty text and the order of evaluation.</summary>
  [TestCase("static string _log = \"\"; static int At(int n) { _log += n; return n; } static string Text() { _log += 't'; return \"abcdefghij\"; } public static string F(int n) { _log = \"\"; return n < 1 ? \"\" : Text()[At(n - 1)..] + _log; }", TestName = "Order_TextThenStart")]
  [TestCase("static string Text(int n) => \"abcdefghij\" + n; public static string F(int n) => Text(n)[1..^1];", TestName = "Text_IsMadeOnce")]
  [TestCase("public static int F(int n) { var s = new string(' ', n < 0 ? 0 : n) + (n > 3 ? \"x\" : \"\"); return (string.IsNullOrEmpty(s) ? 1 : 0) + (string.IsNullOrWhiteSpace(s) ? 2 : 0); }", TestName = "Empty_AndWhiteSpace")]
  public void Texts_GiveTheValuesOfDotNet(string members) => CSharpSourceAgreement.Require(Source(members));

  /// <summary>Test design 3: a module that asks for null says that no text is.</summary>
  [TestCase("string.IsNullOrEmpty(s)", true), TestCase("string.IsNullOrWhiteSpace(s)", true), TestCase("s.Length == 0", false)]
  public void Caveat_SaysThatNoTextIsNull(string test, bool has)
    => Assert.That(PrototypeFixture.Import("Snippet.cs", Source($"public static bool F(string s) => {test};")).Caveats.Contains(CSharpFrontend.NullText), Is.EqualTo(has));

  private const string Bounds = "try { return PART; } catch (ArgumentOutOfRangeException) { return \"R\"; }";

  /// <summary>#4481, test design 1 to 3: a part outside of its text is caught as what .NET throws.</summary>
  [TestCase("s.Substring(n)"), TestCase("s.Substring(n - 2)"), TestCase("s.Substring(n, 1)"), TestCase("s.Substring(1, n)"), TestCase("s.Substring(n, 0)"), TestCase("s.Substring(5 - n, n)"), TestCase("s.Substring(2, int.MaxValue - n)")]
  [TestCase("s[n..]"), TestCase("s[..n]"), TestCase("s[n..3]"), TestCase("s[1..n]"), TestCase("s[^n..]"), TestCase("s[..^n]"), TestCase("s[n..^1]"), TestCase("s[..]")]
  public void PartOutside_IsCaughtAsInDotNet(string part)
    => CSharpSourceAgreement.Require(Source($"public static string F(int n) {{ var s = \"abcd\"; {Bounds.Replace("PART", part)} }}"));

  /// <summary>#4481, test design 3 and 4: which handler takes it, and the order in which the parts of a call are evaluated.</summary>
  [TestCase("try { return s.Substring(n); } catch (ArgumentException) { return \"R\"; }", TestName = "bounds: a handler for the base class")]
  [TestCase("try { return s[n..]; } catch (IndexOutOfRangeException) { return \"I\"; } catch (Exception) { return \"E\"; }", TestName = "bounds: a handler for an index comes first")]
  [TestCase("try { return s[n..]; } catch (Exception e) when (e is ArgumentOutOfRangeException) { return \"W\"; }", TestName = "bounds: a filter")]
  [TestCase("try { return s[n] + \"\"; } catch (ArgumentOutOfRangeException) { return \"R\"; } catch (IndexOutOfRangeException) { return \"I\"; }", TestName = "bounds: an index is another exception")]
  [TestCase("try { return Cut(s, n); } catch (ArgumentOutOfRangeException) { return \"R\"; }", TestName = "bounds: thrown by a method that is called")]
  [TestCase("var k = 0; try { return s.Substring(k = n, 2); } catch (ArgumentOutOfRangeException) { return \"R\" + (k == n ? 1 : 0); }", TestName = "bounds: the arguments come first")]
  public void Handler_TakesWhatItTakesInDotNet(string body)
    => CSharpSourceAgreement.Require(Source($"static string Cut(string s, int n) => s.Substring(0, n); public static string F(int n) {{ var s = \"abcd\"; {body} }}"));

  /// <summary>#4481: a module without a handler that can tell keeps the operation of the target.</summary>
  [TestCase("return s.Substring(n);", 0), TestCase("try { return s[n..]; } catch (Exception) { return \"E\"; }", 0)]
  [TestCase("try { return s[n..]; } catch (ArgumentOutOfRangeException) { return s[0..1]; }", 2), TestCase("try { return s[n..] + s[1..]; } catch (ArgumentException) { return \"\"; }", 1)]
  public void Functions_AreAddedForAHandlerThatTells(string body, int functions)
    => Assert.That(PrototypeFixture.Import("Snippet.cs", Source($"public static string F(string s, int n) {{ {body} }}")).Functions.Count(function => !function.IsPublic), Is.EqualTo(functions));

  /// <summary>Test design 5: what is refused, by name.</summary>
  [TestCase("public static string F(string s, int n) => s[n..++n];", "an end of a range of a string that has an effect")]
  [TestCase("static int _n; static int Next() => ++_n; public static string F(string s, int n) => s[n..Next()];", "an end of a range of a string that has an effect")]
  [TestCase("public struct Place { public int At; public static implicit operator Index(Place place) => place.At; } public static string F(string s, Place place) => s[place..];", "an end of a range of the type Place")]
  public void Refused_ByName(string members, string named) => CSharpSourceAgreement.RequireRefusal(Source(members), named);

}
