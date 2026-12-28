using System;
using System.Globalization;
using System.Linq;
using System.Text;
using NUnit.Framework;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Cpp.CppTestHarness;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>A memory of C++ shares its array (#3894): in a field, a result and a variable; a span of it is a view of the memory.</summary>
[TestFixture]
public sealed class CppOwningMemoryTests {

  private const string Helpers = "static byte[] Make(int n) { var r = new byte[n]; for (var i = 0; i < n; ++i) r[i] = (byte)(i + 1); return r; } static int Sum(ReadOnlySpan<byte> x) { var s = 0; for (var i = 0; i < x.Length; ++i) s = s * 3 + x[i]; return s; } ";

  private static IrModule Module(string members, CppProfile profile) => Legalize(ImportCSharp("using System; public static class C { " + Helpers + members + " }"), profile);

  private static string Emitted(string members, string end = ".cpp")
    => CppEmitter.Emit(Module(members, CppProfile.Cpp20), CppProfile.Cpp20).Single(file => file.Path.EndsWith(end, StringComparison.Ordinal)).Content;

  [TestCase("public static int F(int n) { Memory<byte> m = Make(n); return Sum(m.Span); }", "PlyMemory<std::uint8_t> m = PlyMemory<std::uint8_t>(make(n));", TestName = "a memory of what a call returns")]
  [TestCase("public static int F(int n) { ReadOnlyMemory<byte> m = Make(n).AsMemory(1, 2); return Sum(m.Span); }", "ply_view_slice(PlyMemory<const std::uint8_t>(make(n)), 1, 2)", TestName = "a memory of a part")]
  [TestCase("public static int F(byte[] a) { Memory<byte> m = a; return Sum(m.Span); }", "f(const std::shared_ptr<std::vector<std::uint8_t>>& a)", TestName = "a memory of a parameter")]
  [TestCase("static int G(ReadOnlyMemory<byte> m) => m.Length; public static int F(byte[] a) => G(a);", "static std::int32_t g(const PlyMemory<const std::uint8_t>&);", TestName = "a memory passed")]
  [TestCase("public static int F(int n) { Memory<byte> m = Make(n); var s = m.Span; m = Make(2); return Sum(s) + m.Length; }", "PlyMemory<std::uint8_t> s_array = m;", TestName = "a span of a memory written later")]
  [TestCase("static ReadOnlyMemory<byte> G(int n) => Make(n); public static int F(int n) { var s = G(n).Span; return Sum(s); }", "s_array = g(n);", TestName = "a span of a memory a call returns")]
  [TestCase("public static int F(int n) { ReadOnlyMemory<byte> m = new byte[] { 1, 2, 3 }; return m.Span[n]; }", "static constexpr std::array<std::uint8_t, 3> m_table = {1u, 2u, 3u};", TestName = "a memory of constants")]
  [TestCase("static ReadOnlyMemory<byte> G() => new byte[] { 1, 2 }; public static int F(int n) => G().Length + n;", "static constexpr std::array<std::uint8_t, 2> result_table = {1u, 2u};", TestName = "a returned memory of constants")]
  [TestCase("public static int F(byte[]? a, int n) { var none = a == null; Memory<byte> m = a; return none ? n : m.Length; }", "PlyMemory<std::uint8_t>(ply_nonnull(a))", TestName = "a memory of an array that may be null")]
  public void AMemory_SharesItsArray(string member, string expected) => Assert.That(Emitted(member), Does.Contain(expected));

  [TestCase("public static int F(int n) { Memory<byte> m = Make(n); m.Span[0] = 3; var s = m.Slice(1).Span; return Sum(s); }", "s_array", TestName = "a span of a memory that stays")]
  [TestCase("public static byte[] F(byte[] a, int n) => a.AsMemory(n).ToArray();", "std::shared_ptr<std::vector<std::uint8_t>>", TestName = "a memory read where it is made")]
  [TestCase("private static readonly byte[] _t = { 1, 2, 3 }; public static int F(int n) { ReadOnlyMemory<byte> m = _t; return m.Span[n]; }", "make_shared", TestName = "a memory of a static table")]
  [TestCase("public static int F(int n) { Span<byte> p = Make(n); return Sum(p); }", "PlyMemory", TestName = "no memory")]
  [TestCase("public static int F(int n) { Memory<byte> m = Make(n); var s = 0; for (var i = 0; i + 1 < n; ++i) s += m.Slice(i, 2).Span[1]; return s; }", "ply_view_slice(m,", TestName = "a span of a slice")]
  [TestCase("public static int F(byte[] a, int n) { a.AsMemory(n).Slice(1).Span[0] = 3; return a.AsMemory().Slice(1, n).Slice(1).Length; }", "PlyMemory", TestName = "a slice of a memory made where it stands")]
  public void WhatIsKeptAnyway_IsNotShared(string member, string unwanted) => Assert.That(Emitted(member), Does.Not.Contain(unwanted));

  [Test]
  public void TheHeader_NamesTheTypeOfAField()
    => Assert.That(Emitted("public sealed class Box { private readonly Memory<byte> _m; public Box(byte[] a) { this._m = a; } public int Length => this._m.Length; }", ".hpp"),
      Does.Contain("struct PlyMemory {").And.Contain("PlyMemory<std::uint8_t> m{};"));

  [TestCase("public static ReadOnlySpan<byte> F(int n) { ReadOnlyMemory<byte> m = Make(n); return m.Span; }", TestName = "a memory of a new array")]
  [TestCase("static Memory<byte> G(int n) => Make(n); public static Span<byte> F(int n) => G(n).Span;", TestName = "a memory a call makes")]
  [TestCase("public static ReadOnlySpan<byte> F(int n) => Make(n).AsMemory(1).Span;", TestName = "a memory made where it stands")]
  public void AReturnedSpanOfAMemoryOfTheFunction_IsRefused(string member)
    => Assert.That(CppEmitter.Check(Module(member, CppProfile.Cpp20), CppProfile.Cpp20).Select(problem => problem.Message), Has.One.Contain("'a returned view of an array made in the function'"));

  [TestCase("public static ReadOnlyMemory<byte> F(int n) => Make(n);", TestName = "a memory of the function")]
  [TestCase("public static ReadOnlySpan<byte> F(ReadOnlyMemory<byte> m) => m.Slice(1).Span;", TestName = "a span of a memory of the caller")]
  [TestCase("static Memory<byte> G(byte[] a) => a.AsMemory(1); public static Span<byte> F(byte[] a) => G(a).Span;", TestName = "a span of a memory a call makes of a parameter")]
  [TestCase("static ReadOnlyMemory<byte> G(byte[] a, int n) => n > 1 ? a : default; public static ReadOnlySpan<byte> F(byte[] a, int n) => G(a, n).Span;", TestName = "a memory or none")]
  [TestCase("sealed class Box { private readonly Memory<byte> _m = Make(3); public Span<byte> All() => this._m.Span; } public static int F(int n) => Sum(new Box().All()) + n;", TestName = "a span of a memory in a field")]
  public void WhatOutlivesTheFunction_IsReturned(string member) => Assert.That(CppEmitter.Check(Module(member, CppProfile.Cpp20), CppProfile.Cpp20), Is.Empty);

  private const string Program = """
    using System;
    public static class Memories {
      private static byte[] Make(int n) { var r = new byte[n]; for (var i = 0; i < n; ++i) r[i] = (byte)(i + 1); return r; }
      private static int Sum(ReadOnlySpan<byte> x) { var s = 0; for (var i = 0; i < x.Length; ++i) s = s * 3 + x[i]; return s; }
      private static ReadOnlyMemory<byte> Made(int n) => Make(n + 2);
      private static int Two(ReadOnlyMemory<byte> m, int k) => Sum(m.Span) * 10 + k;
      private sealed class Own { private Memory<byte> _m; public Own(int n) { this._m = new byte[n]; } public int G(int n) { this._m.Span[0] = (byte)n; return Sum(this._m.Span) * 10 + this._m.Length; } }
      private sealed class Late { private byte[] _a = Make(3); private ReadOnlyMemory<byte> _m; public int G(int n) { this._m = this._a; this._a = Make(5); this._a[0] = 9; return Sum(this._m.Span) * 100 + Sum(this._a) + n; } }
      private sealed class Part { private readonly ReadOnlyMemory<byte> _m; public Part(ReadOnlyMemory<byte> m) { this._m = m.Slice(1); } public int G() => Sum(this._m.Span); }
      private class Swap {
        public ReadOnlyMemory<byte> M = Make(4);
        public virtual int Next(int n) { this.M = Make(n); return n; }
        public int Read(ReadOnlyMemory<byte> m, int n) { this.Next(n); return Sum(m.Span) * 10 + this.M.Length; }
        public int G(int n) { var s = this.M.Span; this.Next(n); return Sum(s) * 10 + this.M.Length; }
      }
      private sealed class Twice : Swap { public override int Next(int n) { this.M = Make(2 * n); return n + 1; } }
      public static int OfField(int n) => new Own(n + 2).G(n);
      public static int OfFieldReplaced(int n) => new Late().G(n);
      public static int OfParameter(int n) { var p = new Part(Make(n + 3)); return p.G(); }
      public static int SpanAcross(int n) => new Swap().G(n) + new Twice().G(n);
      public static int PassedAcross(int n) { var s = new Swap(); return s.Read(s.M, n) + s.Read(s.M.Slice(1), n); }
      public static int InOrder(int n) { Swap s = new Twice(); return Two(s.M, s.Next(n)) + Sum(s.M.Span); }
      public static int OfResult(int n) { var m = Made(n); var k = m.Slice(1); m = Made(1); return Sum(k.Span) * 10 + Sum(m.Span); }
      public static int OfConstants(int n) { ReadOnlyMemory<byte> m = new byte[] { 1, 2, 3 }; return m.Span[n % 3] + m.ToArray().Length; }
      public static int BothWays(int n) { var a = Make(4); Memory<byte> m = a; a[1] = (byte)n; m.Span[0] = 7; return Sum(a) * 2 + Sum(m.Slice(1, 2).Span); }
      public static int Chosen(int n) { var a = Make(5); Memory<byte> m = n > 2 ? a.AsMemory(1) : Make(2); var s = (n > 4 ? m : a.AsMemory(3)).Span; m = Make(1); return Sum(s) * 10 + m.Length; }
      public static int InClosure(int n) { ReadOnlyMemory<byte> m = Make(n); Func<int, int> f = k => { var s = m.Span; m = Make(k); return Sum(s) + m.Length; }; return f(2) * 10 + f(3); }
      public static int Empty(int n) { ReadOnlyMemory<byte> m = default; Memory<byte> k = new byte[0]; return m.Length + k.ToArray().Length + (m.IsEmpty ? n : 0); }
      public static int AtTheEnd(int n) { var m = Made(n); return m.Slice(n + 2).Length * 100 + m.Slice(n + 1).Span[0]; }
      public static int Outside(int n) { try { return Made(n).Slice(n + 3).Length; } catch (ArgumentOutOfRangeException) { return -n; } }
    }
    """;

  private static readonly int[] _numbers = [1, 2, 3, 5];

  /// <summary>What .NET 10 gives for the functions of the program and <see cref="_numbers"/>.</summary>
  private const string DotNet = """
    OfField: 93 544 2435 36457
    OfFieldReplaced: 2628 2629 2630 2632
    OfParameter: 31 98 300 2729
    SpanAcross: 1163 1166 1169 1175
    PassedAcross: 582 604 676 1570
    InOrder: 587 641 1127 44867
    OfResult: 108 328 998 9088
    OfConstants: 5 6 4 6
    BothWays: 428 449 470 512
    Chosen: 171 171 171 981
    InClosure: 38 78 208 1818
    Empty: 1 2 3 5
    AtTheEnd: 3 4 5 7
    Outside: -1 -2 -3 -5
    """;

  /// <summary>Every function by the interpreter and by C++, whose use of freed storage AddressSanitizer reports.</summary>
  [Test, Category("Slow")]
  public void EveryMemory_GivesTheValuesOfDotNet([Values] CppStandard standard) {
    var profile = AllProfiles.Single(candidate => candidate.Standard == standard);
    var module = Legalize(ImportCSharp(Program), profile);
    var expected = DotNet.ReplaceLineEndings("\n");
    var (calls, interpreted) = (new StringBuilder(), new StringBuilder());
    foreach (var name in expected.Split('\n').Select(line => line.Split(':')[0])) {
      calls.Append(CultureInfo.InvariantCulture, $"  show(\"{name}\", memories::{CppNaming.Snake(name)});\n");
      interpreted.Append(name).Append(':');
      foreach (var n in _numbers)
        interpreted.Append(' ').Append(Eval(module, name, n));
      interpreted.Append('\n');
    }

    var output = CompileAndRun(module, profile, $$"""
      #include "memories.hpp"
      #include <iostream>

      void show(const char* name, std::int32_t (*call)(std::int32_t)) {
        std::cout << name << ':';
        for (std::int32_t n : {{{string.Join(", ", _numbers)}}})
          std::cout << ' ' << call(n);
        std::cout << '\n';
      }

      int main() {
      {{calls}}}
      """, flags: OperatingSystem.IsLinux() ? ["-fsanitize=address,undefined", "-fno-sanitize-recover=all"] : []);
    Assert.Multiple(() => {
      Assert.That(interpreted.ToString().TrimEnd(), Is.EqualTo(expected));
      Assert.That(output.TrimEnd(), Is.EqualTo(expected));
    });
  }

  /// <summary>A caller shares an array, or lends one it keeps: a vector, a constant one, another memory.</summary>
  [Test, Category("Slow")]
  public void ACaller_SharesOrLendsAnArray([Values] CppStandard standard) {
    var profile = AllProfiles.Single(candidate => candidate.Standard == standard);
    var module = Legalize(ImportCSharp("using System; public static class C { public static Memory<byte> Tail(Memory<byte> m, int n) => m.Slice(n); public static int First(ReadOnlyMemory<byte> m) => m.Span[0]; }"), profile);
    Assert.That(CompileAndRun(module, profile, """
      #include "c.hpp"
      #include <iostream>

      int main() {
        auto shared = std::make_shared<std::vector<std::uint8_t>>(std::vector<std::uint8_t>{1, 2, 3});
        auto tail = c::tail(shared, 1);
        std::cout << shared.use_count();
        shared.reset();
        std::cout << static_cast<int>(tail.data()[1]) << c::first(tail);
        std::vector<std::uint8_t> lent{4, 5};
        const std::vector<std::uint8_t> constant{6};
        c::tail(lent, 1).data()[0] = 7;
        std::cout << static_cast<int>(lent[1]) << c::first(lent) << c::first(constant) << '\n';
      }
      """, flags: OperatingSystem.IsLinux() ? ["-fsanitize=address,undefined", "-fno-sanitize-recover=all"] : []).TrimEnd(), Is.EqualTo("232746"));
  }

}
