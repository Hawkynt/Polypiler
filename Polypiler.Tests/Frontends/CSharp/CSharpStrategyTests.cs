using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.CSharp;

/// <summary>
/// Structs that implement an interface of the file and the static abstract members of interfaces, reached
/// through type parameters (#3479), held against the C# compiler's build of the same source.
/// </summary>
[TestFixture]
public sealed class CSharpStrategyTests {

  private const string Orders = """
    public interface IOrder {
      static abstract int Name { get; }
      static abstract uint Peek(ulong buffer, int filled, int count);
      static abstract (int Bit, int Left) Take(int buffer);
    }
    public readonly struct Lsb : IOrder {
      public static int Name => 1;
      public static uint Peek(ulong buffer, int filled, int count) => (uint)(buffer & ((1UL << count) - 1));
      public static (int Bit, int Left) Take(int buffer) => (buffer & 1, buffer >> 1);
    }
    public readonly struct Msb : IOrder {
      public static int Name => 2;
      public static uint Peek(ulong buffer, int filled, int count) => (uint)(buffer >> (filled - count)) & (uint)((1UL << count) - 1);
      public static (int Bit, int Left) Take(int buffer) => ((buffer >> 7) & 1, (buffer << 1) & 0xFF);
    }
    """;

  private const string Reader = """
    public sealed class Reader<TOrder> where TOrder : struct, IOrder {
      private readonly byte[] _data;
      private int _at;
      private int _buffer;
      private int _left;
      public Reader(byte[] data) { this._data = data; }
      public int Order => TOrder.Name;
      public int Bit() {
        if (this._left == 0) {
          this._buffer = this._data[this._at++];
          this._left = 8;
        }
        var (bit, left) = TOrder.Take(this._buffer);
        this._buffer = left;
        --this._left;
        return bit;
      }
      public int Bits(int count) {
        var value = 0;
        for (var i = 0; i < count; ++i)
          value = value << 1 | this.Bit();
        return value;
      }
    }
    """;

  private const string Text = "public interface IText { int At(int index); int Length { get; } } public readonly struct Bytes : IText { private readonly byte[] _data; public Bytes(byte[] data) { _data = data; } public int At(int index) => _data[index]; public int Length => _data.Length; } public readonly struct Words : IText { public readonly int From; public Words(int from) { From = from; } public int At(int index) => From * index; public int Length => 4; }";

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

  private static void IsRefused(string declarations, string members, string construct) {
    var import = CSharpFrontend.Import("Snippet.cs", $"using System; using System.Collections.Generic; {declarations} public static class Snippet {{ {members} }}");
    Assert.Multiple(() => {
      Assert.That(import.Module, Is.Null);
      Assert.That(import.Diagnostics.Select(diagnostic => $"{diagnostic.Code} {diagnostic.Message}"), Has.Some.EqualTo($"PLY1002 '{construct}' is not supported yet"));
    });
  }

  /// <summary>Test design 1: a reader of bits over both orders, as a class and as a method, dispatches nothing.</summary>
  [TestCase("public static int F(int n) { var a = new Reader<Lsb>([0b1011_0010, 0x5A]); var b = new Reader<Msb>([0b1011_0010, 0x5A]); return a.Bits(3 + n) * 100000 + b.Bits(3 + n) * 10 + a.Order + b.Order; }")]
  [TestCase("public static long F(int n) => Low<Lsb>(n) * 1000L + Low<Msb>(n); static uint Low<TOrder>(int n) where TOrder : struct, IOrder => TOrder.Peek(0xB2F1, 16, n + 2);")]
  public void Order_IsThatOfTheTypeArgument(string members) {
    var module = AgreesWithDotNet(Orders + Reader, members);
    Assert.That(module.Types.OfType<IrInterfaceType>(), Is.Empty);
  }

  /// <summary>Test design 2: the static member of a struct, of a class and of the base class of a class.</summary>
  [TestCase("public interface I { static abstract int M(int x); } public struct A : I { public static int M(int x) => x + 1; } public sealed class B : I { public static int M(int x) => x * 2; }", "public static int F(int n) => G<A>(n) * 100 + G<B>(n); static int G<T>(int n) where T : I => T.M(n);")]
  [TestCase("public interface I { static abstract int M(int x); } public class B : I { public static int M(int x) => x * 2; } public sealed class C : B { public int V; }", "public static int F(int n) => G<C>(n) + new C().V; static int G<T>(int n) where T : I => T.M(n);")]
  [TestCase("public interface I { static abstract int Size { get; } } public struct A : I { public static int Size => 5; } public struct B : I { public static int Size { get; } = 7; }", "public static int F(int n) => G<A>(n) * 100 + G<B>(n); static int G<T>(int n) where T : struct, I { var s = 0; for (var i = 0; i < T.Size; ++i) s += n + i; return s; }")]
  [TestCase("public interface I { static abstract int M(int x); static abstract int M(long x); } public struct A : I { public static int M(int x) => 1; public static int M(long x) => 2; }", "public static int F(int n) => G<A>(n); static int G<T>(int n) where T : struct, I => T.M(n) * 10 + T.M((long)n);")]
  public void StaticMember_IsThatOfTheTypeArgument(string declarations, string members) => AgreesWithDotNet(declarations, members);

  /// <summary>Test design 3: the members of a value of the type parameter, wherever it is.</summary>
  [TestCase("public static int F(int n) => Sum(new Bytes([1, 2, 3])) * 1000 + Sum(new Words(n)); static int Sum<T>(T text) where T : struct, IText { var s = 0; for (var i = 0; i < text.Length; ++i) s = s * 3 + text.At(i); return s; }")]
  [TestCase("public sealed class Box<T> where T : struct, IText { private readonly T _text; public Box(T text) { _text = text; } public int First(int i) => _text.At(i) + this._text.Length; } public static int F(int n) { var a = new Box<Words>(new Words(n)); var b = new Box<Bytes>(new Bytes([7, 8, 9])); return a.First(2) * 10 + b.First(1); }")]
  [TestCase("public static int F(int n) => G<Words>(n); static int G<T>(int n) where T : struct, IText => default(T).At(n) + new T().Length;")]
  [TestCase("public static int F(int n) { var all = new[] { new Words(n), new Words(3) }; return Last(all); } static int Last<T>(T[] all) where T : struct, IText => all[^1].At(2) + all[0].At(5);")]
  public void Member_IsThatOfTheStruct(string members) {
    var nested = members.IndexOf("public static int F", System.StringComparison.Ordinal);
    AgreesWithDotNet(Text + members[..nested], members[nested..]);
  }

  /// <summary>Test design 4: a type argument handed on, an interface that extends another, one definition for a struct and a class.</summary>
  [TestCase(Orders, "public static int F(int n) => A<Lsb>(n) * 10 + A<Msb>(n); static int A<T>(int n) where T : struct, IOrder => n <= 0 ? T.Name : B<T>(n); static int B<U>(int n) where U : struct, IOrder => A<U>(n - 1) + U.Take(n).Bit;")]
  [TestCase("public interface I { static abstract int M(); } public interface J : I { static abstract int N(); } public struct S : J { public static int M() => 3; public static int N() => 4; }", "public static int F(int n) => G<S>() * n; static int G<T>() where T : struct, J => T.M() * 10 + T.N();")]
  [TestCase("public interface I { static abstract int M(); } public interface J : I { int N(); } public struct S : J { public static int M() => 3; public int N() => 4; } public sealed class C : J { public static int M() => 5; public int N() => 6; }", "public static int F(int n) => G(new S()) * n + G(new C()); static int G<T>(T x) where T : J => T.M() * 10 + x.N();")]
  [TestCase("public interface J { int N(); } public struct S : J { public int V; public int N() => V; } public sealed class C : J { public int N() => 6; }", "public static int F(int n) => G(new S { V = n }) * 10 + G(new C()); static int G<T>(T x) where T : J => x.N();")]
  public void Instantiation_HandsItsArgumentOn(string declarations, string members) => AgreesWithDotNet(declarations, members);

  /// <summary>Test design 4: a generic class that an interface of the file constrains, over a class and over both.</summary>
  [TestCase("public static int F(int n) { var c = new Box<C>(new C()); return c.Get(n); }"), TestCase("public static int F(int n) { var c = new Box<C>(new C()); var s = new Box<S>(new S { V = n }); return c.Get(n) * 100 + s.Get(3); }")]
  public void GenericClass_IsConstrainedByAnInterface(string members)
    => AgreesWithDotNet("public interface I { int M(int x); } public struct S : I { public int V; public int M(int x) => V + x; } public sealed class C : I { public int M(int x) => x * 2; } public sealed class Box<T> where T : I { private readonly T _kept; public Box(T kept) { _kept = kept; } public int Get(int x) => _kept.M(x); }", members);

  /// <summary>Test design 8: a generic class with a constraint outside the subset is refused at its declaration.</summary>
  [Test]
  public void ConstraintOfAClass_IsRefused()
    => IsRefused("public class A { } public sealed class Box<T> where T : A { public int V; }", "public static int F(int n) => new Box<A>().V;", "the constraint A");

  /// <summary>Test design 5: what a member throws, and an index out of range in it.</summary>
  [TestCase("public static int F(int n) => G(new Bytes([4, 5]), n); static int G<T>(T text, int n) where T : struct, IText => text.At(n);")]
  public void Trap_IsThatOfTheBuild(string members) => AgreesWithDotNet(Text, members);

  /// <summary>Test design 5: a static member that throws.</summary>
  [Test]
  public void Exception_IsThatOfTheBuild()
    => AgreesWithDotNet("public interface I { static abstract int M(int x); } public struct A : I { public static int M(int x) => x > 1 ? throw new InvalidOperationException(\"big\") : x; }", "public static int F(int n) => G<A>(n); static int G<T>(int n) where T : struct, I => T.M(n);");

  /// <summary>Test design 6: the module has an interface where it has instance members or none, also where no struct or class asks for it.</summary>
  [TestCase("public interface I { } public struct S : I { public int V; }", "public static int F(int n) => G(new S { V = n }); static int G<T>(T x) where T : struct, I => 1;", 1, 0)]
  [TestCase("public interface I { static abstract int M(); } public struct S : I { public static int M() => 1; }", "public static int F(int n) => S.M() + n;", 0, 0)]
  [TestCase("public interface I { static abstract int M(); int N(); } public struct S : I { public static int M() => 1; public int N() => 2; }", "public static int F(int n) => S.M() + new S().N() + n;", 1, 1)]
  public void Interface_IsInTheModuleForItsInstanceMembers(string declarations, string members, int interfaces, int methods) {
    var module = AgreesWithDotNet(declarations, members);
    var declared = module.Types.OfType<IrInterfaceType>().ToList();
    Assert.That((declared.Count, declared.Sum(type => type.Methods.Count)), Is.EqualTo((interfaces, methods)));
  }

  /// <summary>Test design 7: a struct converted to its interface, which boxes it.</summary>
  [TestCase("public static int F(int n) { IText t = new Words(n); return t.At(1); }"), TestCase("public static int F(int n) => G(new Words(n)); static int G(IText t) => t.At(1);")]
  [TestCase("public static int F(int n) => G(n).At(1); static IText G(int n) => new Words(n);"), TestCase("public static int F(int n) { IText t = n > 0 ? new Words(n) : new Words(2); return t.At(1); }")]
  [TestCase("public static int F(int n) { IText t = null; t = new Words(n); return t.At(1); }"), TestCase("public static int F(int n) => G(new Words(n)); static int G<T>(T x) where T : struct, IText => H(x); static int H(IText t) => t.At(1);")]
  public void StructConvertedToItsInterface_IsRefused(string members) => IsRefused(Text, members, "a struct converted to the interface IText");

  /// <summary>Test design 7: a cast and a type test ask for the object there is not.</summary>
  [TestCase("((IText)new Words(n)).At(1)"), TestCase("new Words(n) is IText ? 1 : 0")]
  public void CastToTheInterface_IsRefused(string body) => IsRefused(Text, $"public static int F(int n) => {body};", "a type test or a cast of a value of the type Words");

  /// <summary>Test design 8: interfaces and members outside the subset, by name.</summary>
  [TestCase("public struct S : IComparable<S> { public int V; public int CompareTo(S other) => V - other.V; }", "a generic interface"), TestCase("public struct S : IDisposable { public void Dispose() { } }", "the interface IDisposable, which the file does not declare")]
  [TestCase("public interface I<T> { static abstract int M(); } public struct S : I<S> { public static int M() => 1; }", "a generic interface"), TestCase("public interface I { static virtual int M() => 1; } public struct S : I { }", "a static interface member with a body")]
  [TestCase("public interface I { static abstract int M(); static int N() => 1; } public struct S : I { public static int M() => 1; }", "a static interface member with a body"), TestCase("public interface I { static abstract int M<T>(); } public struct S : I { public static int M<T>() => 1; }", "a generic method")]
  [TestCase("public interface I { int M(); } public struct S : I { int I.M() => 1; }", "an explicit implementation by a struct"), TestCase("public interface I { int P { get; } } public struct S : I { int I.P => 1; }", "an explicit implementation by a struct")]
  [TestCase("public interface I { void M(); } public struct S : I { public int V; public void M() => ++V; }", "the method M of a struct, which writes the struct")]
  public void OutsideTheSubset_IsRefusedByName(string declarations, string construct) => IsRefused(declarations, "public static int F(int n) => n;", construct);

}
