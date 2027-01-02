using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Cpp.CppTestHarness;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>
/// The views that are all of new memory (#5029): the array they are, its elements without a test, here and in the functions it is
/// given to, and the calls of functions named like those of the standard library (#5030).
/// </summary>
[TestFixture]
public sealed class CppWholeViewTests {

  /// <summary>Test design 1, 2, 5, 6 and 7 of #5029: every <c>stackalloc</c> of these functions is an array of its name.</summary>
  private const string Arrays = """
    using System;
    using System.Buffers.Binary;
    public static class Wholes {
      private static void Turn(Span<int> s, int k) { for (var i = 0; i < 4; ++i) s[i] = s[i] * 3 + k; s[3] ^= s[0]; }
      private static int Sum(ReadOnlySpan<int> s) { var t = s.Length; foreach (var x in s) t = t * 7 + x; return t; }
      private static int Pass(Span<int> s) => Sum(s) + s[3];
      private static int At(ReadOnlySpan<int> s, int i) => s[i];
      private static int Apply(Span<int> s, ReadOnlySpan<int> t) { s[0] += t[1]; return s[0] * 10 + t.Length; }
      private static Span<int> Tail(Span<int> s) => s.Slice(1);
      public static int Elements(int i) { Span<int> a = stackalloc int[4]; a[0] = 5; a[3] = i; a[1]++; a[2] -= 2; return a[i] * 10 + a[3] + a.Length; }
      public static int Counted(int i) { Span<int> b = stackalloc int[4]; for (var k = 0; k < b.Length; ++k) b[k] = k * i; var s = 0; foreach (var x in b) s = s * 5 + x; return s + b[i]; }
      public static int Given(int i) { Span<int> c = stackalloc int[4]; c[1] = 2; Turn(c, i); return Pass(c) + Sum(c); }
      public static int Outside(int i) { Span<int> d = stackalloc int[4]; d[2] = 9; return At(d, i); }
      public static int Parts(int i) { Span<int> e = stackalloc int[6]; e.Slice(1, 2).Fill(i + 3); e[4..].Fill(8); var p = e.Slice(i, 2); p[1]++; return Sum(e) + p[0]; }
      public static int Copied(int i) { Span<int> f = stackalloc int[3]; Span<int> g = stackalloc int[3]; f.Fill(i); g[1] = 4; f.CopyTo(g); g[0]++; var made = g.ToArray(); g.Clear(); return Sum(made) + Sum(g); }
      public static int Library(int i) { Span<int> h = stackalloc int[4]; h[1] = i; Span<int> j = stackalloc int[5]; return Apply(h, j) + Apply(j, h); }
      public static int Blocks(int i) { var s = 0; { Span<int> k = stackalloc int[2]; k[1] = i; s += k[1]; } { Span<int> k = stackalloc int[2]; k[0] = 7; s += k[0] * 3 + k[1]; } return s; }
      public static int Passes(int i) { var s = 0; for (var n = 0; n < 3; ++n) { Span<int> l = stackalloc int[2]; l[0] += n + i; l[1] += l[0]; s = s * 10 + l[1]; } return s; }
      public static uint Words(int i) { Span<byte> m = stackalloc byte[8]; BinaryPrimitives.WriteUInt32BigEndian(m, (uint)(0x01020304 * (i + 1))); BinaryPrimitives.WriteUInt16LittleEndian(m.Slice(5), 0x1234); return BinaryPrimitives.ReadUInt32LittleEndian(m.Slice(i)); }
      public static int Named(int i) { Span<int> o = stackalloc int[4]; var t = o; t[1] = i; o[2] = 6; var r = Tail(o); r[0]++; return Sum(t) + r.Length; }
      public static double Floats(int i) { Span<double> q = stackalloc double[3]; q[0] = 0.5; q[1] = q[0] * i; return q[1] + q[i]; }
      public static int Truths(int i) { Span<bool> u = stackalloc bool[3]; u[1] = i > 0; return (u[i] ? 1 : 0) + (u[1] ? 2 : 0); }
      public static int Written(int i) { Span<int> v = stackalloc int[] { i, 2, 3 }; v[1] += 3; return v[i] + Sum(v); }
      private static Func<int, int> Make() => x => { Span<int> w = stackalloc int[3]; w[0] = x; w[2] = 7; return w[x] + w.Length; };
      public static int InClosure(int i) => Make()(i);
      public static int Fresh(int i) { Span<int> aa = new int[4]; aa[1] = i; Turn(aa, 2); return aa[i] + Sum(aa); }
      public static int Listed(int i) { Span<int> ab = new[] { i, 2, 3, i * 2 }; Turn(ab, i); Span<int> ac = [i, 5, ab[1]]; ac[1]++; return ab[i] + Sum(ac) + ac.Length; }
      public static int TwoKinds(int i) { var s = 0; { Span<int> ad = stackalloc int[2]; ad[1] = i; s += ad[1]; } { Span<int> ad = new int[3]; ad[2] = i; s += ad[2] * ad.Length; } return s; }
      public static uint Kinds(int i) {
        Span<byte> ae = stackalloc byte[6]; ae[5] = 7;
        try { ae[i]++; } catch (IndexOutOfRangeException) { return 100; }
        try { ae.Slice(i, 3).Fill(4); } catch (ArgumentOutOfRangeException) { return 200; }
        try { BinaryPrimitives.WriteUInt32LittleEndian(ae.Slice(i), 0x01020304u); } catch (ArgumentOutOfRangeException) { return 300; }
        BinaryPrimitives.WriteUInt32BigEndian(ae, 0x05060708u);
        return BinaryPrimitives.ReadUInt32LittleEndian(ae) + ae[5];
      }
      public static int Unread(int i) { Span<int> z = stackalloc int[3]; return i; }
    }
    """;

  /// <summary>Test design 4: a view that may be something else, or whose element has a name of its own, stays one.</summary>
  private const string Views = """
    using System;
    public static class Kept {
      private static void Raise(ref int x) => x += 3;
      public static int Computed(int i) { Span<int> a = stackalloc int[(i & 7) + 1]; a[0] = 4; return a[0] + a.Length; }
      public static int Empty(int i) { Span<int> b = stackalloc int[0]; return b.Length + i; }
      public static int Chosen(int i) { Span<int> c = i < 4 ? stackalloc int[4] : new int[9]; c[1] = i; return c[i & 3] + c.Length; }
      public static int Assigned(int i) { Span<int> d = stackalloc int[4]; if (i > 4) d = new int[9]; d[1] = i; return d[1] + d.Length; }
      public static int Shrunk(int i) { Span<int> e = stackalloc int[4]; e[2] = i; e = e.Slice(1); return e[1] + e.Length; }
      public static int Lent(int i) { Span<int> f = stackalloc int[3]; Raise(ref f[1]); ref var x = ref f[2]; x = i; return f[1] * 10 + f[2]; }
      public static int TwoBlocks(int i) { var s = 0; { Span<int> g = stackalloc int[2]; g[1] = i; s += g[1]; } { Span<int> g = stackalloc int[i + 3]; g[2] = i; s += g[2] * g.Length; } return s; }
    }
    """;

  private static string Cpp(string body, CppProfile? profile = null)
    => CppFrameArrayTests.Source(Legalize(ImportCSharp($"using System; public static class C {{ {body} }}"), profile ?? CppProfile.Cpp20), profile ?? CppProfile.Cpp20);

  [Test, Category("Slow")]
  public void AStackallocOfAKnownLength_IsAnArrayOfItsName([Values] CppStandard standard) {
    var source = CppFrameArrayTests.Check(Arrays, standard);
    Assert.Multiple(() => {
      Assert.That(source, Does.Not.Contain("ply_sa"));
      Assert.That(source, Does.Contain("  std::array<std::int32_t, 4> a{};\n").And.Contain("  std::array<double, 3> q{};\n").And.Contain("  std::array<bool, 3> u{};\n"));
      Assert.That(source, Does.Contain("  s[3] ^= s[0];\n"), "the length goes into the function");
      Assert.That(source, Does.Contain("ply_at(s, i)"), "an index nobody knows keeps its test");
    });
  }

  [Test, Category("Slow")]
  public void AViewThatIsNoArray_StaysAView([Values] CppStandard standard)
    => Assert.That(CppFrameArrayTests.Check(Views, standard), Does.Contain("ply_sa"));

  [TestCase("public static int F(int i) { Span<int> s = stackalloc int[i + 1]; s[0] = 1; return s[0]; }", "std::span<std::int32_t> s(", TestName = "a computed length")]
  [TestCase("public static int F(int i) { Span<int> s = stackalloc int[4]; s = s.Slice(1); return s[i]; }", "std::span<std::int32_t> s(", TestName = "another value later")]
  [TestCase("public static int F(int i) { Span<byte> s = stackalloc byte[4097]; s[1] = 1; return s[i]; }", "std::vector<std::uint8_t> ply_sa1(4097);", TestName = "more than a frame has room for")]
  [TestCase("public static int F(int i) { Span<byte> s = stackalloc byte[4096]; s[1] = 1; return s[i]; }", "std::array<std::uint8_t, 4096> s{};", TestName = "as much as a frame has room for")]
  [TestCase("private static void Up(ref int x) => x++; public static int F(int i) { Span<int> s = stackalloc int[4]; Up(ref s[1]); return s[1]; }", "std::span<std::int32_t> s(", TestName = "a reference to an element")]
  public void AStackalloc_IsAnArrayWhereItCanBe(string body, string declared) => Assert.That(Cpp(body), Does.Contain(declared));

  [Test]
  public void AVariableOfAClosure_IsNotOneOfItsFunction() {
    var (n, x, s, f) = (L("n", IrType.I32), L("x", IrType.I32), L("s", IrType.Span(IrType.I32)), L("f", IrType.Function(IrType.I32, IrType.I32)));
    IrDeclare Made(int length) => new(s, new IrIntrinsic(IrIntrinsicOp.StackAlloc, s.Type, [I(length)]));
    var closure = new IrLambda(f.Type, [], [x], [s], new([Made(3), new IrReturn(new IrArrayLoad(R(s), R(x)))]));
    var module = new IrModule("M", [Function("f", IrType.I32, [n], new IrDeclare(f, closure), new IrReturn(new IrInvoke(IrType.I32, R(f), [R(n)])))]);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var lambda = IrTree.Nodes(CppWholeViews.Run(module).Functions[0].Body).OfType<IrLambda>().Single();
    Assert.That(lambda.Locals.Single().Type, Is.EqualTo(IrType.Array(IrType.I32)));
  }

  [Test]
  public void AModuleWithoutOne_IsTheSame() {
    var module = ImportCSharp("public static class C { public static int F(int i) { var s = new int[4]; return s[i]; } }");
    Assert.That(CppWholeViews.Run(module), Is.SameAs(module));
  }

  private const string Given = "private static int Core(Span<int> s, ReadOnlySpan<int> t) { for (var i = 0; i < 4; ++i) s[i] += t[i]; return s[3]; } private static int Twice(Span<int> s) => Core(s, s) + Core(s, s);"
    + " public static int F(int i) { Span<int> a = stackalloc int[4]; Span<int> b = stackalloc int[4]; b[1] = i; return Core(a, b) + Twice(a) + Twice(b); }";

  [Test]
  public void AWholeArray_IsGivenByItsName() {
    var source = Cpp(Given);
    Assert.Multiple(() => {
      Assert.That(source, Does.Contain("core(a, b)").And.Contain("core(s, s)").And.Contain("twice(a)"));
      Assert.That(source, Does.Not.Contain("ply_view_of"));
      Assert.That(Cpp(Given, CppProfile.Cpp17), Does.Contain("ply_view_of"), "C++17 has no std::span that is made of it");
    });
  }

  [Test]
  public void AWholeArray_IsReadAndCopiedByItsName() {
    var source = Cpp("public static uint F(ReadOnlySpan<byte> k) { Span<byte> s = stackalloc byte[8]; k.CopyTo(s); System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(s, 7); return System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(s); }");
    Assert.Multiple(() => {
      Assert.That(source, Does.Contain("ply_view_copy(k, std::span<std::uint8_t>(s));").And.Contain("<std::uint32_t, true>(s, 0)"));
      Assert.That(source, Does.Contain("ply_store_endian<std::uint16_t, true>(s, 0, "));
    });
  }

  private const string Tables = "private static readonly int[] T = { 5, 6, 7, 8, 1, 2, 3, 4 }, U = { 7, 7, 7, 1, 1, 1, 2, 2 };"
    + " private static int @N(ReadOnlySpan<int> t, ReadOnlySpan<int> u) { var s = 0; for (var i = 0; i < t.Length; ++i) s = s * 3 + t[i] * u[i]; return s; }";

  /// <summary>Test design 1, 3 and 4 of #5030.</summary>
  [TestCase("Apply", "::c::apply(ply_c_t, ply_c_u)")]
  [TestCase("Transform", "::c::transform(ply_c_t, ply_c_u)")]
  [TestCase("Mix", "(mix(ply_c_t, ply_c_u))")]
  public void AFunctionNamedLikeOneOfTheStandardLibrary_IsNamedInFull(string name, string call)
    => Assert.That(Cpp(Tables.Replace("@N", name, StringComparison.Ordinal) + $" public static int F(int n) {{ var s = 0; for (var i = 0; i < n; ++i) s += {name}(T, U) + i; return s; }}"), Does.Contain(call));

  [Test]
  public void AFunctionGivenWhatItTakes_KeepsItsBareName()
    => Assert.That(Cpp("private static int Apply(int a, Span<int> b) { var s = 0; for (var i = 0; i < a; ++i) s += b[i]; return s; } public static int F(int n, Span<int> b) { var s = 0; for (var i = 0; i < n; ++i) s += Apply(i, b); return s; }"),
      Does.Contain("(apply(i, b))").Or.Contain(" apply(i, b)"));

  [Test, Category("Slow")]
  public void CallsOfFunctionsNamedLikeThoseOfTheStandardLibrary_RunTheirOwn([Values] CppStandard standard)
    => CppFrameArrayTests.Check($$"""
      using System;
      public static class Names {
        {{Tables.Replace("@N", "Apply", StringComparison.Ordinal)}}
        private static int Equal(ReadOnlySpan<int> t, ReadOnlySpan<int> u) { var s = 0; for (var i = 0; i < u.Length; ++i) s = s * 5 + t[i] - u[i]; return s; }
        private static void Copy(ReadOnlySpan<int> t, Span<int> u, int n) { for (var i = 0; i < n; ++i) u[i] = t[i] + 1; }
        private static int Find(ReadOnlySpan<int> t, int x) { for (var i = 0; i < t.Length; ++i) if (t[i] == x) return i; return -1; }
        public static int OfTables(int n) { var s = 0; for (var i = 0; i < n; ++i) s += Apply(T, U) + Equal(T, U) + Find(T, i); return s; }
        public static int OfFrames(int n) { Span<int> a = stackalloc int[4]; Span<int> b = stackalloc int[4]; a[1] = n; Copy(a, b, 4); Copy(b, a, n); return Apply(a, b) * 10 + Equal(b, a) + Find(a, n); }
      }
      """, standard);

}
