using System.Linq;
using NUnit.Framework;
using static Polypiler.Tests.Frontends.CSharp.CSharpAgreement;

namespace Polypiler.Tests.Frontends.CSharp;

/// <summary>Indexers of classes and structs (#3955) and of interfaces (#4047).</summary>
[TestFixture]
public sealed class CSharpIndexerTests {

  private const string Plane = """
    public sealed class Plane {
      private readonly int[] _data = new int[12];
      public int Reads;
      public int this[int x, int y] { get { ++Reads; return _data[y * 4 + x]; } set => _data[y * 4 + x] = value; }
      public int this[int i] => _data[i];
      public byte this[long i] { get => (byte)_data[i]; private set { _data[(int)i] = value + 1; } }
      public void Put(int n) { this[2L] = (byte)n; this[0, 1] = this[2] + this[2L]; }
    }
    """;

  /// <summary>Test design 1 to 4: reads, writes, compound assignments and steps of an indexer of a class, their value used and not, inside the array and outside.</summary>
  [TestCase("public static int F(int n) { var p = new Plane(); p[1, 2] = 5; p[1, 2] += 3; return p[1, 2] + p[9]; }")]
  [TestCase("public static int F(int n) { var p = new Plane(); p[n, 0] = 7; return p[n]; }")]
  [TestCase("public static int F(int n) { var p = new Plane(); p.Put(n); return p[4] * 100 + p[2L]; }")]
  [TestCase("public static int F(int n) { var p = new Plane(); var x = 0; p[x++, 1] = x; p[x++, 1] += x + 4; p[x, 1]++; --p[x, 1]; return p[4] * 100 + p[5] * 10 + x + p.Reads; }")]
  [TestCase("public static int F(int n) { var p = new Plane(); var a = p[1, 1]++; var b = ++p[1, 1]; var c = p[1, 1]--; return a * 100 + b * 10 + c + p[5] * 1000 + p.Reads; }")]
  [TestCase("public static int F(int n) { var p = new Plane(); int v; v = p[2, 1] = n + 1; p[0, 0] = p[1, 0] = v * 2; return v + p[6] * 10 + p[0] * 100 + p[1] * 1000 + p.Reads; }")]
  [TestCase("private static int _c; private static Plane G(Plane p) { ++_c; return p; } public static int F(int n) { _c = 0; var p = new Plane(); G(p)[1, 1] += 4; G(p)[1, 1]++; return p[1, 1] * 10 + _c; }")]
  [TestCase("public static int F(int n) { var p = new Plane(); if ((p[0, 0] = n) > 1) return p[0]; return p[0] - 50; }")]
  [TestCase("public static int F(int n) { List<Plane> all = [new Plane(), new Plane()]; all[1][3, 0] = n; var i = 1; return all[i--][3] * 10 + all[i][3] + i; }")]
  public void Indexer_OfAClass(string members) => AgreesWithDotNet(Plane, members);

  private const string Kernel = """
    public readonly struct Kernel(double[] weights, int width) {
      public double this[int x, int y] => weights[y * width + x];
      public double this[int i] { get { return weights[i]; } set { weights[i] = value; } }
      public double Middle => this[1] + this[0, 1];
    }
    """;

  /// <summary>Test design 3: an indexer of a struct, in a variable, a field, an array and a result.</summary>
  [TestCase("public static double F(int n) { var k = new Kernel([1, 2, 3, 4], 2); k[2] = n; k[3] += 0.5; return k[0, 1] * 10 + k[1, 1] + k.Middle; }")]
  [TestCase("private static Kernel G() => new([1, 2, 3, 4], 2); public static double F(int n) => G()[n];")]
  [TestCase("private sealed class C { public Kernel K = new([1, 2, 3, 4], 2); } public static double F(int n) { var c = new C(); c.K[1] = n; c.K[1] *= 2; Kernel[] all = [c.K]; return all[0][1] + c.K[1, 0]; }")]
  public void Indexer_OfAStruct(string members) => AgreesWithDotNet(Kernel, members);

  /// <summary>Test design 3: a record, a record struct, a generic class, a base class, a setter alone, three parameters, a string as index, names that are taken.</summary>
  [TestCase("public sealed record R(int A) { public int this[int i] => A * i; }", "public static int F(int n) => new R(n)[3];")]
  [TestCase("public record struct R(int A, int B) { public readonly int this[int i] => i == 0 ? A : i == 1 ? B : throw new IndexOutOfRangeException(); }", "public static int F(int n) => new R(5, 6)[n];")]
  [TestCase("public sealed class Box<T> { private readonly T[] _t = new T[4]; public T this[int i] { get => _t[i]; set => _t[i] = value; } }", "public static int F(int n) { var b = new Box<int>(); b[1] = n; b[2] = b[1] + 1; var c = new Box<long>(); c[0] = 4; return b[2] + (int)c[0]; }")]
  [TestCase("public class A { private readonly int[] _t = [1, 2, 3]; public int this[int i] => _t[i]; } public sealed class B : A { public int this[long i] => (int)i + 5; public int Two() => this[1] * 2 + this[1L]; }", "public static int F(int n) => new B()[n] * 10 + new B().Two();")]
  [TestCase("public sealed class B : A { public int this[long i] => (int)i + 5; public int Two() => this[1] * 2 + this[1L]; } public class A { public int this[string s] => s.Length; public int One() => this[\"abc\"]; }", "public static int F(int n) => new B()[n] * 10 + new B().Two() + new B().One() * 1000;")]
  [TestCase("public sealed class A { public int Sum; public int this[int i, int j, int k] { set => Sum += i * j * k * value; } }", "public static int F(int n) { var a = new A(); a[1, 2, n] = 3; return a.Sum; }")]
  [TestCase("public sealed class A { public int this[string s] => s.Length; }", "public static int F(int n) => new A()[n > 1 ? \"abc\" : \"\"];")]
  [TestCase("public sealed class A { private int GetItem(int i) => i * 2; private int GetItem2() => 1; public int this[int i] => GetItem(i) + GetItem2(); } public struct S { public readonly int GetItem(int i) => i * 3; public readonly int this[int i] => GetItem(i) + 1; }", "public static int F(int n) => new A()[n] * 100 + new S()[n];")]
  [TestCase("public struct S { public int A; public readonly int this[int i] { get => A + i; set { } } public S(int n) { A = n; A = this[4]; } }", "public static int F(int n) { var s = new S(n); s[1] = 3; return s[0]; }")]
  [TestCase("public struct S { public int A; public readonly int this[int i] { get { static void Add(ref int x, int y) { x += y * 2; } var sum = A; Add(ref sum, i); return sum; } } }", "public static int F(int n) => new S { A = 4 }[n];")]
  [TestCase("public sealed class A { private readonly int[,] _t = new int[2, 2]; public int this[int i, int j] { get => _t[i, j]; set => _t[i, j] = value; } }", "private static void Twice(ref int x) => x *= 2; public static int F(int n) { var a = new A(); var t = new int[2, 2]; a[1, 0] = n; t[1, 1] = a[1, 0] + 1; Twice(ref t[1, 1]); a[1, 0] += t[1, 1]; return a[1, 0]; }")]
  public void Indexer_OfOtherTypes(string types, string members) => AgreesWithDotNet(types, members);

  private const string Texts = """
    public interface IText { int this[int index] { get; } }
    public readonly struct ByteText(byte[] data) : IText { public int this[int index] => data[index]; }
    public readonly struct IntText(int[] data) : IText { public int this[int index] => data[index] * 2; }
    public sealed class Counter : IText { private int _reads; public int this[int index] => index * 10 + ++_reads; }
    """;

  /// <summary>Test design 1, 2 and 4 of #4047: an indexer of an interface through a type parameter, inside the array and outside, of structs and of a class, in a generic class.</summary>
  [TestCase("private static int First<T>(T text, int i) where T : struct, IText => text[i]; public static int F(int n) => First(new ByteText([7, 8, 9]), n) * 100 + First(new IntText([1, 2, 3, 4]), n);")]
  [TestCase("private static int Sum<T>(T text, int n) where T : struct, IText { var sum = 0; for (var i = 0; i < n; ++i) sum += text[i] * text[n - 1 - i]; return sum; } public static int F(int n) => Sum(new ByteText([7, 8, 9]), n);")]
  [TestCase("private static int Twice<T>(T text, int i) where T : class, IText => text[i] + text[i]; public static int F(int n) => Twice(new Counter(), n);")]
  [TestCase("private static int Sum<T>(T text, int i) where T : IText => text[i++] + text[i]; public static int F(int n) => Sum(new ByteText([7, 8, 9]), n) + Sum(new Counter(), n);")]
  [TestCase("private sealed class Reader<T>(T text) where T : struct, IText { private readonly T _text = text; private int _at; public int Next() => _text[_at++]; } public static int F(int n) { var r = new Reader<ByteText>(new ByteText([7, 8, 9])); var x = 0; for (var i = 0; i < n; ++i) x = x * 10 + r.Next(); return x; }")]
  [TestCase("private interface I { int V { get; } int this[int i] { get; } } private sealed class A(int v) : I { public int V => v; public int this[int i] => v * i; } private static int G<T>(T t) where T : class, I => t is { V: 2 } ? t[5] : t[1]; public static int F(int n) => G(new A(n));")]
  public void Indexer_OfAnInterface_ThroughATypeParameter(string members) => AgreesWithDotNet(Texts, members);

  /// <summary>Test design 3 and 4 of #4047: the same through a reference of the interface, with a setter, two keys, a second indexer, a base interface, a name that is taken, and null.</summary>
  [TestCase("public interface I { int this[int i] { get; set; } } public sealed class A : I { private readonly int[] _t = new int[4]; public int this[int i] { get => _t[i]; set => _t[i] = value; } } public sealed class B : I { public int Sum; public int this[int i] { get => Sum + i; set => Sum += value; } }",
    "private static int Use(I t, int n) { t[n] = 5; t[n] += 3; t[n]++; return t[n]; } public static int F(int n) => Use(new B(), n) * 100 + Use(new A(), n);")]
  [TestCase("public interface I { int this[int x, int y] { get; } int this[string s] { get; } } public sealed class A : I { public int this[byte b] => 9; public int this[int x, int y] => x * 10 + y; public int this[string s] => s.Length; }",
    "public static int F(int n) { I t = new A(); return t[n, 3] * 100 + t[\"abcd\"] * 10 + new A()[(byte)1]; }")]
  [TestCase("public interface I { int this[int i] { get; } } public interface J : I { int this[long i] { get; set; } } public sealed class A : J { private long _v; public int this[int i] => i + (int)_v; public int this[long i] { get => (int)i * 2; set => _v = value + i; } }",
    "private static int Use(J t, int n) { t[2L] = n; return t[n] * 100 + t[3L]; } public static int F(int n) => Use(new A(), n);")]
  [TestCase("public interface I { int GetItem(int i); int this[int i] { get; } } public sealed class A : I { public int GetItem(int i) => i * 3; public int this[int i] => i + 1; }",
    "public static int F(int n) { I t = new A(); return t[n] * 100 + t.GetItem(n); }")]
  [TestCase("public interface I { int this[int i] { get; } } public interface J { int this[int i] { get; } } public class A : I, J { public int this[int i] => i + 1; } public sealed class B : A { public int this[long i] => 50 + base[(int)i]; }",
    "public static int F(int n) { var b = new B(); I t = b; J u = b; return t[n] * 100 + u[n + 1] + b[2L]; }")]
  [TestCase("public interface I { int this[int i] { get; } } public sealed class A : I { public int this[int i] { get => i * 2; set { } } }",
    "public static int F(int n) { I t = n > 1 ? new A() : null; return t[n]; }")]
  [TestCase("public interface I { int this[string s] { get; } } public sealed class A : I { public int this[string s] => s is null ? -1 : s.Length; }",
    "public static int F(int n) { I t = new A(); return t[n > 1 ? \"abc\" : null]; }")]
  public void Indexer_OfAnInterface_ThroughAReference(string types, string members) => AgreesWithDotNet(types, members);

  /// <summary>The accessors are methods of the class.</summary>
  [Test]
  public void Accessors_AreMethods() {
    var module = AgreesWithDotNet("public sealed class A { private readonly int[] _t = new int[3]; public int this[int i] { get => _t[i]; private set => _t[i] = value; } public void Set() => this[1] = 2; }", "public static int F(int n) { var a = new A(); a.Set(); return a[1]; }");
    var methods = module.Types.OfType<Core.IR.IrClassType>().Single().Methods;
    Assert.That(methods.Select(method => $"{method.Visibility} {method.Name}"), Is.EquivalentTo(new[] { "Public Set", "Public GetItem", "Private SetItem" }));
  }

  /// <summary>Test design 5: what stays refused, by name.</summary>
  [TestCase("public sealed class A { private int[] _t = [1]; public ref int this[int i] => ref _t[i]; }", "", "an indexer that returns by reference")]
  [TestCase("public interface I { int this[int i] => i; }", "", "a default interface method")]
  [TestCase("public interface I { int this[int i] { get { return i; } } }", "", "a default interface method")]
  [TestCase("public interface I { int this[int i] { get => i; } }", "", "a default interface method")]
  [TestCase("public interface I { int this[int i] { get; } event Action E; }", "", "an event")]
  [TestCase("public interface I { ref int this[int i] { get; } }", "", "an indexer that returns by reference")]
  [TestCase("public interface I { int this[int i] { get; } } public interface J : I { new int this[int i] { get; } }", "", "a new interface member")]
  [TestCase("public interface I { int this[int i] { get; } } public class A { public int this[int i] => i; } public sealed class B : A, I { }", "", "an indexer of a base class that implements one of I")]
  [TestCase("public interface I { int this[int i] { get; } } public sealed class A : I { public int GetItem() => 1; public int this[int i] => i; }", "", "an indexer of an interface whose accessor is GetItem there and GetItem2 in the class")]
  [TestCase("public interface I { int this[int i] { get; } } public interface J { int GetItem(); int this[int i] { get; } } public sealed class A : I, J { public int GetItem() => 1; public int this[int i] => i; }", "", "an indexer of an interface whose accessor is GetItem there and GetItem2 in the class")]
  [TestCase("public interface I { int this[int i] { get; } } public interface J { int this[string s] { get; } int this[int i] { get; } } public sealed class A : I, J { public int this[int i] => i; public int this[string s] => 1; }", "", "an indexer of an interface whose accessor is GetItem2 there and GetItem in the class")]
  [TestCase("public interface I { int this[int i] { get; } } public readonly struct S : I { public int this[int i] => i; }", "private static int G() { I i = new S(); return i[1]; }", "a struct converted to the interface I")]
  [TestCase("public interface I { int this[int i] { get; } } public sealed class A : I { int I.this[int i] => i; }", "", "an explicit implementation of an indexer")]
  [TestCase("public class A { public virtual int this[int i] => i; }", "", "the modifier virtual on an indexer")]
  [TestCase("public sealed class A { public int this[params int[] i] => i.Length; }", "", "an indexer parameter with a modifier or a default value")]
  [TestCase("public sealed class A { public int this[int i, int j = 2] => i + j; }", "", "an indexer parameter with a modifier or a default value")]
  [TestCase("public sealed class A { public int this[int i] { get => i; init { } } }", "", "an init accessor of an indexer")]
  [TestCase("public sealed class A { [Obsolete] public int this[int i] => i; }", "", "the attribute [Obsolete] on an indexer")]
  [TestCase("public sealed class A { public int Length => 3; public int this[int i] => i; }", "private static int G(A a) => a[^1];", "an index from the end or a range of an indexer")]
  [TestCase("public sealed class A { public int this[int i, int j] => i - j; }", "private static int G(A a) => a[j: 1, i: 2];", "a named index")]
  [TestCase("public struct S { public int A; public int this[int i] { get => A; set => A = value; } }", "", "the indexer of a struct, which writes the struct")]
  [TestCase("public ref struct S { public int this[int i] => i; }", "", "an indexer of a ref struct")]
  [TestCase("public partial class A { public int this[int i] => i; public event Action E; }", "private static int G(A a) => a[1];", "an event")]
  [TestCase("public sealed class A { public int this[int i] { get => i; set { } } }", "private static bool G(A a, int n) => n > 1 && a[1]++ > 2;", "a step of an indexer whose value is used")]
  public void OutOfScope_IsRefused(string types, string member, string construct) => IsRefused(types, $"{member} public static int F(int n) => n;", construct);

}
