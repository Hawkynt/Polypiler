using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.CSharp;

/// <summary>
/// Collection expressions that become a span inside a larger expression, <c>c ? [1, 2] : [3]</c> (#3084):
/// a view of a new array. Held against the C# compiler's build of the same source.
/// </summary>
[TestFixture]
public sealed class CSharpSpanChoiceTests {

  private static string Source(string body)
    => $"using System; public static class Snippet {{ private static int Last(ReadOnlySpan<int> v) => v.Length == 0 ? -1 : v[^1]; public static int F(int n) {{ {body} }} }}";

  [TestCase("ReadOnlySpan<int> s = n > 0 ? [1, 2] : [3, 4]; return s[1];")]
  [TestCase("Span<int> s = n > 0 ? [1, n] : [3, 4, 5]; s[0] += 7; return s[0] * 10 + s.Length;")]
  [TestCase("ReadOnlySpan<int> s = n > 0 ? [1, 2] : []; try { return s[1]; } catch (IndexOutOfRangeException) { return -s.Length - 5; }")]
  [TestCase("return Last(n > 0 ? [1, 2] : [n]) + Last([4, n]) * 10;")]
  [TestCase("var sum = 0; for (var i = 0; i < 3; ++i) { Span<int> s = i >= n ? [1, 2] : [3, 4]; s[0]++; sum = sum * 10 + s[0]; } return sum;")]
  public void List_ChosenAsASpan(string body) {
    var module = PrototypeFixture.Import("Snippet.cs", Source(body));
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var built = GeneratedCSharp.CompileSource(Source(body));
    foreach (var argument in new[] { -1, 0, 1, 2 }) {
      var call = new PrototypeCall("F", [argument]);
      Assert.That(PrototypeFixture.InterpretedOutcome(module, call), Is.EqualTo(built.Outcome(call)), call.ToString());
    }
  }

  [Test]
  public void List_OfElementsOutsideTheSubset_IsRefused()
    => Assert.That(CSharpFrontend.Import("Snippet.cs", Source("ReadOnlySpan<decimal> s = n > 0 ? [1m] : [3m]; return s.Length;")).Diagnostics[0].Code, Is.EqualTo(CSharpFrontend.Unsupported));

}
