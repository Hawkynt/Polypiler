using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.CSharp;

/// <summary>
/// Methods, computed properties and constants of structs (#3217), held against the C# compiler's build
/// of the same source.
/// </summary>
[TestFixture]
public sealed class CSharpStructMemberTests {

  private const string Rect = """
    public readonly record struct Rect(int X, int Y, int Width, int Height) {
      public int Right => this.X + this.Width;
      public int Bottom { get { return Y + Height; } }
      public bool IsEmpty { get => Width <= 0 || this.Height <= 0; }
      public Rect ClampTo(int width, int height) {
        var left = Math.Max(0, this.X);
        var top = Math.Max(0, Y);
        return new(left, top, Math.Max(0, Math.Min(width, Right) - left), Math.Max(0, Math.Min(height, this.Bottom) - top));
      }
      public override string ToString() => $"{this.Width}x{Height}+{X}+{this.Y}";
    }
    """;

  private const string Cell = "public struct Cell { public int N; public Cell(int n) { N = n; } public int Twice() => N * 2; public int Plus(int a, int b = 5) => this.Twice() + a * b; public int Inverse => 12 / N; public int Self(Cell other) => other.N * 10 + N; public Cell Next() { var next = this; next.N++; return next; } }";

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
      foreach (var n in new[] { -1, 0, 1, 2, 3 }) {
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

  /// <summary>Test design 1: a rectangle with computed properties and a method that makes another.</summary>
  [TestCase("var r = new Rect(n, 1, 3, n); return r.Right * 100 + r.Bottom * 10 + (r.IsEmpty ? 1 : 0);"), TestCase("var r = new Rect(n, -n, 3, 2).ClampTo(2, n); return r.X * 1000 + r.Y * 100 + r.Width * 10 + r.Height;")]
  [TestCase("return new Rect(1, 2, 3, n).ToString().Length;"), TestCase("return new Rect(n, 0, 1, 1) == new Rect(1, 0, 1, 1).ClampTo(9, 9) ? 1 : 0;")]
  public void Rectangle_ComputesWhatTheBuildDoes(string body) => AgreesWithDotNet(Rect, $"public static int F(int n) {{ {body} }}");

  /// <summary>Test design 2: every form a receiver takes.</summary>
  [TestCase("public static int F(int n) { var c = new Cell(n); return c.Twice(); }"), TestCase("public static int F(int n) => G(new Cell(n)); static int G(Cell c) => c.Plus(2);")]
  [TestCase("public static int F(int n) { var a = new[] { new Cell(4), new Cell(n) }; a[0].N = 7; return a[0].Twice() + a[1].Plus(1, n); }"), TestCase("static Cell G(int n) => new(n); public static int F(int n) => G(n).Twice() + new Cell(3).Twice() + G(n).Next().Next().N;")]
  [TestCase("sealed class Box { public Cell Kept; } public static int F(int n) { var b = new Box(); b.Kept.N = n; return b.Kept.Plus(b.Kept.N) + b.Kept.Inverse; }"), TestCase("struct Outer { public Cell Inner; public int Deep() => Inner.Twice() + this.Inner.Plus(3); } public static int F(int n) { var o = new Outer(); o.Inner.N = n; return o.Deep() + o.Inner.Twice(); }")]
  [TestCase("public static int F(int n) { var c = new Cell(n); var d = c.Next(); return c.N * 100 + d.N * 10 + (c).Twice(); }"), TestCase("public static int F(int n) { var c = new Cell(n); return c.Self(c.Next()) + c.Self(new Cell(n++)) + n; }")]
  [TestCase("public static int F(int n) { Cell? c = n > 0 ? new Cell(n) : null; return c is null ? 5 : c.Value.Twice(); }"), TestCase("public static int F(int n) { var s = 0; foreach (var c in new[] { new Cell(1), new Cell(n) }) s = s * 10 + c.Twice(); return s; }")]
  [TestCase("static int _calls; static Cell Make(int n) { ++_calls; return new(n); } static int Arg() => ++_calls * 10; public static int F(int n) { _calls = 0; return Make(n).Plus(Arg(), Arg()); }"), TestCase("static int G(ref int k) => ++k; public static int F(int n) { var c = new Cell(n); return c.Plus(G(ref n)) + G(ref c.N) + c.N; }")]
  [TestCase("sealed class Box { public Cell Kept; public int Own() => Kept.Twice() + this.Kept.Inverse; } public static int F(int n) { var b = new Box(); b.Kept.N = n; return b.Own(); }"), TestCase("public static int F(int n) { var c = new Cell(n); int[] a = [1, 2]; return c.Plus(a!.Length, c.N) + c.Plus(n - 1, -n); }")]
  public void Receiver_IsTheValueItHolds(string members) => AgreesWithDotNet(Cell, members);

  /// <summary>Test design 3: static methods, constants, tables and static properties, reached by the name of the struct and within it.</summary>
  [TestCase("public struct S { public const int Size = 14; public static readonly int[] Table = [3, 1, 4, 1]; public static int Of(int i) => Table[i] * Size; public int V; public int Get() => Of(V) + Size; }", "public static int F(int n) { var s = new S(); s.V = n; return s.Get() + S.Of(1) + S.Size + S.Table[0]; }")]
  [TestCase("public readonly record struct S(byte R, byte G) { public static S Of(int r, int g) => new((byte)r, (byte)g); public static S Red => new(255, 0); public static ReadOnlySpan<byte> Mark => \"RI\"u8; public static string Name => \"ri\"; public int Packed() => R << 8 | G; }", "public static int F(int n) => S.Of(n, 7).Packed() + S.Red.Packed() + S.Mark[1] + S.Name.Length;")]
  [TestCase("public struct S { static int _made; public int V; public static S Make(int v) { ++_made; return new S { V = v }; } public static int Made() => _made; public static void Clear() => _made = 0; }", "public static int F(int n) { S.Clear(); var a = S.Make(n); var b = S.Make(a.V + 1); return b.V * 10 + S.Made(); }")]
  [TestCase("public struct S { public int V; public int G() => V; public int G(int a) => V + a; public int G(byte[] a) => V + a.Length; public static int G(S s, int a) => s.V * a; }", "public static int F(int n) { var s = new S { V = n }; return s.G() + 10 * s.G(1) + 100 * s.G(new byte[3]) + 1000 * S.G(s, 4); }")]
  [TestCase("public struct S { public int V; public static T Id<T>(T x) => x; public int W() => Id(V) + Id<byte>(3); }", "public static int F(int n) => new S { V = n }.W() + S.Id(5);")]
  [TestCase("public struct S { public int V; public static int Twice(int x) => 2 * x; }", "public static int F(int n) { Func<int, int> f = S.Twice; return f(n) + G(S.Twice); } static int G(Func<int, int> f) => f(3);")]
  [TestCase("public struct S { static int _k; public static int A { get => _k * 2; } public static int B { get { return _k + 1; } } public static int C { get => 5; } public static int D { get { return 6; } } public static int E { get; } = 7; public static void Set(int k) => _k = k; }", "public static int F(int n) { S.Set(n); return S.A * 10000 + S.B * 1000 + S.C * 100 + S.D * 10 + S.E; }")]
  [TestCase("public struct S { public int V; public int M() { static int Sum(int k) => k <= 0 ? 0 : k + Sum(k - 1); return Sum(V) + V; } }", "public static int F(int n) => new S { V = n }.M();")]
  public void StaticMember_IsOneOfTheModule(string declarations, string members) => AgreesWithDotNet(declarations, members);

  /// <summary>Test design 3: names that meet - a parameter called as the function calls its receiver, two structs with a member of one name, a member of the module.</summary>
  [TestCase("public struct A { public int V; public int Get(int value) => V * 10 + value; public int Two(int value2) { var value = V; return value + value2; } } public struct B { public int V; public int Get() => V; }", "static int A_Get(int n) => n; public static int F(int n) => new A { V = n }.Get(4) + new B { V = 3 }.Get() + A_Get(1) + new A { V = 1 }.Two(n);")]
  [TestCase("namespace N;", "public struct S { public int V; public int Get() => V + K; } const int K = 5; public static int F(int n) => new S { V = n }.Get();")]
  public void Names_DoNotMeet(string declarations, string members) => AgreesWithDotNet(declarations, members);

  /// <summary>Test design 4: what traps, throws and calls itself.</summary>
  [TestCase("public static int F(int n) { var a = new[] { new Cell(4), new Cell(0) }; return a[n].Twice(); }"), TestCase("public static int F(int n) => new Cell(n).Inverse;")]
  [TestCase("struct S { public int V; public int Sum(int k) => k <= 0 ? V : k + Sum(k - 1); public void Check() { if (V > 1) throw new InvalidOperationException(\"big\"); } } public static int F(int n) { var s = new S { V = n }; s.Check(); return s.Sum(n); }")]
  [TestCase("static int G() => throw new InvalidOperationException(\"g\"); public static int F(int n) { var a = new[] { new Cell(4) }; try { return a[n].Plus(G()); } catch (InvalidOperationException) { return -7; } }")]
  public void Trap_IsThatOfTheBuild(string members) => AgreesWithDotNet(Cell, members);

  /// <summary>Test design 5: a method that writes the struct it is called on, in every way it can.</summary>
  [TestCase("public void Step() { V++; }"), TestCase("public void Step() { this.V = 1; }"), TestCase("public void Step() => V += 2;"), TestCase("public void Step() { this = default; }"), TestCase("public int Step() => V = 3;"), TestCase("public void Step() { --V; }"), TestCase("public void Step() { V--; }")]
  [TestCase("static void G(ref int v) => v = 1; public void Step() => G(ref V);"), TestCase("public void Step() { (V, var k) = (1, 2); }"), TestCase("public void Step() { Inner.X = 1; } public T Inner;")]
  public void MethodThatWritesItsStruct_IsRefused(string member)
    => IsRefused($"public struct T {{ public int X; }} public struct S {{ public int V; {member} }} public static class Snippet {{ public static int F(int n) {{ var s = new S(); s.Step(); return s.V; }} }}", "the method Step of a struct, which writes the struct");

  /// <summary>Test design 5: a getter that writes its struct.</summary>
  [Test]
  public void PropertyThatWritesItsStruct_IsRefused()
    => IsRefused("public struct S { public int V; public int Next => ++V; } public static class Snippet { public static int F(int n) => new S().Next; }", "the property Next of a struct, which writes the struct");

  /// <summary>Test design 5: an argument changes the struct between the call and the start of the method, which C# sees.</summary>
  [TestCase("var c = new Cell(n); return c.Plus(c.N = 9);"), TestCase("var c = new Cell(n); return c.Plus(n, (c = new Cell(4)).N);"), TestCase("var c = new Cell(n); int G() { c = default; return 1; } return c.Plus(G());")]
  [TestCase("var b = new Box(); return b.C.Plus(b.C.N = n);"), TestCase("var b = new Box(); return b.C.Plus(b.Reset());"), TestCase("var a = new Cell[2]; return a[1].Plus(a[1].N++);")]
  [TestCase("var c = new Cell(n); Func<int> g = () => c.N = 9; return c.Plus(g());"), TestCase("var a = new Cell[2]; Func<int> g = () => a[1].N = 9; return a[1].Plus(g());"), TestCase("var c = new Cell(n); return (c).Plus((c = new Cell(3)).N);")]
  public void ArgumentThatChangesTheStruct_IsRefused(string body)
    => IsRefused($"{Cell} public sealed class Box {{ public Cell C; public int Reset() {{ C = default; return 1; }} }} public static class Snippet {{ public static int F(int n) {{ {body} }} }}", "a call of Cell.Plus whose arguments may change the struct");

  /// <summary>Test design 5: the method changes the place through another name.</summary>
  [TestCase("public int M(Box b) { b.C = default; return V; }", "b.C.M(b)"), TestCase("public int M(Box b) { b.C.V = 4; return V; }", "b.C.M(b)"), TestCase("public int M(Box b) { Reset(b); return V; } static void Reset(Box b) { b.C.V = 4; }", "b.C.M(b)")]
  [TestCase("public int M(Box b) { b.Reset(); return V; }", "b.C.M(b)"), TestCase("public int M(S[] a) { a[0] = default; return V; }", "a[0].M(a)"), TestCase("public int M(Action g) { g(); return V; }", "a[0].M(null)"), TestCase("public int M(I i) { i.Do(); return V; }", "b.C.M(null)"), TestCase("public int M(Box b) { new Box(); return V; }", "b.C.M(b)")]
  [TestCase("public int M(Box b) { b.Whole = default; return V; }", "b.C.M(b)")]
  [TestCase("public int M(int[] a) { ref var r = ref a[0]; r = 1; return V; }", "b.C.M(new int[1])"), TestCase("public int M(Box b) { (b.C, var k) = (default, 1); return V + k; }", "b.C.M(b)"), TestCase("public int M(Box b) { b.C.V--; return V; }", "b.C.M(b)")]
  public void MethodThatChangesThePlace_IsRefused(string member, string call)
    => IsRefused($"public struct S {{ public int V; {member} }} public interface I {{ void Do(); }} public sealed class Box {{ public S C; public void Reset() => C = default; public S Whole {{ get => C; set => C = value; }} }} public static class Snippet {{ public static int F(int n) {{ var b = new Box(); var a = new S[2]; var s = new S(); return {call}; }} }}", "a call of S.M, which may change the place the struct is in");

  /// <summary>Test design 5: a method that writes other things only is called on any place.</summary>
  [TestCase("public int M(int[] a) { var t = new S { V = 3 }; t.V++; var (x, y) = (V, 2); x += y; Out(out var k); return x + t.V + k; } static void Out(out int k) => k = 7;", "b.C.M(new int[2])")]
  [TestCase("public int M(int[] a) { for (var i = 0; i < a.Length; ++i) a[i] += V; Count(a); _seen = a[0]; return Total(a) + Wide + _seen; } static int _seen; static void Count(int[] a) => a[1]++; static int Total(int[] a) { var t = 0; foreach (var v in a) t += v; return t; } int Wide => V * 100;", "b.C.M(new int[2]) + a[1].M(new int[3])")]
  [TestCase("public int M(int[] a) { G(ref a[0]); return V + a[0]; } static void G(ref int k) => k = 1;", "b.C.M(new int[1]) + s.M(new int[1])")]
  [TestCase("public int M() { if (V > 2) throw new ArgumentException(\"no\"); return Math.Max(V, 1); }", "b.C.M() + a[1].M()")]
  [TestCase("public int M(S o) { int x = 1, y = V; (x, y) = (y, x); --x; o.V = 5; _ = o.V; return x * 10 + y + o.V; }", "b.C.M(s) + a[1].M(b.C)")]
  public void MethodThatWritesOtherThings_IsCalledOnAnyPlace(string member, string call)
    => AgreesWithDotNet($"public struct S {{ public int V; {member} }} public sealed class Box {{ public S C; }}", $"public static int F(int n) {{ var b = new Box(); b.C.V = n; var a = new S[2]; a[1].V = 2; var s = new S {{ V = 1 }}; Func<int> kept = () => s.V; return kept() + {call}; }}");

  /// <summary>Test design 6: the members out of scope.</summary>
  [TestCase("public bool Equals(S other) => true;", "the method Equals of a struct"), TestCase("public override int GetHashCode() => 1;", "the method GetHashCode of a struct"), TestCase("public System.Collections.Generic.IEnumerator<int> GetEnumerator() { yield return 1; }", "the method GetEnumerator of a struct")]
  [TestCase("public T Id<T>(T x) => x;", "a generic method of a struct"), TestCase("public int this[int i] => i;", "a IndexerDeclaration of a struct"), TestCase("public int P { get => 1; set { } }", "the property P of a struct"), TestCase("public static extern int G();", "extern"), TestCase("public async System.Threading.Tasks.Task<int> G() { await System.Threading.Tasks.Task.Yield(); return 1; }", "an async method of a struct"), TestCase("public new int P => 1;", "the modifier new on a property")]
  [TestCase("public static int P { get; } = G(); static int G() => 1;", "a static property that is not a constant"), TestCase("public static int P { get; set; }", "a static property that is not a constant"), TestCase("public static int X;", "a public mutable static field X")]
  [TestCase("[Obsolete] public int P => 1;", "the attribute [Obsolete] on a property"), TestCase("public ref int R(int[] a) => ref a[0];", "a ref expression"), TestCase("public int M(out int k) => k = 1;", "out")]
  public void MemberOutOfScope_IsRefused(string member, string construct)
    => IsRefused($"public record struct S(int A) {{ {member} }} public static class Snippet {{ public static int F(int n) => n; }}", construct);

  /// <summary>Test design 6: a method of a struct as a delegate, which would hold a copy of the struct.</summary>
  [Test]
  public void BoundMethod_IsRefused() => IsRefused($"{Cell} public static class Snippet {{ public static int F(int n) {{ Func<int> f = new Cell(n).Twice; return f(); }} }}", "the method group Cell.Twice");

  /// <summary>Test design 3: the functions of a public struct are public, those of another are not, and an overload in C# keeps its own name.</summary>
  [Test]
  public void Function_IsPublicWhereItsStructIs() {
    var module = AgreesWithDotNet("public struct A { public int V; public int Get() => V; int Own() => V; public static int Get(A a) => a.V; } struct B { public int V; public int Get() => V; }", "public static int F(int n) => new A { V = n }.Get() + new B { V = 1 }.Get();");
    Assert.That(module.Functions.Select(function => (function.Name, function.IsPublic, function.OverloadOf)),
      Is.EquivalentTo(new[] { ("F", true, (string?)null), ("A_Get", true, null), ("A_Own", false, null), ("A_Get_A", true, null), ("B_Get", false, null) }));
  }

}
