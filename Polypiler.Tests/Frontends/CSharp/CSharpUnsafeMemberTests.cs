using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.CSharp;

/// <summary>
/// Unsafe members of classes (#3706): what the module computes, interpreted and written back as C#, against the C#
/// compiler's build of the same source, and what stays refused, by name.
/// </summary>
[TestFixture]
public sealed class CSharpUnsafeMemberTests {

  private static string Snippet(string types) => $"using System; using System.Runtime.CompilerServices; {types} public static class Snippet {{ public static int F(int n) => new A().G(n); }}";

  private static readonly IReadOnlyList<PrototypeCall> _calls = [.. new[] { 0, 1, 3 }.Select(n => new PrototypeCall("F", [n]))];

  private static IrModule InterpretsAsDotNet(string types) {
    var source = Snippet(types);
    var module = PrototypeFixture.Import("Snippet.cs", source);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var original = GeneratedCSharp.Compile(source, false);
    foreach (var call in _calls)
      Assert.That(PrototypeFixture.InterpretedOutcome(module, call), Is.EqualTo(original.Outcome(call)), call.ToString());

    return module;
  }

  private static IrModule AgreesWithDotNet(string types) {
    var module = InterpretsAsDotNet(types);
    var original = GeneratedCSharp.Compile(Snippet(types), false);
    var written = GeneratedCSharp.CompileSource(LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content);
    foreach (var call in _calls)
      Assert.That(written.Outcome(call), Is.EqualTo(original.Outcome(call)), call.ToString());

    return module;
  }

  /// <summary>Test design 1 and 2: pointer parameters of methods, over a whole array, an empty one and the memory of the method.</summary>
  [TestCase("readonly int[] _taps = { 1, 2, 3 }; unsafe int Sum(int* p, int n) { int t = 0; for (int i = 0; i < n; i++) t += p[i] * this._taps[i]; return t; } public unsafe int G(int n) { int[] a = { 4, 5, 6 }; fixed (int* p = a) { return this.Sum(p, n); } }", TestName = "as many elements as the array has")]
  [TestCase("unsafe int M(int* p) => p == null ? 1 : 2; public unsafe int G(int n) { var a = new int[n]; fixed (int* p = a) return M(p); }", TestName = "an empty array pinned and not read")]
  [TestCase("short[] _s = { 1, 2, 3, 4, 5 }; unsafe void Scale(short* x, short lg) { for (short i = 0; i < lg; i++) x[i] = (short)(x[i] * 3); } public unsafe int G(int n) { fixed (short* p = this._s) Scale(p + 1, (short)n); fixed (short* p = &_s[1]) Scale(p, 1); var t = 0; foreach (var s in _s) t = t * 10 + s; return t; }", TestName = "a field pinned and written")]
  [TestCase("internal unsafe int M(byte* p, int n) { if (n == 0) return 0; return *p + this.M(p + 1, n - 1); } public unsafe int G(int n) { byte* b = stackalloc byte[4]; for (var i = 0; i < 4; ++i) b[i] = (byte)(i + 5); return M(b, n); }", TestName = "an internal method that calls itself")]
  [TestCase("static unsafe void Put(int* p, int v) => *p = v; public unsafe int G(int n) { int x = 1; Put(&x, n + 7); return x; }", TestName = "a static method and the address of a local")]
  [TestCase("unsafe uint Word(void* p) => *(uint*)p; public unsafe int G(int n) { byte[] b = { 1, 2, 3, 4, 5, 6, 7 }; fixed (byte* p = b) return (int)Word(p + n); }", TestName = "void*")]
  public void PointerParameter_IsImported(string members) => AgreesWithDotNet($"public class A {{ {members} }}");

  /// <summary>Test design 3: every member that may be unsafe.</summary>
  [TestCase("public unsafe class A { public int G(int n) { int x = n; int* p = &x; *p += 2; return x; } }", TestName = "a class")]
  [TestCase("public sealed class A { unsafe int[] _d = { 1, 2, 3, 4 }; public int G(int n) => _d[n]; }", TestName = "a field")]
  [TestCase("public class A { int _v; public unsafe A() { int x = 5; int* p = &x; ++*p; _v = x; } public int G(int n) => _v + n; }", TestName = "a constructor")]
  [TestCase("public class A { int _v; public unsafe A() : this(new[] { 7, 8 }) { } unsafe A(int[] a) { fixed (int* p = a) _v = At(p, 1); } static unsafe int At(int* p, int i) => p[i]; public int G(int n) => _v + n; }", TestName = "constructors that chain")]
  [TestCase("public class A { unsafe int P => sizeof(long); unsafe int Q { get; set; } = 3; public int G(int n) { Q += n; return P + Q; } }", TestName = "a computed and an automatic property")]
  [TestCase("public class A { int[] _d = { 3, 4 }; public int G(int n) { unsafe { fixed (int* p = _d) { return p[0] + n; } } } }", TestName = "a block")]
  [TestCase("public unsafe record A { int[] _d = { 3, 4 }; public int G(int n) { fixed (int* p = _d) return p[0] + n; } }", TestName = "a record")]
  public void Unsafe_IsAContext(string types) => AgreesWithDotNet(types);

  /// <summary>Test design 3: pointers in accessors, interpreted only: the C# backend does not write such a property as unsafe (#3720).</summary>
  [TestCase("public class A { int[] _d = { 3, 4 }; unsafe int P { get { fixed (int* p = _d) return p[1]; } set { fixed (int* p = _d) p[1] = value; } } public int G(int n) { P += n; return P; } }", TestName = "a property")]
  [TestCase("public class A { double _d = 1.5; unsafe int P { get { var d = _d; return (int)(*(long*)&d >> 52); } } unsafe int Q => P + 1; public int G(int n) => P + Q + n; }", TestName = "a cast between pointers in an accessor")]
  public void Accessor_IsImported(string types) => InterpretsAsDotNet(types);

  /// <summary>Test design 3: a constructor that takes a pointer and that no other module can call.</summary>
  [Test]
  public void PointerParameter_OfAPrivateConstructor()
    => AgreesWithDotNet("public class A { int _v; public A() { } unsafe A(int* p, int n) { _v = p[n]; } public unsafe int G(int n) { int[] a = { 5, 6, 7, 8 }; fixed (int* p = a) return new A(p, n)._v; } }");

  /// <summary>Test design 5: overloads and the kinds of classes.</summary>
  [TestCase("public class A { int M(int[] a) => a[0]; unsafe int M(int* p) => p[1]; int M(ref int r) => r++; public unsafe int G(int n) { int[] a = { 3, 4 }; fixed (int* p = a) return M(a) * 100 + M(p) * 10 + M(ref n) + n; } }", TestName = "overloads by array, pointer and reference")]
  [TestCase("public class A { int _k = 2; unsafe void M(short* p, ref int r) { r += p[0] * _k; } public unsafe int G(int n) { short[] a = { 3, 4 }; fixed (short* p = a) M(p + 1, ref n); return n; } }", TestName = "a pointer beside a reference")]
  [TestCase("public class B { internal virtual unsafe int M(int* p) => p[0]; } public class C : B { internal override unsafe int M(int* p) => p[1] + base.M(p); } public class A { public unsafe int G(int n) { B b = new B(); if (n > 0) b = new C(); int[] a = { 3, 4 }; fixed (int* p = a) return b.M(p); } }", TestName = "a virtual method")]
  [TestCase("public unsafe partial class A { int M(int* p) => *p + K(); } public partial class A { int K() => 4; public unsafe int G(int n) => M(&n); }", TestName = "a class in two parts, one of them unsafe")]
  [TestCase("public class A { unsafe sealed class N { internal int M(int* p) => *p * 2; } public unsafe int G(int n) => new N().M(&n); }", TestName = "a nested class")]
  [TestCase("public class A { unsafe class N<T> { T _v; internal N(T v) { _v = v; } internal T M(int* p) { ++*p; return _v; } } public unsafe int G(int n) { var m = new N<int>(5).M(&n); return m * 10 + n; } }", TestName = "a generic class")]
  public void ClassAndOverload_DoNotMatter(string types) => AgreesWithDotNet(types);

  /// <summary>The address of an element of a pointer (#3722): the pointer moved, which reads nothing.</summary>
  [TestCase("public unsafe int G(int n) { int[] a = { 1, 2, 3, 4, 5, 6 }; fixed (int* p = a) { return Sum(&p[n], 2); } }", TestName = "the address as an argument")]
  [TestCase("public unsafe int G(int n) { int[] a = { 1, 2, 3, 4, 5, 6 }; fixed (int* p = a) { int* q = &p[n]; q[1] = 9; *q += 4; return Sum(p, 5); } }", TestName = "the address in a variable, written through")]
  [TestCase("public unsafe int G(int n) { int[] a = { 1, 2, 3, 4, 5, 6 }; fixed (int* p = a) { int* q = &p[3]; return Sum(&q[-n], 2); } }", TestName = "a negative index")]
  [TestCase("public unsafe int G(int n) { int[] a = { 1, 2, 3, 4, 5, 6 }; fixed (int* p = a) { int* end = &p[6]; int t = 0; for (int* q = &p[0]; q < end; q++) t += *q; return t + n; } }", TestName = "one past the end, not read")]
  [TestCase("public unsafe int G(int n) { int[] a = { 1, 2, 3, 4, 5, 6 }; fixed (int* p = a) { return Sum(&*p, 3) + n; } }", TestName = "the address of what a pointer points to")]
  [TestCase("public unsafe int G(int n) { int[] a = { 1, 2, 3, 4, 5, 6 }; fixed (int* p = a) { long l = n; byte b = 1; return *&p[l] * 100 + *&p[b] + *&(&p[1])[1]; } }", TestName = "an index of long and of byte, and an address of an address")]
  [TestCase("public unsafe int G(int n) { int[] a = { 1, 2, 3, 4, 5, 6 }; fixed (int* p = a) { return (int)(&p[n + 1] - p); } }", TestName = "the distance to an address")]
  [TestCase("public unsafe int G(int n) { int[] a = { 1, 2, 3, 4, 5, 6 }; fixed (int* p = a) { short* s = (short*)p; return *&s[n * 2] + (&s[2] == (short*)&p[1] ? 10 : 0); } }", TestName = "a pointer of two bytes")]
  public void AddressOfAnElement_IsThePointerMoved(string members) => AgreesWithDotNet($"public class A {{ unsafe int Sum(int* p, int n) {{ int t = 0; for (int i = 0; i < n; i++) t = t * 10 + p[i]; return t; }} {members} }}");

  /// <summary>A pointer parameter stays one of the method in the IR.</summary>
  [Test]
  public void Shape_KeepsThePointer() {
    var module = AgreesWithDotNet("public class A { unsafe int M(short* p) => *p; public unsafe int G(int n) { short s = (short)n; return M(&s); } }");
    var method = module.Types.OfType<IrClassType>().Single(type => type.Name == "A").Methods.Single(candidate => candidate.Name == "M");
    Assert.That(method.Visibility, Is.EqualTo(IrVisibility.Private));
    Assert.That(module.Functions.Single(function => function.Name == method.Function).Parameters[1].Type, Is.EqualTo(IrType.Pointer(IrType.I16)));
  }

  /// <summary>Test design 4: a pointer another module could hand in, one that is stored, one that dangles and unspecified memory.</summary>
  [TestCase("public class A { public unsafe int M(int* p) => *p; public int G(int n) => n; }", "the pointer int* as a parameter of a public method")]
  [TestCase("public class A { protected unsafe int M(int* p) => *p; public int G(int n) => n; }", "the pointer int* as a parameter of a protected method")]
  [TestCase("public class A { protected internal unsafe int M(int* p) => *p; public int G(int n) => n; }", "the pointer int* as a parameter of a protected method")]
  [TestCase("public class A { private protected unsafe int M(int* p) => *p; public int G(int n) => n; }", "the pointer int* as a parameter of a protected method")]
  [TestCase("public class A { public A() { } public unsafe A(int* p) { } public int G(int n) => n; }", "the pointer int* as a parameter of a public constructor")]
  [TestCase("public class A { public A() { } protected unsafe A(int* p) { } public int G(int n) => n; }", "the pointer int* as a parameter of a protected constructor")]
  [TestCase("public unsafe class A(int* p) { public A() : this(null) { } public int G(int n) => n + *p; }", "the pointer int* as a parameter of a primary constructor")]
  [TestCase("public unsafe class A(int* p) { int _v = *p; public A() : this(null) { } public int G(int n) => _v; }", "the pointer int* as a parameter of a primary constructor")]
  [TestCase("public unsafe interface I { int M(int* p); } public class A { public int G(int n) => n; }", "a unsafe interface")]
  [TestCase("public class A { unsafe int* _p; public int G(int n) => n; }", "the pointer int* stored in a field")]
  [TestCase("public class A { unsafe int* P { get; set; } public int G(int n) => n; }", "the pointer int* stored in a field")]
  [TestCase("public class A { unsafe int* P => null; public int G(int n) => n; }", "the pointer int* stored in a field")]
  [TestCase("public class A { unsafe int* M(int* p) => p; public int G(int n) => n; }", "the pointer int* returned")]
  [TestCase("public class A { public unsafe int G(int n) { int[] a = { 1 }; int* q = null; fixed (int* p = a) { q = p; } return *q; } }", "a pointer outlives the block of its region")]
  [TestCase("public class A { public unsafe A() { int* q = null; { int x = 1; q = &x; } ++*q; } public int G(int n) => n; }", "a pointer outlives the block of its region")]
  [TestCase("public class A { unsafe int P { get { int* q = null; { int x = 1; q = &x; } return *q; } } public int G(int n) => P; }", "a pointer outlives the block of its region")]
  [TestCase("public class A { [SkipLocalsInit] public unsafe int G(int n) { int* p = stackalloc int[2]; return p[1]; } }", "[SkipLocalsInit]")]
  [TestCase("public class A { [SkipLocalsInit] public unsafe A() { int* p = stackalloc int[2]; } public int G(int n) => n; }", "[SkipLocalsInit]")]
  [TestCase("public class A { [SkipLocalsInit] unsafe int P { get { int* p = stackalloc int[2]; return p[1]; } } public int G(int n) => P; }", "[SkipLocalsInit]")]
  [TestCase("public class A { unsafe int P { [SkipLocalsInit] get { int* p = stackalloc int[2]; return p[1]; } } public int G(int n) => P; }", "[SkipLocalsInit]")]
  [TestCase("public class A { int _x; public unsafe int G(int n) { fixed (int* p = &_x) { return *p; } } }", "fixed of int*")]
  [TestCase("public class A { public unsafe int G(int n) { int[] a = { 1, 2 }; int* q = null; fixed (int* p = a) { q = &p[1]; } return *q; } }", "a pointer outlives the block of its region")]
  public void Unsupported_IsRefusedByName(string types, string named) {
    var result = CSharpFrontend.Import("Snippet.cs", Snippet(types));
    Assert.That(result.Module, Is.Null);
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Code), Is.All.EqualTo(CSharpFrontend.Unsupported));
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Message), Has.Some.Contains(named));
  }

}
