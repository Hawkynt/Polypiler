using System.Linq;
using NUnit.Framework;
using Polypiler.Core.IR;
using static Polypiler.Tests.Frontends.CSharp.CSharpAgreement;

namespace Polypiler.Tests.Frontends.CSharp;

/// <summary>Constructors of structs that compute, initializers and primary constructors of structs (#3953).</summary>
[TestFixture]
public sealed class CSharpStructMakerTests {

  private const string Sum = "public static int F(int n) { var s = new S(n); return s.A * 100 + s.B; }";

  /// <summary>Test design 1 and 3: checks, loops, locals, calls and an early return, in every kind of struct.</summary>
  [TestCase("public struct S { public int A; public int B; public S(int n) { A = n * 2; B = A + 1; } }")]
  [TestCase("public readonly struct S { public readonly int A, B; public S(int n) { if (n < 0) throw new InvalidOperationException(); this.A = n + 1; this.B = this.A * n; } }")]
  [TestCase("public record struct S { public int A { get; } public int B { get; init; } public S(int n) { var t = 0; for (var i = 0; i < n; ++i) t += i; A = t; B = t - n; } }")]
  [TestCase("public struct S { public int A; public int B; public S(int n) { A = 0; B = 7; if (n > 2) return; for (var i = 0; i < 3; i++) A += i * n; B--; } }")]
  [TestCase("public struct S { public int A; public int B; public S(int n) { if (n == 1) return; B = 3; if (n == 2) { A = 4; return; } A = B++ + ++B; } }")]
  [TestCase("public struct S { private readonly int _a; public int B; public int A => _a; public S(int a) { _a = a - 1; B = Twice(_a); } private static int Twice(int v) => v * 2; }")]
  [TestCase("public struct S { public int A; public int B; public S(int A) { this.A = A + 1; B = A; } }")]
  [TestCase("public struct S { public int A; public int B; public S(int n) => (A, B) = (n + 1, n * 2); }")]
  [TestCase("public struct S { public int A; public int B; public S(int n) { A = 5; B = 6; (A, B) = (B, A + n); } }")]
  [TestCase("public struct S { public int A; public int B; public S(int n) => A = n * 3; }")]
  [TestCase("public struct S { public int A; public int B; public S(int n) { A = B = n + 4; } }")]
  [TestCase("public struct S { public int A; public int B; public S(int n) { switch (n) { case 1: A = 1; break; case 2: B = 2; return; default: A = 9; break; } B += A; } }")]
  [TestCase("public struct S { public int A; public int B; public S(int n) { Split(n, out A, out this.B); } private static void Split(int n, out int a, out int b) { a = n >> 1; b = n & 1; } }")]
  [TestCase("public struct S { public int A; public int B; public S(int n) { goto end; end: A = n; } }")]
  [TestCase("public struct S { public int A; public int B; public S(int n) { Func<int, int> f = x => { return x + n; }; Action g = () => { return; }; g(); A = f(1); } }")]
  [TestCase("public struct S { public int A; public int B; public S(int n) { A = n; B = n; while (true) { if (A > 20) return; A += 7; } } }")]
  public void Constructor_Computes(string type) => AgreesWithDotNet(type, Sum);

  /// <summary>Test design 2: the body that never ends without an exception or a return, no field given, one given twice.</summary>
  [TestCase("public struct S { public int A; public int B; public S(int n) { } }")]
  [TestCase("public struct S { public int A; public int B; public S(int n) { A = n; A = n + A; } }")]
  [TestCase("public struct S { public int A; public int B; public S(int n) { throw new InvalidOperationException(); } }")]
  [TestCase("public struct S { public int A; public int B; public S(int n) { A = n; if (n > 1) throw new InvalidOperationException(); else return; } }")]
  public void Constructor_AtItsEnds(string type) => AgreesWithDotNet(type, Sum);

  /// <summary>Test design 1: the struct used while it is made: a method, a property, the whole of it, a struct inside it.</summary>
  [TestCase("public struct S { public int A; public int B; public S(int n) { A = n; B = Total(1) + this.Half; A = 3; } private readonly int Total(int x) => A + B + x; private readonly int Half => A / 2; }")]
  [TestCase("public struct S { public int A; public int B; public S(int n) { A = n; B = Sum(this); } private static int Sum(S s) => s.A * 2 + s.B; }")]
  [TestCase("public struct P { public int X; public int Y; } public struct S { public P Q; public int A => Q.X; public int B => Q.Y; public S(int n) { Q.X = n; this.Q.Y = n + 1; Q.X += Q.Y; } }")]
  [TestCase("public struct S { public int A; public int B; public S(S o, int n) { A = o.A + n; B = o.B; } public S(int n) { A = 1; B = n; this.A = new S(new S { A = 5, B = 6 }, n).A; } }")]
  [TestCase("public struct S { public int A; public int B; public S(int n) { A = n; B = Add(A, A = 4) + A + Add(A, ++A); } private static int Add(int a, int b) => a * 10 + b; }")]
  public void Constructor_UsesTheStruct(string type) => AgreesWithDotNet(type, Sum);

  /// <summary>Test design 3: array fields, optional ones, truth values, enums and floating-point ones.</summary>
  [TestCase("public struct S { private readonly int[] _t; public int A => _t[1]; public int B => _t.Length; public S(int n) { _t = new int[3]; for (var i = 0; i < 3; ++i) _t[i] = i * n; } }")]
  [TestCase("public struct S { private readonly byte[] _t; private int _p; public int A => _p; public int B => _t[0]; public S(byte[] t, int p) { if (p < 0) throw new ArgumentException(); _t = t; _p = p + 1; } public S(int n) : this([3, 4], n) { _p += _t[1]; } }")]
  [TestCase("public enum E : byte { X, Y } public struct S { public E K; public double D; public bool T; public int? O; public int A => K == E.Y ? 1 : 0; public int B => (int)D + (T ? 10 : 0) + (O ?? 50); public S(int n) { if (n > 1) { K = E.Y; D = n / 2.0; T = true; O = n; } } }")]
  public void Constructor_OfOtherFields(string type) => AgreesWithDotNet(type, Sum);

  /// <summary>Test design 3: initializers, in the order they are written and before the body.</summary>
  [TestCase("public struct S { public int A = 1; public int B { get; set; } = 2; public S(int n) { A += n; } }")]
  [TestCase("public struct S { public int A = Snippet.Next(); public int B = Snippet.Next() * 2; public S(int n) { A += Snippet.Next() * n; } }")]
  [TestCase("public struct S { private readonly int[] _t = { 1, 2 }; public int A => _t[0]; public int B => _t.Length; public S(int n) { _t[0] = n; } }")]
  [TestCase("public record struct S(int A) { public int B { get; init; } = A * 2; }")]
  [TestCase("public record struct S(int A) { public readonly int B = Math.Abs(A); }")]
  public void Initializer_RunsFirst(string type) => AgreesWithDotNet(type, "private static int _k; public static int Next() => ++_k; public static int F(int n) { _k = 0; var s = new S(n); var t = new S(n); return s.A * 100 + s.B + t.A + t.B * 7; }");

  /// <summary>Test design 3: <c>this(…)</c> and more, over a constructor that is a value and one that is a function.</summary>
  [TestCase("public struct S { public int A; public int B; public S(int a, int b) { A = a; B = b; } public S(int n) : this(n + 1, n) { A *= 2; } }")]
  [TestCase("public struct S { public int A; public int B; public S(int a, int b) { A = a * 2; B = b; } public S(int n) : this(n, b: 3) { } }")]
  [TestCase("public struct S { public int A; public int B; public S(int a, int b) { A = a * 2; B = b; } public S(int n) : this(n, 3) => B = A; }")]
  [TestCase("public struct S { public int A; public int B; public S(int n) : this() { A = n; } }")]
  [TestCase("public struct S { public int A; public int B; public S(int n) : this((long)n) { } public S(long n) : this((short)n) { } public S(short n) { A = n; B = -n; } }")]
  public void Constructor_CallsAnother(string type) => AgreesWithDotNet(type, Sum);

  /// <summary>Test design 3: a number that passes through a type with fewer digits.</summary>
  [Test]
  public void Constructor_PassesThroughAFloat()
    => AgreesWithDotNet("public struct S { public double D; public S(float d) { D = d; } public S(int a, int b) : this(a) { } }", "public static double F(int n) => new S(n, 0).D;", 16777217, -5);

  /// <summary>Test design 3: the primary constructor, its parameters kept, given to fields, and both.</summary>
  [TestCase("public struct S(int n) { public readonly int A => n + 1; public readonly int B => n * 2; }")]
  [TestCase("public readonly struct S(int n) { public int A { get; } = n; public readonly int B = 4; }")]
  [TestCase("public struct S(int n) { public int A = Math.Abs(n) + 1; public int B => n; }")]
  [TestCase("public struct S(int a, int b) { public int A => a; public int B => Get(b); private static int Get(int a) => a + 1; public S(int n) : this(n, n + 1) { } }")]
  [TestCase("public readonly struct S(int n) { private readonly int n2 = n - 1; public int A => n; public int B { get { var t = n2; return t + n; } } }")]
  [TestCase("public struct S(int n) { public int A; public int B => n * 0; }")]
  public void PrimaryConstructor_OfAStruct(string type) => AgreesWithDotNet(type, Sum);

  /// <summary>Test design 1: the call where structs lie in arrays and fields and where the constructor writes something else.</summary>
  [TestCase("public struct S { public int A; public S(int n) { A = n + Snippet.Next(); } public readonly int Plus(S o) => A * 10 + o.A; }", "private static int _k; public static int Next() => ++_k; public static int F(int n) { _k = 0; S[] all = [new S(n), new(1)]; return all[0].Plus(new S(2)) + all[1].A + Next(); }")]
  [TestCase("public struct S { public int A; public S(int n) { A = n + 1; } } public sealed class C { public S Kept = new S(4); public int Go(int n) { Kept = new(n); return Kept.A; } }", "public static int F(int n) => new C().Go(n) + new C().Kept.A * 10;")]
  [TestCase("public struct S { public int A; public int B; public S(int n) { A = n; if (n > 0) { static void Twice(ref int x) { x *= 2; } var y = n + 1; Twice(ref y); A = y; } } }", "public static int F(int n) { var s = new S(n); return s.A * 10 + s.B; }")]
  [TestCase("public struct S { public int A; public int B; public S(int n) { A = n; B = n * 2; } public S(S other, int k) { B = other.A + k; A = other.B + B; } }", "public static int F(int n) { var s = new S(new S(n), 3); return s.A * 100 + s.B; }")]
  [TestCase("public struct I { public int X; public int Y; } public struct S(int n) { public I In; public int A = n * 2; public readonly int Get() => In.X + In.Y + n + A; }", "public static int F(int n) { var s = new S(n); var before = s.Get(); s.In.X = 7; return before * 100 + s.Get(); }")]
  [TestCase("public struct I { public int X; public I(int x) { X = x * 2; } } public struct S { public I In; public int A; public S(int n) { In = new I(n); In.X += 3; A = In.X + this.In.X; } }", "public static int F(int n) { var s = new S(n); return s.A * 100 + s.In.X; }")]
  public void Creation_StandsAnywhere(string types, string members) => AgreesWithDotNet(types, members);

  /// <summary>The function is named after the struct, takes the parameters of the constructor, and declares each field with its value.</summary>
  [Test]
  public void Maker_HasTheShapeOfTheConstructor() {
    var module = AgreesWithDotNet("public struct S { public int A; private int _b; public readonly int B => _b; public S(int n) { A = n * 2; _b = n + 1; } }", Sum);
    var maker = module.Functions.Single(function => function.Name == "S_Create");
    Assert.Multiple(() => {
      Assert.That(maker.Parameters.Select(parameter => parameter.Name), Is.EqualTo(new[] { "n" }));
      Assert.That(maker.Locals.Select(local => local.Name), Is.EqualTo(new[] { "a", "b" }));
      Assert.That(maker.Body.Statements.Select(statement => statement.GetType()), Is.EqualTo(new[] { typeof(IrDeclare), typeof(IrDeclare), typeof(IrReturn) }));
      Assert.That(maker.IsPublic);
    });
  }

  /// <summary>One that gives each field a parameter or a constant is written into the call.</summary>
  [Test]
  public void PlainConstructor_IsNoFunction()
    => Assert.That(AgreesWithDotNet("public struct S(int n) { public int A => n; public int B = 3; }", Sum).Functions.Select(function => function.Name), Has.None.Contains("Create"));

  /// <summary>Test design 5: what stays refused, by name.</summary>
  [TestCase("public struct S { public int[] Data; public S(int n) { if (n > 0) Data = new int[1]; else Data = new int[2]; } }", "a constructor of a struct that may leave the array field Data without a value")]
  [TestCase("public struct S { public int[] Data; public S(int n) { if (n > 0) throw new ArgumentException(); } }", "a constructor of a struct that may leave the array field Data without a value")]
  [TestCase("public struct S(int n) { public int[] Data; public int N => n; }", "a member of the type i32[] of a struct without a value")]
  [TestCase("public struct S { public int A; public S(int n) { this = default; A = n; } }", "this assigned as a whole")]
  [TestCase("public struct S { public int A; public S(ref int n) { A = n + 1; } }", "a constructor parameter with a modifier")]
  [TestCase("public struct S(params int[] n) { public int A => n[0]; }", "a constructor parameter with a modifier")]
  [TestCase("public struct S(int n) { public int A = n++; public int B => n; }", "a parameter of a primary constructor written in an initializer")]
  [TestCase("public struct S(int n) { public int Next() => ++n; }", "the method Next of a struct, which writes the struct")]
  [TestCase("public struct S { public int A; public S(int n) { A = n; A = Get(A = 2); } private readonly int Get(int x) => A + x; }", "an argument with an assignment in a call on the struct being made")]
  [TestCase("public struct S { public int A; public S(int n) { A = Local(); int Local() => 3; } }", "a local function in a constructor of a struct")]
  [TestCase("[System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Explicit)] public struct S { [System.Runtime.InteropServices.FieldOffset(0)] public int A; [System.Runtime.InteropServices.FieldOffset(0)] public uint B; public S(int n) { A = n; B = 3; A += 1; } }", "a constructor with logic beyond giving each field a parameter or a constant of a struct with a layout")]
  public void OutOfScope_IsRefused(string type, string construct) => IsRefused(type, "public static int F(int n) => n;", construct);

}
