using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.CSharp;

/// <summary>
/// Automatic properties, default values and named arguments of structs (#3218), held against the C#
/// compiler's build of the same source.
/// </summary>
[TestFixture]
public sealed class CSharpStructPropertyTests {

  private static IrModule AgreesWithDotNet(string declarations, string members) {
    var source = $"using System; {declarations} public static class Snippet {{ {members} }}";
    var module = PrototypeFixture.Import("Snippet.cs", source);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var built = GeneratedCSharp.CompileSource(source);
    var target = CSharpProfile.Parse("net10.0");
    var text = LegalizedCSharp.Emit(module, target)[0].Content;
    Assert.That(GeneratedCSharp.ComplaintsFor(text, target.Name, target.LanguageVersionName), Is.Empty, text);
    var written = GeneratedCSharp.CompileSource(text);
    Assert.Multiple(() => {
      foreach (var n in new[] { -1, 0, 1, 2 }) {
        var call = new PrototypeCall("F", [n]);
        Assert.That(PrototypeFixture.InterpretedOutcome(module, call), Is.EqualTo(built.Outcome(call)), call.ToString());
        Assert.That(written.Outcome(call), Is.EqualTo(built.Outcome(call)), $"{call} as written back");
      }
    });
    return module;
  }

  private static void IsRefused(string source, string construct) {
    var import = CSharpFrontend.Import("Snippet.cs", "using System; " + source);
    Assert.Multiple(() => {
      Assert.That(import.Module, Is.Null);
      Assert.That(import.Diagnostics.Select(diagnostic => $"{diagnostic.Code} {diagnostic.Message}"), Has.Some.EqualTo($"PLY1002 '{construct}' is not supported yet"));
    });
  }

  /// <summary>Test design 1: every form of automatic property, read and written.</summary>
  [TestCase("public struct S { public int A { get; } public long B { get; } public S(int a, long b) { A = a; this.B = b; } }", "public static long F(int n) { var s = new S(n, 5); return s.A * s.B; }")]
  [TestCase("public struct S { public int A { get; set; } public byte B { get; private set; } }", "public static long F(int n) { var s = new S(); s.A = n; s.A += 3; ++s.A; return s.A * 10 + s.B; }")]
  [TestCase("public readonly struct S { public int A { get; init; } public bool B { get; init; } }", "public static long F(int n) { var s = new S { A = n, B = n > 0 }; return (s.B ? 100 : 0) + s.A + G(new S { A = 7 }); } static int G(S s) => s.A;")]
  [TestCase("public readonly struct S { public required int A { get; init; } }", "public static long F(int n) => new S { A = n }.A;")]
  [TestCase("public struct S { public int A { get; init; } public int B; public int Sum => A + B; }", "public static long F(int n) { var s = new S { B = 2, A = n }; s.B = 9; var t = new S[] { s, default }; return t[0].Sum * 10 + t[1].Sum; }")]
  [TestCase("public record struct S { public int A { get; set; } public int B { get; init; } }", "public static long F(int n) { var s = new S { A = n, B = 1 }; var t = s; t.A = 1; return (s == t ? 1 : 0) + (s.Equals(new S { A = n, B = 1 }) ? 10 : 0); }")]
  public void AutomaticProperty_IsAField(string declarations, string members) => AgreesWithDotNet(declarations, members);

  /// <summary>Test design 2: a property in place of a positional parameter, and one beside them.</summary>
  [TestCase("int A { get; init; } = A;"), TestCase("int A { get; } = (B);"), TestCase("int A { get; set; } = 4;"), TestCase("long C { get; init; } = A;"), TestCase("int C { get; init; } = B;"), TestCase("int C { get; set; } = 6;"), TestCase("int C { get; set; }"), TestCase("bool C { get; }")]
  public void PropertyOfARecord_TakesItsValue(string property) {
    var c = property.Contains(" C ") ? property.StartsWith("bool") ? "(s.C ? 1 : 0)" : "s.C" : "0";
    AgreesWithDotNet($"\n#pragma warning disable CS8907\npublic record struct S(int A, int B) {{ public {property} }}", $"public static long F(int n) {{ var s = new S(n, 3); var t = new S(3, n); return s.A * 1000 + s.B * 100 + {c} * 10 + (s == t ? 1 : 0); }}");
  }

  /// <summary>Test design 3: arguments given, left out, named.</summary>
  [TestCase("new S(n)"), TestCase("new S(n, 2)"), TestCase("new S(n, 2, false)"), TestCase("new S()"), TestCase("new S(n, On: false)"), TestCase("new S(Step: n, Min: 5)"), TestCase("new S(Min: G(), Step: G())")]
  public void Argument_GoesToItsParameter(string made) {
    AgreesWithDotNet("public readonly record struct S(int Min, int Step = 1, bool On = true);", $"static int _k; static int G() => ++_k; public static long F(int n) {{ _k = n; var s = {made}; return s.Min * 100 + s.Step * 10 + (s.On ? 1 : 0); }}");
    AgreesWithDotNet("public struct S { public int Min; public int Step; public bool On; public S(int Min, int Step = 1, bool On = true) { this.Min = Min; this.Step = Step; this.On = On; } }", $"static int _k; static int G() => ++_k; public static long F(int n) {{ _k = n; var s = {made}; return s.Min * 100 + s.Step * 10 + (s.On ? 1 : 0); }}");
  }

  /// <summary>Test design 4: a settings value with every member at once, as <c>HashSizeRange</c> of the corpus has them.</summary>
  [Test]
  public void Range_ComputesWhatTheBuildDoes() => AgreesWithDotNet("""
    public readonly record struct Range(int Min, int Max, int Step = 1) {
      public int Min { get; init; } = Min;
      public int Max { get; init; } = Max;
      public int Step { get; init; } = Step;
      public static Range Exact(int bits) => new(bits, bits);
      public bool Contains(int bits) => Step > 0 && bits >= Min && bits <= Max && (bits - Min) % Step == 0;
    }
    """, "public static long F(int n) { Range[] all = [Range.Exact(1), new(0, 4, 2), new(Max: 3, Min: n)]; var found = 0; foreach (var one in all) found = found * 10 + (one.Contains(n) ? 1 : 2); return found; }");

  /// <summary>Test design 5: constructors that call another.</summary>
  [TestCase("public record struct S(byte R, byte G, byte B) { public S(byte red, byte green) : this(red, green, 255) { } public S(byte red) : this(red, green: 7) { } }", "public static long F(int n) { var s = new S((byte)n, 2); var t = new S((byte)n); return s.R + s.G * 1000 + s.B + t.G * 100000 + t.B; }")]
  [TestCase("public struct S { public int A; public long B; public S(int a, long b) { A = a; B = b; } public S(long b) : this(3, b) { } public S(int b, bool _) : this(b) { } }", "public static long F(int n) => new S(5L).A * 10 + new S(n, true).B;")]
  [TestCase("public struct S { public S(int a) : this(a, a) { } public int A; public int B; public S(int b, int a) { A = a; B = b; } }", "public static long F(int n) { var s = new S(n); return s.A * 10 + s.B; }")]
  public void ConstructorThatCallsAnother_GivesItsFields(string declarations, string members) => AgreesWithDotNet(declarations, members);

  /// <summary>Test design 6: what stays refused, by name.</summary>
  [TestCase("public record struct S(int A) { public int B { get; init; } = A * 2; }", "a property initializer of a struct that is neither a parameter nor a constant")]
  [TestCase("public record struct S(int A) { public string B { get; init; } }", "a field of the type string of a struct")]
  [TestCase("public record struct S(int A) { public byte[] B { get; init; } }", "a member of the type u8[] of a record struct without a value")]
  [TestCase("public record struct S(int A) { public int A => 5; }", "the property A of a struct in place of a parameter")]
  [TestCase("public struct S { public int A { get; } = 1; public S(int a) { } }", "a property initializer of a struct")]
  [TestCase("public struct S { public int A; public S(int a) { A = a; } public S(long a) : this(1) { A = 2; } }", "a constructor that calls another and does more")]
  [TestCase("public struct S { public double A; public S(float a) { A = a; } public S(int a, int b) : this(a) { } }", "a parameter that becomes f32 and then f64")]
  [TestCase("public struct S { public int A; public S(int a) { A = a; } public S(long a) : this((int)a + 1) { } }", "a constructor with logic beyond giving each field a parameter or a constant")]
  [TestCase("public struct S { public int A; public S(int a) : this() { A = a; } }", "a constructor that calls another and does more")]
  [TestCase("public struct S { public int A; public S(in int a) { A = a; } }", "a constructor parameter with a modifier")]
  [TestCase("public record struct S(in int A);", "a positional parameter with a modifier or an attribute")]
  [TestCase("public struct S { public new int A { get; set; } }", "the modifier new on a property"), TestCase("public struct S { [Obsolete] public int A { get; set; } }", "the attribute [Obsolete] on a property")]
  [TestCase("public struct S { public virtual int A { get; } }", "", TestName = "a modifier no struct has")]
  public void OutOfScope_IsRefused(string declarations, string construct) {
    if (construct.Length == 0)
      Assert.That(CSharpFrontend.Import("Snippet.cs", $"{declarations} public static class Snippet {{ }}").Diagnostics.Single().Code, Is.EqualTo("PLY1000"));
    else
      IsRefused($"{declarations} public static class Snippet {{ public static int F(int n) => n; }}", construct);
  }

  /// <summary>Test design 3: names that move an effect past another are refused as for a method.</summary>
  [Test]
  public void NamedArgumentsOutOfOrderWithEffects_AreRefused()
    => IsRefused("public record struct S(int A, int B); public static class Snippet { static int _k; static int G() => ++_k; public static int F(int n) => new S(B: G(), A: G()).A; }", "named arguments with effects in an order other than that of the parameters");

}
