using NUnit.Framework;

namespace Polypiler.Tests.Frontends.CSharp;

/// <summary>What a <c>foreach</c> walks is evaluated once, whatever its body does with the place it came from (#4051).</summary>
[TestFixture]
public sealed class CSharpLoopSourceTests {

  private static string Source(string body, string members = "") => $$"""
    using System;
    using System.Collections.Generic;
    public static class Snippet {
      private static byte[] Two(int i) { byte[] a = { (byte)i, (byte)(i + 1) }; return a; }
      {{members}}
      public static int F(int n) { var r = 0; {{body}} return r; }
    }
    """;

  /// <summary>Test design 1: a variable the body gives another value.</summary>
  [TestCase("var a = Two(n); foreach (var x in a) { r = r * 10 + x; a = Two(7); }")]
  [TestCase("var a = Two(n); foreach (var x in a) { r = r * 10 + x; a = new byte[0]; }")]
  [TestCase("var a = Two(n); foreach (var x in a) { r = r * 10 + x; if (n > 2) a = Two(5); } r = r * 10 + a[0];")]
  [TestCase("var a = Two(n); foreach (var x in a) { if (x == 2) continue; r = r * 10 + x; a = Two(7); }")]
  [TestCase("var s = \"ab\" + n; foreach (var c in s) { r = r * 3 + c; s = \"xyzuvw\"; }")]
  [TestCase("ReadOnlySpan<byte> s = Two(n); foreach (var x in s) { r = r * 10 + x; s = s[1..]; }")]
  [TestCase("var l = new List<int> { n, 2 }; foreach (var x in l) { r = r * 10 + x; l = new List<int> { 7, 8, 9 }; } r += l.Count;")]
  [TestCase("var a = Two(n); foreach (var x in a) foreach (var y in a) { r = r * 10 + x + y; a = Two(x); }")]
  public void Variable_TheBodyReplacesIsWalkedAsItWas(string body) => CSharpSourceAgreement.Require(Source(body));

  /// <summary>Test design 2: another function replaces the variable.</summary>
  [TestCase("var a = Two(n); foreach (var x in a) { r = r * 10 + x; Next(ref a); }", "private static void Next(ref byte[] a) { a = Two(7); }")]
  [TestCase("var a = Two(n); void Next() { a = Two(7); } foreach (var x in a) { r = r * 10 + x; Next(); }", "")]
  [TestCase("var a = Two(n); Action next = () => a = Two(7); foreach (var x in a) { r = r * 10 + x; next(); }", "")]
  public void Variable_AFunctionReplacesIsWalkedAsItWas(string body, string members) => CSharpSourceAgreement.Require(Source(body, members));

  /// <summary>Test design 3: elements the body writes are seen by the passes that follow.</summary>
  [TestCase("var a = Two(n); foreach (var x in a) { r = r * 10 + x; a[1] = 9; }")]
  [TestCase("var a = Two(n); foreach (var x in a) { r = r * 10 + x; a[1] = 9; a = Two(7); a[0] = 3; } r = r * 10 + a[0];")]
  public void Elements_TheBodyWritesAreSeen(string body) => CSharpSourceAgreement.Require(Source(body));

  /// <summary>Test design 4: a loop whose body leaves the variable alone walks the variable itself, also one a closure only reads.</summary>
  [TestCase("var a = Two(n); foreach (var x in a) r = r * 10 + x;")]
  [TestCase("var a = Two(n); a = Two(n + 1); foreach (var x in a) r = r * 10 + x; a = Two(1); r += a[0];")]
  [TestCase("var a = Two(n); Func<int> first = () => a[0]; foreach (var x in a) r = r * 10 + x + first();")]
  public void Variable_TheBodyLeavesAloneHasNoCopy(string body)
    => Assert.That(CSharpSourceAgreement.Require(Source(body)), Does.Contain("in a)").Or.Contain("a.Length").Or.Contain("in a.V"));

}
