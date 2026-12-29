using System;
using System.Globalization;
using System.Linq;
using System.Text;
using NUnit.Framework;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Cpp.CppTestHarness;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>
/// The views that are only read where they are made (#3563): a <c>std::span</c> of constants, whose container is
/// passed by <c>const&amp;</c> and may be a table; whatever writes keeps its reference that writes.
/// </summary>
[TestFixture]
public sealed class CppReadViewTests {

  private static readonly IrType _numbers = IrType.Array(IrType.I32);
  private static readonly IrType _bytes = IrType.Array(IrType.U8);
  private static readonly IrType _span = IrType.Span(IrType.I32);

  private const string Constant = "const std::vector<std::int32_t>& a";
  private const string Written = "(std::vector<std::int32_t>& a";

  private static string Source(IrModule module, CppProfile? profile = null)
    => CppEmitter.Emit(Legalize(module, profile ?? CppProfile.Cpp20), profile ?? CppProfile.Cpp20).Single(file => file.Path.EndsWith(".cpp", StringComparison.Ordinal)).Content;

  private static string Emitted(string members) => Source(ImportCSharp("using System; public static class C { " + members + " }"));

  private static IrIntrinsic Do(IrIntrinsicOp op, IrType type, params IrExpr[] arguments) => new(op, type, arguments);

  private static IrIntrinsic View(IrLocal of, params IrExpr[] range) => Do(IrIntrinsicOp.ViewOf, IrType.Span(of.Type.Element!), [R(of), .. range]);

  private static IrModule One(string name, IrType result, IrLocal[] parameters, params IrStmt[] body) => new("M", [Function(name, result, parameters, body)]);

  [TestCase("public static void F(int[] a, int[] b) { a.AsSpan().CopyTo(b); }", TestName = "the source of a copy")]
  [TestCase("public static void F(int[] a, int[] b) { a.AsSpan(1, 2).CopyTo(b.AsSpan(1)); }", TestName = "the source of a copy, a part of it")]
  [TestCase("public static bool F(int[] a, int[] b) => a.AsSpan().TryCopyTo(b);", TestName = "the source of a tried copy")]
  [TestCase("public static bool F(int[] a, int[] b) => a.AsSpan().SequenceEqual(b);", TestName = "the first side of a comparison")]
  [TestCase("public static bool F(int[] b, int[] a) => b.AsSpan().SequenceEqual(a.AsSpan(1));", TestName = "the second side of a comparison")]
  [TestCase("public static int[] F(int[] a, int n) => a.AsSpan(n).ToArray();", TestName = "what an array is made of")]
  [TestCase("public static int F(int[] a, int n) => a.AsSpan(n).Length;", TestName = "a length")]
  [TestCase("public static int[] F(int[] a, int n) => a.AsSpan(n).Slice(1).ToArray();", TestName = "a slice of a view")]
  [TestCase("public static int[] F(int[] a, int n) => a.AsMemory(n).ToArray();", TestName = "a memory")]
  [TestCase("public static int[] F(int[] a, int n) => a.AsMemory(n).Span.ToArray();", TestName = "a view of a memory")]
  [TestCase("public static Func<int, int> F(int[] a, int n) { Func<int, int> g = k => new int[] { k, n }.AsSpan(1).ToArray()[0]; return a.AsSpan(n).Length > 0 ? g : null; }", TestName = "a view in a closure")]
  [TestCase("public static int F(int[] a, int n) { var s = 0; while (n > 0) { { s += a.AsSpan(--n).ToArray()[0]; } } return s; }", TestName = "a view in a loop")]
  public void AViewThatIsOnlyRead_IsMadeOfAConstant(string members)
    => Assert.That(Emitted(members), Does.Contain(Constant).And.Contain("std::span<const std::int32_t>").And.Not.Contain(Written));

  [TestCase("public static void F(int[] b, int[] a) { b.AsSpan().CopyTo(a); }", TestName = "the target of a copy")]
  [TestCase("public static bool F(int[] b, int[] a) => b.AsSpan().TryCopyTo(a.AsSpan(1));", TestName = "the target of a tried copy")]
  [TestCase("public static void F(int[] a) { a.AsSpan(1).Fill(4); }", TestName = "a fill")]
  [TestCase("public static void F(int[] a) { a.AsSpan(0, 2).CopyTo(a.AsSpan(1)); }", TestName = "the source is the target")]
  [TestCase("public static int F(int[] a) { Span<int> s = a; s[0] = 3; return s.Slice(1).ToArray()[0]; }", TestName = "a view in a variable")]
  public void AViewThatIsWritten_IsNoConstant(string members) => Assert.That(Emitted(members), Does.Match(@"std::vector<std::int32_t>& a[,)]").And.Not.Contain(Constant));

  [Test]
  public void AViewOfAView_IsWrittenOnce()
    => Assert.That(Emitted("public static bool F(int[] a, int[] b) => a.AsSpan(1).SequenceEqual(b.AsSpan(1));"),
      Does.Contain("ply_view_equal(ply_view_of<std::span<const std::int32_t>>(a, 1), ply_view_of<std::span<const std::int32_t>>(b, 1))"));

  [Test]
  public void AnArrayMadeForACall_StandsInIt()
    => Assert.That(Emitted("static int[] Join(int[] a, int[] b) { var r = new int[a.Length + b.Length]; a.AsSpan().CopyTo(r); b.AsSpan().CopyTo(r.AsSpan(a.Length)); return r; } public static int[] F(int[] a, int[] b) => Join(Join(a, b), new[] { 3 });"),
      Does.Contain(", std::vector<std::int32_t>{3});").And.Not.Contain("[&]"));

  [Test]
  public void ATableThatIsOnlyCopiedFrom_IsAConstant()
    => Assert.That(Emitted("static readonly int[] Table = { 3, 1, 4 }; public static int[] F(int n) => Table.AsSpan(n).ToArray();"), Does.Contain("constexpr std::array<std::int32_t, 3>"));

  [TestCase(IrIntrinsicOp.LoadLittle)]
  [TestCase(IrIntrinsicOp.LoadBig)]
  public void ALoadOfAWord_ReadsItsView(IrIntrinsicOp load) {
    var (a, n) = (L("a", _bytes), L("n", IrType.I32));
    var module = One("F", IrType.U32, [a, n], new IrReturn(Do(load, IrType.U32, View(a, R(n)), I(1))));
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    Assert.That(Source(module), Does.Contain("const std::vector<std::uint8_t>& a"));
  }

  [Test]
  public void AStoreOfAWord_WritesItsView() {
    var a = L("a", _bytes);
    var module = One("F", IrType.Void, [a], new IrExprStmt(Do(IrIntrinsicOp.StoreLittle, IrType.Void, View(a, I(1)), I(0), U(5))));
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    Assert.That(Source(module), Does.Contain("(std::vector<std::uint8_t>& a"));
  }

  [Test, Category("Slow")]
  public void AReinterpretation_IsReadOnlyToItsContainer() {
    var a = L("a", _numbers);
    var module = One("F", _bytes, [a], new IrReturn(Do(IrIntrinsicOp.ViewToArray, _bytes, Do(IrIntrinsicOp.Reinterpret, IrType.Span(IrType.U8), View(a, I(1))))));
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    Assert.That(Source(module), Does.Contain(Constant).And.Contain("ply_view_reinterpret<std::span<const std::uint8_t>>"));
    Assert.That(CompileAndRun(module, CppProfile.Cpp20, "#include \"m.hpp\"\n#include <iostream>\nint main() { for (int b : m::f({7, 258, -1})) std::cout << b << ' '; }\n"), Is.EqualTo("2 1 0 0 255 255 255 255 "));
  }

  [Test]
  public void ASliceOfAVariable_KeepsTheTypeOfTheVariable() {
    var (a, s) = (L("a", _numbers), L("s", _span));
    var module = One("F", _numbers, [a], new IrDeclare(s, View(a)), new IrStore(R(s), I(0), I(8)), new IrReturn(Do(IrIntrinsicOp.ViewToArray, _numbers, Do(IrIntrinsicOp.Slice, _span, R(s), I(1)))));
    Assert.That(Source(module), Does.Contain(Written).And.Contain("ply_view_slice(s, 1)"));
  }

  [Test]
  public void AVolatileView_StaysAsItIs() {
    var a = L("a", _numbers);
    var module = One("F", IrType.I32, [a], new IrReturn(Do(IrIntrinsicOp.ViewLength, IrType.I32, Do(IrIntrinsicOp.ViewOf, _span.Volatile(), R(a)))));
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    Assert.That(Source(module), Does.Contain("std::span<volatile std::int32_t>").And.Contain(Written));
  }

  [Test]
  public void AModuleWithoutSuchAView_IsTheSameOne() {
    var module = ImportCSharp("using System; public static class C { public static int F(int[] a) { a.AsSpan().Fill(1); if (a.Length > 2) { return a[0]; } return 2; } }");
    Assert.That(CppReadViews.Narrow(module), Is.SameAs(module));
  }

  private const string Program = """
    using System;
    public static class Views {
      static readonly int[] Table = { 3, 1, 4, 1, 5 };
      static int Sum(int[] a) { var s = a.Length; foreach (var x in a) s = s * 7 + x; return s; }
      static int[] Join(int[] a, int[] b) { var r = new int[a.Length + b.Length]; a.AsSpan().CopyTo(r); b.AsSpan().CopyTo(r.AsSpan(a.Length)); return r; }
      static int[] Bumped(int[] a) { a[0] += 5; return a; }
      public static int Joined(int n) => Sum(Join(Join(new[] { n, 2 }, new[] { 3 }), Table.AsSpan(1, 2).ToArray()));
      public static int Part(int n) => Sum(Table.AsSpan(n).ToArray());
      public static int Range(int n) => Sum(Table.AsSpan(1, n).ToArray());
      public static int Sliced(int n) => Sum(Table.AsSpan(1).Slice(n).ToArray());
      public static int Memory(int n) => Sum(Table.AsMemory(n).ToArray());
      public static int Length(int n) => Table.AsSpan(n).Length;
      public static int Same(int n) => Table.AsSpan(n, 1).SequenceEqual(Table.AsSpan(1, 1)) ? 1 : 0;
      public static int TooShort(int n) { var b = new int[n + 1]; Table.AsSpan(0, 3).CopyTo(b); return Sum(b); }
      public static int Tried(int n) { var b = new int[n + 1]; return (Table.AsSpan(0, 3).TryCopyTo(b) ? 1000000 : 0) + Sum(b); }
      public static int Overlapping(int n) { var a = Join(Table, Table); a.AsSpan(n, 3).CopyTo(a.AsSpan(1)); return Sum(a); }
      public static int Shared(int n) { var a = new[] { 1, 2, 3 }; var b = a; a[0] = n; var c = b.AsSpan().ToArray(); a[1] = 8; return Sum(c) + Sum(b); }
      public static int Kept(int n) { var a = new[] { 1, 2, 3 }; Span<int> s = a; a[1] = n; return Sum(s.ToArray()); }
      public static int InOrder(int n) { var a = new[] { n, 2 }; return Sum(Join(a.AsSpan().ToArray(), Bumped(a))); }
      public static int Closed(int n) { var a = new[] { n, 2 }; Func<int, int> f = k => { a[1] = k; return Sum(a.AsSpan(1).ToArray()); }; return f(4) + Sum(a.AsSpan().ToArray()); }
    }
    """;

  /// <summary>What .NET 10 gives for the functions of the program from -1 to 6, <c>!</c> for an exception.</summary>
  private const string DotNet = """
    Joined: 82478 84879 87280 89681 92082 94483 96884 99285
    Part: ! 91789 10155 1237 110 12 0 !
    Range: ! 0 8 109 1107 10155 ! !
    Sliced: ! 10155 1237 110 12 0 ! !
    Memory: ! 91789 10155 1237 110 12 0 !
    Length: ! 5 4 3 2 1 0 !
    Same: ! 0 1 0 1 0 ! !
    TooShort: ! ! ! 1187 10710 91777 760088 6144159
    Tried: 0 7 98 1001187 1010710 1091777 1760088 7144159
    Overlapping: ! -1330473654 -1339885574 -1324591204 -1338826733 -1317649913 -1330473654 -1339885574
    Shared: 2036 2134 2232 2330 2428 2526 2624 2722
    Kept: 1074 1081 1088 1095 1102 1109 1116 1123
    InOrder: 9389 9739 10089 10439 10789 11139 11489 11839
    Closed: 106 113 120 127 134 141 148 155
    """;

  /// <summary>Every function with the numbers around the bounds of its views, by the interpreter and by C++.</summary>
  [Test, Category("Slow")]
  public void EveryView_GivesTheValuesOfDotNet([Values] CppStandard standard) {
    var profile = AllProfiles.Single(candidate => candidate.Standard == standard);
    var module = Legalize(ImportCSharp(Program), profile);
    var (calls, interpreted) = (new StringBuilder(), new StringBuilder());
    foreach (var name in DotNet.ReplaceLineEndings("\n").Split('\n').Select(line => line.Split(':')[0])) {
      calls.Append(CultureInfo.InvariantCulture, $"  show(\"{name}\", [](std::int32_t n) {{ return views::{CppNaming.Snake(name)}(n); }});\n");
      interpreted.Append(name).Append(':');
      for (var n = -1; n <= 6; ++n)
        interpreted.Append(' ').Append(Value(module, name, n));
      interpreted.Append('\n');
    }

    var output = CompileAndRun(module, profile, $$"""
      #include "views.hpp"
      #include <exception>
      #include <iostream>

      template <typename F>
      void show(const char* name, F call) {
        std::cout << name << ':';
        for (std::int32_t n = -1; n <= 6; ++n)
          try {
            const auto value = call(n);
            std::cout << ' ' << value;
          } catch (const std::exception&) {
            std::cout << " !";
          }
        std::cout << '\n';
      }

      int main() {
      {{calls}}}
      """, flags: ["-fsanitize=undefined", "-fsanitize-trap=undefined"]);
    Assert.Multiple(() => {
      Assert.That(interpreted.ToString().TrimEnd(), Is.EqualTo(DotNet.ReplaceLineEndings("\n")));
      Assert.That(output.ReplaceLineEndings("\n").TrimEnd(), Is.EqualTo(DotNet.ReplaceLineEndings("\n")));
    });
  }

  private static string Value(IrModule module, string function, int n) {
    try {
      return Convert.ToString(Eval(module, function, n), CultureInfo.InvariantCulture)!;
    } catch (IrTrapException) {
      return "!";
    }
  }

}
