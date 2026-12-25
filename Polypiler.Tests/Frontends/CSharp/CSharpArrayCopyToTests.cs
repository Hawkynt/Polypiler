using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.CSharp;

/// <summary>
/// <c>CopyTo</c> of an array (#3046): what the imported module copies, and that it copies nothing where the
/// target is too short, against the C# compiler's build of the same source.
/// </summary>
[TestFixture]
public sealed class CSharpArrayCopyToTests {

  /// <summary>Holds the target, the source and the count of calls after <c>G</c> against the C# compiler's build.</summary>
  private static IrModule AgreesWithDotNet(string body, params int[] numbers) {
    var source = Source(body);
    var module = PrototypeFixture.Import("Snippet.cs", source);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var built = GeneratedCSharp.Compile(source, false);
    foreach (var number in numbers) {
      var call = new PrototypeCall("F", [number]);
      Assert.That(PrototypeFixture.InterpretedOutcome(module, call), Is.EqualTo(built.Outcome(call)), call.ToString());
    }

    return module;
  }

  private static string Source(string body) => $$"""
    using System;
    using System.Collections.Generic;
    public sealed class Box { public int[] V; public Box(int[] v) { V = v; } public void Put(int[] t, int i) => V.CopyTo(t, i); }
    public static class Snippet {
      static readonly int[] Table = { 7, 8, 9 };
      static readonly int[] State = { 0, 0, 0, 0 };
      static int _calls;
      static int N(int n) { _calls++; return n; }
      static int[] Made(int[] a) { _calls += 10; return a; }
      static int Step(int[] a, int[] t, ref int p) { a.CopyTo(t, p++); return p; }
      static int G(int[] a, int[] t, int n) { {{body}}{{(body.Contains("return") ? "" : " return 1;")}} }
      public static string F(int n) { _calls = 0; Array.Clear(State); var a = new int[] { 1, 2, 3 }; var t = new int[6]; int r; try { r = G(a, t, n); } catch (Exception) { r = -1; } var s = r + " " + _calls; foreach (var x in t) s += " " + x; foreach (var x in a) s += " " + x; return s; }
    }
    """;

  /// <summary>Test design 1 and 2: each kind of source, with an index before, at and behind the ends of the target.</summary>
  [TestCase("a.CopyTo(t, n);"), TestCase("var b = new Box(a); b.V.CopyTo(t, n);"), TestCase("new Box(a).Put(t, n);"), TestCase("Made(a).CopyTo(t, n);"), TestCase("Table.CopyTo(t, n);"), TestCase("(a).CopyTo((t), n);")]
  [TestCase("new int[] { 5, 6 }.CopyTo(t, n);"), TestCase("new int[0].CopyTo(t, n);"), TestCase("new int[6].CopyTo(t, n);"), TestCase("var b = new Box(new int[4]); a.CopyTo(b.V, n); return b.V[1];")]
  public void Copy_IsThatOfDotNet(string body) => AgreesWithDotNet(body, -1, 0, 1, 3, 4, 6, 7);

  /// <summary>Test design 3: each element type.</summary>
  [TestCase("byte"), TestCase("sbyte"), TestCase("short"), TestCase("ushort"), TestCase("uint"), TestCase("long"), TestCase("ulong"), TestCase("float"), TestCase("double")]
  public void EveryElement_IsCopied(string type) => AgreesWithDotNet($"var x = new {type}[] {{ 1, 100 }}; var y = new {type}[4]; x.CopyTo(y, n); return (int)(y[0] * 1000 + y[1] * 7 + y[2]);", 0, 1, 2, 3);

  /// <summary>Test design 3: an array copied into itself, which only fits at its start.</summary>
  [Test]
  public void Itself_IsLeftAsItIs() => AgreesWithDotNet("t[2] = 4; t.CopyTo(t, n);", 0, 1);

  /// <summary>Test design 4: the source comes before the target and the index, each evaluated once.</summary>
  [TestCase("Made(a).CopyTo(Made(t), N(n));"), TestCase("a.CopyTo(t, n++); return n;"), TestCase("a.CopyTo(t, (a = new int[] { 9, 9 }).Length - n);"), TestCase("return Step(a, t, ref n) * 10 + n;"), TestCase("a.CopyTo(a = t, n);")]
  public void Effects_HappenOnceAndInOrder(string body) => AgreesWithDotNet(body, 0, 1, 2, 5);

  /// <summary>Test design 5: a <c>static readonly</c> array that is copied into is state of the module.</summary>
  [TestCase("a.CopyTo(State, n); return State[0] * 100 + State[1] * 10 + State[3];"), TestCase("a.CopyTo(Snippet.State, n); return State[1];")]
  public void ReadOnlyTarget_IsState(string body) => AgreesWithDotNet(body, 0, 1, 2);

  /// <summary>Test design 1: the C# written back compiles and copies the same.</summary>
  [Test]
  public void WrittenBack_CopiesTheSame() {
    var module = AgreesWithDotNet("Made(a).CopyTo(t, n);", 2);
    var text = LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content;
    var call = new PrototypeCall("F", [2]);
    Assert.That(GeneratedCSharp.Compile(text, false).Outcome(call), Is.EqualTo(PrototypeFixture.InterpretedOutcome(module, call)), text);
  }

  /// <summary>Test design 6: what stays refused.</summary>
  [TestCase("a.CopyTo(new long[4], n);", "Array.CopyTo from i32[] to i64[]"), TestCase("a.CopyTo(t, 1L);", "Array.CopyTo"), TestCase("a.CopyTo(index: n, array: t);", "InvocationExpression"), TestCase("new[] { a, t }.CopyTo(new int[2][], n);", "Array.CopyTo on an array of arrays")]
  [TestCase("new List<int> { 1 }.CopyTo(t, n);", "List<int>.CopyTo")]
  public void OtherForms_AreRefusedByName(string body, string message) {
    var result = CSharpFrontend.Import("Snippet.cs", Source(body));
    Assert.That(result.Module, Is.Null);
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains(message), string.Join("; ", result.Diagnostics));
  }

}
