using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.CSharp;

/// <summary>
/// Records without a parameter list, default values of positional parameters and <c>required</c> members (#3608):
/// what the module computes against the C# compiler's build of the same source, and the refusals.
/// </summary>
[TestFixture]
public sealed class CSharpOptionRecordTests {

  private static string Snippet(string types, string body) => $"using System; using System.Diagnostics.CodeAnalysis;\n{types} public static class Snippet {{ public static int F(int n) {{ {body} }} }}";

  private static IrModule AgreesWithDotNet(string types, string body) {
    var source = Snippet(types, body);
    var module = PrototypeFixture.Import("Snippet.cs", source);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var built = GeneratedCSharp.Compile(source, false);
    foreach (var argument in new[] { 0, 1, 5, -3 }) {
      var call = new PrototypeCall("F", [argument]);
      Assert.That(PrototypeFixture.InterpretedOutcome(module, call), Is.EqualTo(built.Outcome(call)), call.ToString());
    }

    return module;
  }

  private static IrClassType Class(IrModule module, string name) => module.Types.OfType<IrClassType>().Single(declared => declared.Name == name);

  /// <summary>Test design 1: a record without a parameter list is one with a constructor without parameters.</summary>
  [TestCase("public sealed record R { public int A { get; init; } = 4096; public int B { get; init; } }", "var r = new R { B = n }; return r.A + r.B;")]
  [TestCase("public record R { public int A { get; set; } = 7; }", "var r = new R(); r.A += n; return r.A;")]
  [TestCase("public sealed record class R { public int A = 3; public readonly int[] T = new int[4]; }", "var r = new R(); r.T[1] = n; return r.A + r.T[1] + r.T.Length;")]
  [TestCase("public sealed record R { public int A { get; init; } = 9; internal void Check() { if (this.A is < 0 or > 100) throw new ArgumentOutOfRangeException(nameof(this.A)); } public int Twice() => A * 2; }", "var r = new R { A = n }; try { r.Check(); } catch (ArgumentOutOfRangeException) { return -7; } return r.Twice();")]
  [TestCase("public sealed record R { public int A { get; init; } = 2; }", "var a = new R { A = n }; var b = new R { A = 1 }; return (a == b ? 1 : 0) + (a != b ? 10 : 0) + (a.Equals(b) ? 100 : 0);")]
  [TestCase("public sealed record R { } static class H { public static bool Same(R a, R b) => a == b; }", "return H.Same(new R(), new R()) ? n : 0;")]
  [TestCase("public sealed record R;", "var r = new R(); return r == new R() ? n : 0;")]
  public void Record_WithoutAParameterList(string type, string body) {
    var record = Class(AgreesWithDotNet(type, body), "R");
    Assert.Multiple(() => {
      Assert.That(record.IsRecord);
      Assert.That(record.Constructors, Has.Count.EqualTo(1));
    });
  }

  /// <summary>Test design 2: explicit constructors, which run the initializers, and copy constructors, which do not.</summary>
  [TestCase("public sealed record R { public int A { get; init; } = 5; public int B = 7; public R(int b) { B += b; } }", "var r = new R(n); return r.A * 100 + r.B;", 1)]
  [TestCase("public sealed record R { public int A { get; init; } = 5; public int B = 7; public R() { } public R(int a) : this() { A = a; } }", "var r = new R(n); return r.A * 100 + r.B + new R().A;", 2)]
  [TestCase("public sealed record R { public int A { get; init; } = 5; public int B = 7; public R(R other) { A = other.A; } }", "var r = new R { A = n, B = 9 }; var s = new R(r); return s.A * 100 + s.B * 10 + r.B;", 2)]
  [TestCase("public sealed record R { public int A { get; init; } = 5; public int B = 7; public R(int a) { A = a; } public R(R other) { A = other.A + 1; } }", "var r = new R(n); var s = new R(r); return s.A * 100 + s.B * 10 + r.B;", 2)]
  [TestCase("public sealed record R(int A) { public int B = 7; public R(R other) { A = other.A + 1; } }", "var r = new R(n); var s = new R(r); return s.A * 100 + s.B * 10 + r.B;", 2)]
  [TestCase("public sealed class R { public int A = 5; public int B = 7; public R() { } public R(R other) { A = other.A; } }", "var r = new R(); r.A = n; var s = new R(r); return s.A * 100 + s.B;", 2)]
  [TestCase("public sealed record R { public int A = 5; public int B = 7; public R(string other) { A = other.Length; } }", "var r = new R(\"abc\"); return r.A * 100 + r.B + n;", 1)]
  public void Constructors_RunTheInitializersButForACopy(string type, string body, int constructors)
    => Assert.That(Class(AgreesWithDotNet(type, body), "R").Constructors, Has.Count.EqualTo(constructors));

  /// <summary>Test design 3 and 4: the default of each kind, and none, the last, a middle and every one left out.</summary>
  [TestCase("int A = 3, int B = 4, int C = 5", "var r = new R(); return r.A * 100 + r.B * 10 + r.C + n;")]
  [TestCase("int A, int B = 4, int C = 5", "var r = new R(n); return r.A * 100 + r.B * 10 + r.C;")]
  [TestCase("int A, int B = 4, int C = 5", "var r = new R(n, 6); return r.A * 100 + r.B * 10 + r.C;")]
  [TestCase("int A, int B = 4, int C = 5", "var r = new R(n, C: 6); return r.A * 100 + r.B * 10 + r.C;")]
  [TestCase("int A, int B = 4, int C = 5", "var r = new R(n, 1, 2); return r.A * 100 + r.B * 10 + r.C;")]
  [TestCase("int A, bool B = true, long C = 5000000000", "var r = new R(n); return r.B ? (int)(r.C >> 30) + r.A : 0;")]
  [TestCase("int A, byte B = 255, double C = 1.5", "var r = new R(n); return r.A + r.B + (int)(r.C * 2);")]
  [TestCase("int A, E B = E.Y", "var r = new R(n); return r.B == E.Y ? r.A : (int)r.B;")]
  [TestCase("int A, byte[] B = null", "var r = new R(n); return r.B is null ? r.A : r.B.Length;")]
  public void PositionalParameter_WithADefault(string parameters, string body) => AgreesWithDotNet($"public enum E {{ X, Y = 5 }} public sealed record R({parameters});", body);

  /// <summary>Test design 3: an explicit constructor that leaves the default of the positional one out.</summary>
  [Test]
  public void PositionalParameter_LeftOutByAnotherConstructor()
    => AgreesWithDotNet("public sealed record R(int A, int B = 4) { public R(bool twice) : this(twice ? 2 : 1) { } }", "var r = new R(n > 0); return r.A * 10 + r.B;");

  /// <summary>Test design 7: a member written out in place of a parameter has the value of its initializer, or zero.</summary>
  [TestCase("(int A, int B) { public int A { get; init; } = A & 7; }", "var r = new R(n, 2); return r.A * 10 + r.B;")]
  [TestCase("(int A, int B) { public int B { get; init; } = A + B; }", "var r = new R(n, 2); return r.A * 10 + r.B;")]
  [TestCase("(int A, int B = 4) { public int A { get; set; } = A; }", "var r = new R(n); r.A += 1; return r.A * 10 + r.B;")]
  [TestCase("(int A, int B) { public int A = A * 2; }", "var r = new R(n, 2); return r.A * 10 + r.B;")]
  [TestCase("(int A, int B) { public int A => B * 3; }", "var r = new R(n, 2); return r.A * 10 + r.B;")]
  [TestCase("(int A, int B) { public int A { get; init; } }", "var r = new R(n, 2); return r.A * 10 + r.B;")]
  [TestCase("(int @int, int B) { public int C = 1; }", "var r = new R(n, 2); return r.@int * 10 + r.B + r.C;")]
  [TestCase("(int A, int B) { public int A { get; init; } = A & 7; }", "return (new R(n, 2) == new R(n + 8, 2) ? 1 : 0) + n;")]
  public void PositionalParameter_WrittenOut(string record, string body) => AgreesWithDotNet($"#pragma warning disable CS8907\npublic sealed record R{record}", body);

  /// <summary>Test design 5: <c>required</c> is a check of the C# compiler, and the member one like any other.</summary>
  [TestCase("public sealed class R { public required int A { get; init; } public int B { get; set; } = 2; }", "var r = new R { A = n }; return r.A * 10 + r.B;")]
  [TestCase("public sealed class R { public required int A; public required byte[] D { get; set; } }", "var r = new R { A = n, D = new byte[3] }; return r.A * 10 + r.D.Length;")]
  [TestCase("public sealed record R { public required int A { get; init; } public required int B; }", "var r = new R { A = n, B = 1 }; return r.A * 10 + r.B;")]
  [TestCase("public sealed record R(int C) { public required int A { get; init; } }", "var r = new R(3) { A = n }; return r.A * 10 + r.C;")]
  [TestCase("public sealed class R { public required int A { get; init; } [SetsRequiredMembers] public R(int a) { A = a; } }", "return new R(n).A;")]
  public void Required_IsAMemberLikeAnyOther(string type, string body) => AgreesWithDotNet(type, body);

  /// <summary>Test design 6: what stays refused, by name.</summary>
  [TestCase("public sealed record R(params int[] A);", "return new R(n).A[0];", "a positional parameter with a modifier or an attribute")]
  [TestCase("public sealed record R(in int A);", "return new R(n).A;", "a positional parameter with a modifier or an attribute")]
  [TestCase("public sealed record R([property: Obsolete] int A = 1);", "var r = new R(n); return n;", "a positional parameter with a modifier or an attribute")]
  [TestCase("public sealed record R { public int A { get; init; } }", "var r = new R(); var s = r with { A = n }; return s.A;", "a with expression")]
  [TestCase("public record B { public int A; } public sealed record R : B { }", "return new R().A;", "a record in a hierarchy")]
  public void Refused_ByName(string type, string body, string reason) {
    var result = CSharpFrontend.Import("Snippet.cs", Snippet(type, body));
    Assert.That(result.Module, Is.Null);
    Assert.That(result.Diagnostics.Select(diagnostic => $"{diagnostic.Code} {diagnostic.Message}"), Has.Some.StartsWith(CSharpFrontend.Unsupported).And.Some.Contains(reason));
  }

}
