using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.CSharp;

/// <summary>
/// Static constructors of C# classes (#3737): the initializer of the module, which may touch only the static
/// fields of its own class. Held against the C# compiler's build of the same source.
/// </summary>
[TestFixture]
public sealed class CSharpStaticConstructorTests {

  private static string Module(string members) => $"public static class Snippet {{ {members} }}";

  /// <summary>A class <c>C</c> around members, whose <c>Get</c> the function <c>F</c> of the module calls.</summary>
  private static string Held(string members, string kind = "sealed class") => $"internal {kind} C {{ {members} }} " + Module("public static int F(int i) => C.Get(i);");

  private static IrModule AgreesWithDotNet(string types) {
    var source = "using System; using System.Collections.Generic; using System.Linq; " + types;
    var module = PrototypeFixture.Import("Snippet.cs", source);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var built = GeneratedCSharp.CompileSource(source);
    foreach (var value in new[] { 0, 1, 2, 3 }) {
      var call = new PrototypeCall("F", [value]);
      Assert.That(PrototypeFixture.InterpretedOutcome(module, call), Is.EqualTo(built.Outcome(call)), call.ToString());
    }

    return module;
  }

  /// <summary>Test design 1: the tables of GF(2^8) and what the constructor computes with.</summary>
  private const string Field = "private static readonly byte[] Exp = new byte[510]; private static readonly int[] Log = new int[256]; ";
  private const string Fills = "{ var x = 1; for (var i = 0; i < 255; ++i) { Exp[i] = (byte)x; Exp[i + 255] = (byte)x; Log[x] = i; x <<= 1; if ((x & 0x100) != 0) x ^= 0x11D; } }";

  [Test]
  public void OfAStaticClass_FillsItsTables() {
    var module = AgreesWithDotNet(Module(Field + "static Snippet() " + Fills + " public static int F(int i) => Exp[Log[i + 5] + Log[i * 9 + 77]];"));
    Assert.That(module.Initializer, Is.EqualTo("initialize"));
    Assert.That(module.Functions.Single(function => function.Name == "initialize").IsPublic, Is.False);
  }

  [TestCase("sealed class")]
  [TestCase("class")]
  [TestCase("static class")]
  [TestCase("sealed record")]
  public void OfAnotherClass_FillsItsTables(string kind) {
    var module = AgreesWithDotNet(Held(Field + "static C() " + Fills + " internal static int Get(int i) => Exp[Log[i + 5] + 254];", kind));
    Assert.That(module.Initializer, Is.EqualTo("C_initialize"));
  }

  /// <summary>Test design 2 and 3: what a constructor gives, and how.</summary>
  [TestCase("private static int _n; static Snippet() => _n = 5; public static int F(int i) => _n * i;")]
  [TestCase("private static readonly int N; static Snippet() { N = 5; } public static int F(int i) => N * i;")]
  [TestCase("private static readonly int N = 3; static Snippet() { N = N * 2; } public static int F(int i) => N * i;")]
  [TestCase("private static readonly int N = 3; static Snippet() { N++; ++N; } public static int F(int i) => N * i;")]
  [TestCase("private static readonly int N = 3, M = 4; static Snippet() { (N, M) = (M, N); } public static int F(int i) => N * i + M;")]
  [TestCase("private static readonly int N = 3; static Snippet() { Set(ref N); } private static void Set(ref int n) => n = 8; public static int F(int i) => N * i;")]
  [TestCase("private static readonly Func<int, int>[] T = Keep(A, B); private static int _n = 2; static Snippet() { _n = 5; } private static Func<int, int>[] Keep(Func<int, int> a, Func<int, int> b) => new[] { a, b }; private static int A(int i) => i + _n; private static int B(int i) => i * _n; public static int F(int i) => T[i & 1](i);")]
  [TestCase("private static readonly string S = \"ab\"; static Snippet() { S = S + \"cd\"; } public static int F(int i) => S[i];")]
  [TestCase("private static readonly List<int> L = new List<int>(); static Snippet() { for (var i = 0; i < 9; ++i) L.Add(i * i); } public static int F(int i) => L[i];")]
  [TestCase("private static readonly List<int> L; static Snippet() { L = new List<int>(); L.Add(4); L.Add(5); } public static int F(int i) => L.Count + L[1] * i;")]
  [TestCase("private static readonly int[] T = { 1, 2, 3, 4 }; static Snippet() { T[2] = 9; } public static int F(int i) => T[i];")]
  [TestCase("private static readonly int[] T = new int[4]; static Snippet() => Fill(3); private static void Fill(int by) { for (var i = 0; i < T.Length; ++i) T[i] = by * i; } public static int F(int i) => T[i];")]
  [TestCase("private static int _n = 7; static Snippet() { } public static int F(int i) => _n + i;")]
  [TestCase("static Snippet() { } public static int F(int i) => i;")]
  [TestCase("private static readonly int[] T = new int[4]; static Snippet() { int Twice(int n) => n * 2; Func<int, int> by = n => n + 1; for (var i = 0; i < 4; ++i) T[i] = Twice(by(i)); } public static int F(int i) => T[i];")]
  [TestCase("private static readonly byte[] T = new byte[8]; static Snippet() { Span<byte> s = T; s.Slice(2).Fill(7); T.AsSpan(1)[0] = 3; } public static int F(int i) => T[i];")]
  [TestCase("private static readonly int[] T = new int[4]; static Snippet() { try { T[1] = 2; T[4] = 1; } catch (IndexOutOfRangeException) { T[2] = 5; } } public static int F(int i) => T[i];")]
  public void OfTheModule_AgreesWithDotNet(string members) => AgreesWithDotNet(Module(members));

  /// <summary>Test design 2: an array or a string the constructor gives first, by its first statement, a later one and the last.</summary>
  [TestCase("private static readonly int[] T; static Snippet() { T = new int[4]; for (var i = 0; i < 4; ++i) T[i] = i * 3; } public static int F(int i) => T[i];")]
  [TestCase("private static readonly int[] T, U; static Snippet() { T = new int[4]; for (var i = 0; i < 4; ++i) T[i] = i * 3; U = new int[4]; for (var i = 0; i < 4; ++i) U[i] = T[3 - i]; } public static int F(int i) => T[i] * U[i] + U[0];")]
  [TestCase("private static int _n; private static readonly int[] T; static Snippet() { _n = 4; Snippet.T = [4, 3, 2, 1]; } public static int F(int i) => T[i] * _n;")]
  [TestCase("private static readonly int[] T; static Snippet() => T = Build(5); private static int[] Build(int by) { var t = new int[4]; for (var i = 0; i < 4; ++i) t[i] = i * by; return t; } public static int F(int i) => T[i];")]
  [TestCase("private static int _n; private static readonly int[] T; static Snippet() { _n = Twice(2); T = new int[4]; T[1] = _n; } private static int Twice(int n) => n * 2; public static int F(int i) => T[i];")]
  [TestCase("private static int _n = 2; private static readonly int[] T; static Snippet() { _n = 3; T = Make(Twice); } private static int Twice(int i) => i * 2; private static int[] Make(Func<int, int> f) { var t = new int[4]; for (var i = 0; i < 4; ++i) t[i] = f(i); return t; } public static int F(int i) => T[i] * _n;")]
  [TestCase("private static readonly string S; static Snippet() { S = \"abcd\"; } public static int F(int i) => S[i];")]
  [TestCase("private static string S; static Snippet() { S = \"abcd\"; S = S + \"e\"; } public static int F(int i) => S[i + 1];")]
  public void ArrayWithoutInitializer_TakesTheValueTheConstructorGives(string members) {
    var module = AgreesWithDotNet(Module(members));
    Assert.That(module.Globals.Where(global => global.Type.IsArray || global.Type.IsString).Select(global => global.Initializer), Is.All.Not.Null);
  }

  /// <summary>Test design 2: several classes with one each, and what they call.</summary>
  [Test]
  public void OfSeveralClasses_AreCalledByOneInitializer() {
    var module = AgreesWithDotNet("""
      internal static class A { internal static readonly int[] T = new int[4]; static A() { for (var i = 0; i < 4; ++i) T[i] = Pure(i); } internal static int Pure(int i) => i * i; }
      internal sealed class B { private static readonly int[] U; private readonly int _by; static B() { U = new int[4]; Fill(new B(3)); } private B(int by) { this._by = by; } private static void Fill(B b) { for (var i = 0; i < 4; ++i) U[i] = b._by + A.Pure(i); } internal static int At(int i) => U[i]; }
      public static class Snippet { private static int _n; static Snippet() { _n = 100; } public static int F(int i) => A.T[i] + B.At(i) * 10 + _n; }
      """);
    Assert.That(module.Initializer, Is.EqualTo("initialize"));
    Assert.That(module.Functions.Single(function => function.Name == "initialize").Body.Statements, Has.Count.EqualTo(3));
  }

  /// <summary>Test design 3: the members a constructor uses may be private to their class.</summary>
  [Test]
  public void OfAClass_UsesPrivateMembersOfAnObject()
    => AgreesWithDotNet(Held("private static C _one; private int _n; private int Twice => this._n * 2; private int Add(int n) => this._n + n; static C() { _one = new C(); _one._n = 4; _one._n += _one.Twice + _one.Add(1); } internal static int Get(int i) => _one._n * i;"));

  /// <summary>Test design 3: a virtual method the constructor calls, which only the classes of its hierarchy see.</summary>
  [Test]
  public void OfAClass_CallsAVirtualMethod()
    => AgreesWithDotNet("internal class C { private static readonly int N; static C() { C one = new D(); N = one.M(); } protected internal virtual int M() => 1; internal static int Get(int i) => N * i; } internal sealed class D : C { protected internal override int M() => 7; } " + Module("public static int F(int i) => C.Get(i);"));

  [Test]
  public void OfAClass_CallsAProtectedVirtualMethod()
    => AgreesWithDotNet("internal class C { private static readonly int N; static C() { N = new C().M(); } protected virtual int M() => 7; internal static int Get(int i) => N * i; } " + Module("public static int F(int i) => C.Get(i);"));

  /// <summary>Test design 3: the field in one file, the constructor in another.</summary>
  [TestCase("static partial class")]
  [TestCase("sealed partial class")]
  public void OfAClassInTwoFiles(string kind) {
    const string Main = "public static class Snippet { public static int F(int i) => C.Get(i); }";
    var result = CSharpFrontend.Import([
      new("Main.cs", Main), new("A.cs", $"internal {kind} C {{ private static readonly int[] T; internal static int Get(int i) => T[i]; }}"),
      new("B.cs", $"internal {kind} C {{ static C() {{ T = new int[4]; T[1] = 6; }} }}")
    ]);
    Assert.That(result.Diagnostics, Is.Empty, string.Join("; ", result.Diagnostics));
    Assert.That(IrVerifier.Verify(result.Module!), Is.Empty);
    Assert.That(IrInterpreter.Instantiate(result.Module!).Call("F", 1), Is.EqualTo(6));
  }

  /// <summary>Test design 4: what would show when the constructor runs, and what no initializer of a global is.</summary>
  [TestCase("internal static class A { internal static int N; } public static class Snippet { static Snippet() { A.N = 4; } public static int F(int i) => A.N; }", "a static constructor that reads or writes the static field A_N of another class")]
  [TestCase("internal static class A { internal static int N = 2; internal static int Next() => ++N; } public static class Snippet { private static int _n; static Snippet() { _n = A.Next(); } public static int F(int i) => _n; }", "a static constructor that reads or writes the static field A_N of another class")]
  [TestCase("internal class A { internal static int N; internal virtual int M() => 1; } internal sealed class B : A { internal override int M() => ++N; } public static class Snippet { private static int _n; static Snippet() { A a = new B(); _n = a.M(); } public static int F(int i) => _n; }", "a static constructor that reads or writes the static field A.N of another class")]
  [TestCase("internal interface I { int M(); } internal sealed class B : I { private static int _k; public int M() => ++_k; } public static class Snippet { private static int _n; static Snippet() { I a = new B(); _n = a.M(); } public static int F(int i) => _n; }", "a static constructor that reads or writes the static field B._k of another class")]
  [TestCase("internal static class A { internal static int N; internal static int Next() => ++N; } public static class Snippet { private static int _n; static Snippet() { Func<int> f = A.Next; _n = f(); } public static int F(int i) => _n; }", "a static constructor that reads or writes the static field A_N of another class")]
  [TestCase("internal sealed class A { private static int _k; internal int M() => ++_k; } public static class Snippet { private static int _n; static Snippet() { Func<int> f = new A().M; _n = f(); } public static int F(int i) => _n; }", "a static constructor that reads or writes the static field A._k of another class")]
  [TestCase("internal static class A { internal static readonly int[][] R = { B.T }; } internal static class B { internal static readonly int[] T; static B() { T = new int[4]; } } public static class Snippet { public static int F(int i) => A.R[0][i]; }", "an initializer that reads the field T, which is not initialised before it")]
  [TestCase("public static class Snippet { private static readonly int[] T; private static object _o; static Snippet() { T = new int[4]; T[1] = 1; } public static int F(int i) => T[i]; }", "object")]
  [TestCase("public static class Snippet { private static readonly int[] T; static Snippet() { T = Make(F); } private static int[] Make(Func<int, int> f) => new int[f(2)]; public static int F(int i) => T[i]; }", "an initializer of T that needs a function of its own and reads or writes a static field")]
  [TestCase("public static class Snippet { private static int _n = 2; private static readonly int[] T; static Snippet() { T = Make(new B(3).M); } private sealed class B { private readonly int _k; internal B(int k) { this._k = k; } internal int M(int i) => i + _n + this._k; } private static int[] Make(Func<int, int> f) => Outer(f); private static int[] Outer(Func<int, int> f) => new int[f(2)]; public static int F(int i) => T[i]; }", "an initializer of T that needs a function of its own and reads or writes a static field")]
  [TestCase("public static class Snippet { private static readonly int N = 3; static Snippet() { ref int n = ref N; n = 8; } public static int F(int i) => N * i; }", "a ref expression")]
  [TestCase("internal static class A { internal static int N = 2; static A() { N = 5; } } public static class Snippet { private static int _n = A.N; public static int F(int i) => _n; }", "an initializer that reads the static field A_N of a class with a static constructor")]
  [TestCase("public static class Snippet { private static int _n; static Snippet() { if (_n == 0) throw new InvalidOperationException(); } public static int F(int i) => _n; }", "a static constructor that throws")]
  [TestCase("public static class Snippet { private static int _n; static Snippet() => _n = _n == 0 ? 4 : throw new InvalidOperationException(); public static int F(int i) => _n; }", "a static constructor that throws")]
  [TestCase("public static class Snippet { private static readonly int[] T; private static int _n; static Snippet() { _n = Read(); T = new int[4]; } private static int Read() => T == null ? 1 : 2; public static int F(int i) => T[i] + _n; }", "the array or string field T, used before the static constructor gives it a value")]
  [TestCase("public static class Snippet { private static readonly string S; private static int _n; static Snippet() { if (S != \"b\") _n = 1; S = \"a\"; } public static int F(int i) => S.Length + _n; }", "the array or string field S, used before the static constructor gives it a value")]
  [TestCase("public static class Snippet { private static int _n = 3; private static readonly int[] T; static Snippet() { _n = 4; T = new int[_n]; } public static int F(int i) => T.Length; }", "a value of the field T that reads a static field")]
  [TestCase("public static class Snippet { private static int _n = 3; private static readonly int[] T; static Snippet() { _n = 4; T = Make(); } private static int[] Make() => new int[_n]; public static int F(int i) => T.Length; }", "an initializer that calls Make, which reads or writes a static field")]
  [TestCase("public static class Snippet { private static readonly int[] T; static Snippet() { var n = 4; T = new int[n]; } public static int F(int i) => T.Length; }", "an array field without an initializer, T")]
  [TestCase("public static class Snippet { private static int _n; private static readonly int[] T; static Snippet() { if (_n == 0) return; T = new int[4]; } public static int F(int i) => T == null ? 1 : 0; }", "an array field without an initializer, T")]
  [TestCase("public static class Snippet { private static int _n; private static readonly int[] T; static Snippet() { if (_n == 0) T = new int[4]; } public static int F(int i) => T.Length; }", "an array field without an initializer, T")]
  [TestCase("public static class Snippet { private static readonly int[] T, U; static Snippet() { T = U = new int[4]; } public static int F(int i) => T.Length; }", "an array field without an initializer, T")]
  [TestCase("public static class Snippet { private static readonly int[] T, U; static Snippet() { (T, U) = (new int[4], new int[4]); } public static int F(int i) => T.Length; }", "an array field without an initializer, T")]
  [TestCase("public static class Snippet { private static readonly int[] T; static Snippet() { T = new int[4]; T = new int[5]; } public static int F(int i) => T.Length; }", "an assignment to the array field T")]
  [TestCase("public static class Snippet { private static readonly int[] T = { 1, 2 }; static Snippet() { T = new int[5]; } public static int F(int i) => T.Length; }", "an assignment to the array field T")]
  [TestCase("internal struct S { internal int X; static S() { } } public static class Snippet { public static int F(int i) => new S().X; }", "a static constructor")]
  [TestCase("internal sealed class G<T> { internal int X; static G() { } } public static class Snippet { public static int F(int i) => new G<int>().X; }", "a static constructor of a generic class")]
  public void WhatWouldShow_IsRefusedByName(string types, string what) {
    var result = CSharpFrontend.Import("Snippet.cs", "using System; " + types);
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.ToString()), Has.Some.Contains($"'{what}'"));
  }

  /// <summary>An initializer of a field sees every field after it unset, whichever method a virtual call, an interface or a library call runs.</summary>
  [TestCase("internal class B { internal virtual int M() => 1; } internal sealed class C : B { internal override int M() => Snippet.N; } public static class Snippet { private static readonly int X = Make(new C()); internal static int N = 4; private static int Make(B b) => b.M(); public static int F(int i) => X + (N++); }")]
  [TestCase("internal class B { internal virtual int M() => 1; } internal class C : B { internal override int M() => 2; } internal sealed class D : C { internal override int M() => Snippet.N; } public static class Snippet { private static readonly int X = Make(new D()); internal static int N = 4; private static int Make(C b) => b.M(); public static int F(int i) => X + (N++); }")]
  [TestCase("internal interface I { int M(); } internal sealed class C : I { public int M() => Snippet.N; } public static class Snippet { private static readonly int X = Make(new C()); internal static int N = 4; private static int Make(I b) => b.M(); public static int F(int i) => X + (N++); }")]
  [TestCase("internal interface I { int M(); } internal sealed class C : I { int I.M() => Snippet.N; } public static class Snippet { private static readonly int X = Make(new C()); internal static int N = 4; private static int Make(I b) => b.M(); public static int F(int i) => X + (N++); }")]
  [TestCase("internal interface I { int M(); } internal class A { internal virtual int M() => 1; public virtual int K() => 1; } internal interface J { int K(); } internal class B : A, J { } internal sealed class C : B { public override int K() => Snippet.N; } public static class Snippet { private static readonly int X = Make(new C()); internal static int N = 4; private static int Make(J b) => b.K(); public static int F(int i) => X + (N++); }")]
  [TestCase("internal interface I { int M { get; } } internal sealed class C : I { public int M => Snippet.N; } public static class Snippet { private static readonly int X = Make(new C()); internal static int N = 4; private static int Make(I b) => b.M; public static int F(int i) => X + (N++); }")]
  [TestCase("internal sealed class C : IDisposable { public void Dispose() => Snippet.N = 9; } public static class Snippet { private static readonly int X = Make(); internal static int N = 4; private static int Make() { using (new C()) return 3; } public static int F(int i) => X + (N++); }")]
  [TestCase("public static class Snippet { private static readonly int X = Make(); private static int _n = 2; private static int By(int a) => a + _n; private static int Make() => new int[] { 1, 3 }.Select(By).Sum(); public static int F(int i) => X + (_n++); }")]
  [TestCase("internal class B { internal virtual int M() => 1; } internal sealed class C : B { internal override int M() => Snippet.N; } public static class Snippet { private static readonly int X = Make(new C()); internal static int N = 4; private static int Make(B b) { Func<int> f = b.M; return f(); } public static int F(int i) => X + (N++); }")]
  public void AnInitializerThatMayReachALaterField_IsRefusedByName(string types) {
    var result = CSharpFrontend.Import("Snippet.cs", "using System; using System.Linq; " + types);
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.ToString()), Has.Some.Contains("initializer").And.Some.Contains("reads or writes a static field"));
  }

  /// <summary>Methods that touch a static field and that the initializer cannot run: of another slot, of a base class, or not called.</summary>
  [TestCase("internal class B { internal virtual int M() => 1; } internal sealed class C : B { internal override int M() => 2; } public static class Snippet { private static readonly int X = Make(new C()); internal static int N = 4; private static int Make(B b) => b.M(); public static int F(int i) { N = i; return X + N; } }")]
  [TestCase("internal class B { internal virtual int M() => 1; } internal sealed class C : B { internal override int M() => 2; } internal class O { internal virtual int M() => ++Snippet.N; } public static class Snippet { private static readonly int X = Make(new C()); internal static int N = 4; private static int Make(B b) => b.M(); public static int F(int i) { N = i; return X + new O().M(); } }")]
  [TestCase("internal class B { internal virtual int M() => ++Snippet.N; } internal class C : B { internal override int M() => 2; internal int K() => this.M(); } public static class Snippet { private static readonly int X = new C().K(); internal static int N = 4; public static int F(int i) { N = i; return X + new B().M(); } }")]
  [TestCase("internal class B { internal virtual int M() => 1; } internal sealed class C : B { internal override int M() => ++Snippet.N; internal int K() => base.M(); } public static class Snippet { private static readonly int X = new C().K(); internal static int N = 4; public static int F(int i) { N = i; return X + new C().M(); } }")]
  [TestCase("internal interface I { int M(); } internal sealed class C : I { public int M() => 3; } internal interface J { int M(); } internal sealed class D : J { public int M() => ++Snippet.N; } public static class Snippet { private static readonly int X = Make(new C()); internal static int N = 4; private static int Make(I b) => b.M(); private static int Late(J j) => j.M(); public static int F(int i) { N = i; return X + Late(new D()); } }")]
  [TestCase("public static class Snippet { private static readonly int X = Make(); private static int _n = 2; private static int By(int a) => a + 1; private static int Make() => new int[] { 1, 3 }.Select(By).Sum(); public static int F(int i) { _n = i; return X + _n; } }")]
  [TestCase("internal class B { internal virtual int M() => 1; } internal static class A { internal static int N; } internal class O { internal virtual int M() => A.N; } public static class Snippet { private static int _n; static Snippet() { _n = new B().M(); } public static int F(int i) { A.N = i; return _n + new O().M(); } }")]
  [TestCase("internal class B { internal virtual int M() => 1; } internal class C : B { internal override int M() => Snippet.N; internal int K() { Func<int> f = this.L; return f(); } private int L() => 3; } public static class Snippet { private static readonly int X = new C().K(); internal static int N = 4; public static int F(int i) { N = i; return X + new C().M(); } }")]
  public void AnInitializerThatCannotReachALaterField_AgreesWithDotNet(string types) => AgreesWithDotNet(types);

  /// <summary>Test design 4: a property that the constructor gives a value is no constant.</summary>
  [TestCase("private static int P { get; } = 3; static Snippet() { P = 4; } public static int F(int i) => P;")]
  [TestCase("private static int P { get; } static Snippet() { P = 4; } public static int F(int i) => P;")]
  [TestCase("private static readonly (int A, int B)[] T = { (1, 2), (3, 4) }; static Snippet() { T = new[] { (5, 6) }; } public static int F(int i) => T[0].A;")]
  [TestCase("private static readonly int[,] T = { { 1, 2 }, { 3, 4 } }; static Snippet() { T = new[,] { { 5 } }; } public static int F(int i) => T[0, 0];")]
  public void AConstantTheConstructorReplaces_IsRefused(string members)
    => Assert.That(CSharpFrontend.Import("Snippet.cs", Module(members)).Diagnostics.Select(diagnostic => diagnostic.ToString()), Has.Some.Contains("PLY1002"));

  /// <summary>The class the C# backend writes runs it when it is first used, whichever class that is.</summary>
  [Test]
  public void WrittenBack_RunsBeforeTheFirstUseOfEachClass() {
    var module = PrototypeFixture.Import("Snippet.cs", Held("private static readonly int[] T; static C() { T = new int[4]; T[2] = 8; } internal static int Get(int i) => T[i];"));
    var text = LegalizedCSharp.Emit(module)[0].Content;
    Assert.That(GeneratedCSharp.Compile(text, false).Method("F").Invoke(null, [2]), Is.EqualTo(8), text);
  }

}
