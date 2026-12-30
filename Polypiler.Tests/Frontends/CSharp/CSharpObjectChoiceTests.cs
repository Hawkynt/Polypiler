using NUnit.Framework;

namespace Polypiler.Tests.Frontends.CSharp;

/// <summary>Choices between objects of several classes (#3964).</summary>
[TestFixture]
public sealed class CSharpObjectChoiceTests {

  private static string Source(string body, string members) => $$"""
    using System;
    public interface INamed { int Name(); }
    public abstract class Base : INamed { public abstract int N(); public int Name() => this.N() * 2; }
    public class One : Base { public override int N() => 1; }
    public sealed class Eleven : One { public override int N() => 11; }
    public sealed class Two(int more) : Base { public override int N() => 2 + more; }
    public static class Snippet {
      private static int Of(Base b) => b.N();
      {{members}}
      public static int F(int n) { {{body}} }
    }
    """;

  /// <summary>Test design 1 to 4: returned.</summary>
  [TestCase("private static Base Create(int k) => k switch { 1 => new One(), 2 => new Two(k), _ => new One() };")]
  [TestCase("private static Base Create(int k) { return k switch { 1 or 3 => new One(), > 3 when k < 8 => new Two(k), _ => new Eleven() }; }")]
  [TestCase("private static Base Create(int k) => k > 1 ? new One() : new Two(k);")]
  [TestCase("private static Base Create(int k) => k > 1 ? new One() : k > 0 ? new Eleven() : new Two(k);")]
  [TestCase("private static Base Create(int k) => k switch { 1 => new One(), 2 => new Two(k), _ => throw new IndexOutOfRangeException() };")]
  [TestCase("private static Base Create(int k) => k switch { 1 => new Eleven(), 2 => null, 3 => new Two(1), _ => new One() };")]
  [TestCase("private static Base Create(int k) => (k & 3) switch { 0 => k > 4 ? new One() : new Two(7), 1 => new One(), _ => new Two(9) };")]
  [TestCase("private static Base Create(int k) { var i = k; return i++ > 1 ? new One() : new Two(i); }")]
  public void Returned_IsAnyClass(string member) => CSharpSourceAgreement.Require(Source("return Create(n).N();", member));

  /// <summary>A returned choice is written without a temporary or a cast.</summary>
  [Test]
  public void Returned_NeedsNoTemporary() {
    var text = CSharpSourceAgreement.Require(Source("return Create(n).N();", "private static Base Create(int k) => k switch { 1 => new One(), _ => new Two(k) };"));
    Assert.That(text, Does.Contain("return new One();").And.Contain("return new Two(k);"));
  }

  /// <summary>An interface as the type of the whole.</summary>
  [Test]
  public void Returned_IsAnInterface() => CSharpSourceAgreement.Require(Source("return Create(n).Name();", "private static INamed Create(int k) => k switch { 1 => new One(), 2 => new Two(k), _ => new Eleven() };"));

  /// <summary>Test design 1 to 4: anywhere else.</summary>
  [TestCase("Base b = n > 1 ? new One() : new Two(n); return b.N();")]
  [TestCase("Base b = n switch { 1 => new One(), 2 => new Two(n), 3 => new Eleven(), _ => new Two(0) }; return b.N();")]
  [TestCase("Base b; b = n > 1 ? new Two(n) : new One(); return b.N();")]
  [TestCase("Base b = n > 1 ? (Base)new One() : new Two(n); return b.N();")]
  [TestCase("return Of(n > 1 ? new Two(n) : new One()) * 10 + Of(n switch { 1 => new One(), _ => new Two(3) });")]
  [TestCase("INamed b = n > 1 ? new One() : new Two(n); return b.Name();")]
  [TestCase("One b = n > 1 ? new One() : new Eleven(); return b.N();")]
  [TestCase("Base b = n > 1 ? null : new Two(n); return b.N();")]
  [TestCase("Base b = n > 1 ? new Two(n) : null; return b == null ? 0 : b.N();")]
  [TestCase("var r = 0; for (var i = 0; i < 4; ++i) { Base b = i == n ? new One() : new Two(i); r = r * 10 + b.N(); } return r;")]
  public void Chosen_IsAnyClass(string body) => CSharpSourceAgreement.Require(Source(body, ""));

  /// <summary>Test design 5.</summary>
  [Test]
  public void Switch_ThatLeavesValuesOutIsRefused()
    => CSharpSourceAgreement.RequireRefusal(Source("return Create(n).N();", "private static Base Create(int k) => k switch { 1 => new One(), 2 => new Two(k) };"), "a switch expression that does not cover every value");

}
