using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using NUnit.Framework;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Cpp.CppTestHarness;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>
/// The parameters and the variables that only look into tables (#4536): the tables stay constants, the places are views
/// of them, and the values are those of the interpreter.
/// </summary>
[TestFixture]
public sealed class CppTableViewTests {

  private const string Looking = """
    using System;
    public static class Looks {
      private static readonly uint[] A = { 7u, 11u, uint.MaxValue };
      private static readonly uint[] B = { 17u, 19u, 23u, 29u };
      private static readonly byte[] Bytes = { 0, 128, 255 };
      private static readonly double[] Reals = { 0.5, -0.0, 1e300 };
      private static readonly int[] None = { };
      private static readonly int[][] Rows = { new[] { 1, 2, 3 }, new[] { 4, 5, 6 } };
      private static readonly int[][][] Deep = { new[] { new[] { 1, 2 }, new[] { 3, 4 } }, new[] { new[] { 5, 6 }, new[] { 7, 8 } } };
      private static uint At(uint[] t, int i) => t[i];
      private static int Four() => 4;
      private static uint Through(uint[] t, int i) => At(t, i) + (uint)t.Length;
      private static int Sum(int[] t) { var s = 0; foreach (var x in t) s = s * 7 + x; return s; }
      private static int Byte(byte[] t, int i) => t[i];
      private static double Real(double[] t, int i) => t[i];
      private static uint Again(uint[] t, int i) => i > 2 ? Again(t, i - 1) + t[i] : t[i];
      private static uint Viewed(uint[] t, int i) { ReadOnlySpan<uint> v = t; return v[i] + new ReadOnlySpan<uint>(t, 1, 2)[0]; }
      private static uint[] Whole(uint[] t) => new ReadOnlySpan<uint>(t).ToArray();
      private static uint Other(uint[] t, int i) { if (i > 1) t = B; return t[i]; }
      public static uint Given(int i) => At(A, i);
      public static uint GivenTwo(int i) => Through(A, i) * 3u + Through(B, i);
      public static int GivenBytes(int i) => Byte(Bytes, i);
      public static long GivenReals(int i) => BitConverter.DoubleToInt64Bits(Real(Reals, i));
      public static uint Recursive(int i) => Again(A, i) + Again(B, i);
      public static uint View(int i) => Viewed(B, i);
      public static uint Copy(int i) { var d = Whole(A); d[0] = 1u; return d[i] + A[0]; }
      public static uint Reassigned(int i) => Other(A, i);
      public static int Loop(int i) => Sum(Rows[1]) + i;
      public static int NoElements(int i) => Sum(None) + i;
      public static int Row(int i) => Sum(Rows[i]);
      public static int RowOfVariable(int i) { var r = Rows[i]; return Sum(r) + r[i]; }
      public static int RowOfRow(int i) { var plane = Deep[i]; return Sum(plane[1]) + plane[0][1] + Four(); }
      public static uint Second(int i) { var p = A; return p[i] ^ p[0] ^ (uint)p.Length; }
      public static uint SecondOfSecond(int i) { var p = A; var q = p; return q[i] ^ p[0]; }
      public static uint Choice(int i) { var t = i > 1 ? A : B; return t[i] + (uint)t.Length; }
      public static uint Changing(int i) { var t = A; if (i > 0) t = B; return t[i]; }
      public static uint ChoiceGiven(int i) => At(i > 1 ? A : B, i);
      private static uint Blend(uint[] t, int i) => t[i];
      public static uint Mixed(int i) => Blend(A, i) + Blend(new uint[] { (uint)i, 2u, 3u }, i);
      public static uint Local(int i) { uint[] t = { 3u, 5u, 9u }; return At(t, i) + At(t, 0); }
    }
    """;

  private const string Kept = """
    using System;
    using System.Collections.Generic;
    public static class Keeps {
      private static readonly uint[] A = { 7u, 11u, 13u };
      private static readonly uint[] B = { 17u, 19u, 23u };
      private static readonly uint[] C = { 3u, 5u, 9u };
      private static readonly uint[] D = { 4u, 6u, 8u };
      private static readonly uint[] E = { 14u, 16u, 18u };
      private static readonly uint[] H = { 34u, 36u, 38u };
      private static readonly uint[] K = { 44u, 46u, 48u };
      private static uint Look(uint[] t, int i) => t[i];
      private static uint[] Same(uint[] t) => t;
      private static uint Set(uint[] t, int i) { t[0] = 5u; return t[i]; }
      private static uint SetThrough(uint[] t, int i) => Set(t, i);
      private static uint Hold(uint[] t, int i) { var kept = new List<uint[]> { t }; return kept[0][i]; }
      private static uint Test(uint[] t, int i) => t == null ? 1u : t[i];
      private static uint Copied(uint[] t, int i) { var d = new uint[3]; Array.Copy(t, 1, d, 0, 2); return d[i]; }
      private static ReadOnlyMemory<uint> Memory(uint[] t) => t;
      private static Func<int, uint> Make(uint[] t) => x => t[x];
      public static uint Returned(int i) => Same(A)[i];
      public static uint Written(int i) => SetThrough(B, i);
      public static uint Stored(int i) => Hold(C, i);
      public static uint Tested(int i) => Test(D, i);
      public static uint OfCopy(int i) => Copied(E, i);
      public static uint OfMemory(int i) => Memory(K).Span[i];
      public static uint Captured(int i) => Make(H)(i);
      public static uint GivenAnother(int i) { uint[] t = { 1u, 2u, 3u }; if (i > 0) t = new uint[] { (uint)i, 5u, 6u }; return Look(t, i); }
      public static uint CapturedVariable(int i) { uint[] t = { 1u, 2u, 3u }; Func<uint> f = () => t[1]; return Look(t, i) + f(); }
      public static uint WrittenVariable(int i) { uint[] t = { 1u, 2u, 3u }; var u = t; u[0] = 9u; return t[i]; }
    }
    """;

  /// <summary>Test design 1, 2 and 5: every place and every kind of read, every index around the bounds.</summary>
  [Test, Category("Slow")]
  public void APlaceThatOnlyLooksIntoTables_IsAView([Values] CppStandard standard) {
    var source = Check(Looking, standard);
    var view = standard == CppStandard.Cpp17 ? "PlySpan" : "std::span";
    Assert.Multiple(() => {
      Assert.That(source, Does.Contain($"static std::uint32_t at({view}<const std::uint32_t> t, std::int32_t i)"));
      Assert.That(source, Does.Contain($"static std::int32_t sum({view}<const std::int32_t> t)"));
      Assert.That(source, Does.Contain($"  {view}<const std::uint32_t> t = "));
      Assert.That(source, Does.Not.Match(@"\n(const )?std::vector<.*> ply_"));
      Assert.That(Regex.Count(source, "\nconstexpr std::array<"), Is.EqualTo(7));
      Assert.That(source, Does.Not.Match(@" p = |& p = "), "a second name of a table is the table");
      if (standard != CppStandard.Cpp17)
        Assert.That(source, Does.Match(@"\bat\(ply_\w_a, i\)").And.Not.Contain("ply_view_of<std::span<const std::uint32_t>>(ply_"));
    });
  }

  /// <summary>Test design 3: any other use of the place keeps the arrays.</summary>
  [Test, Category("Slow")]
  public void APlaceWithAnotherUse_KeepsTheArray([Values] CppStandard standard) {
    var source = Check(Kept, standard);
    Assert.That(source, Does.Not.Contain("constexpr std::array").And.Not.Match(@"(std::span|PlySpan)<const std::uint32_t> t\b"));
  }

  /// <summary>Test design 4: a function others may call keeps its signature, and the module calls a private copy of it.</summary>
  [Test, Category("Slow")]
  public void APublicFunction_HasAPrivateCopyForTables([Values] CppStandard standard) {
    var profile = AllProfiles.Single(candidate => candidate.Standard == standard);
    var module = Legalize(ImportCSharp("""
      public static class Doors {
        private static readonly uint[] A = { 7u, 11u, 13u };
        private static readonly uint[] B = { 17u, 19u, 23u };
        public static uint At(uint[] t, int i) => t[i] * 2u + (uint)t.Length;
        public static uint Both(uint[] t, uint[] x, int i) => At(t, i) + x[i];
        public static uint F(int i) => At(A, i) + At(B, i);
        public static uint G(int i) => Both(A, new uint[] { (uint)i, 5u, 6u }, i);
      }
      """), profile);
    var files = CppEmitter.Emit(module, profile);
    var source = files.Single(file => file.Path.EndsWith(".cpp", StringComparison.Ordinal)).Content;
    Assert.Multiple(() => {
      Assert.That(files.Single(file => file.Path.EndsWith(".hpp", StringComparison.Ordinal)).Content, Does.Contain("std::uint32_t at(const std::vector<std::uint32_t>& t, std::int32_t i);").And.Not.Contain("_tables"));
      Assert.That(source, Does.Contain("static std::uint32_t at_tables(").And.Match(@"static std::uint32_t both_(tables|frames)\("));
      Assert.That(Regex.Count(source, "\nconstexpr std::array<std::uint32_t, 3> "), Is.EqualTo(2));
    });
    Assert.That(CompileAndRun(module, profile, """
      #include "doors.hpp"
      #include <iostream>
      int main() { std::cout << doors::f(1) << ' ' << doors::g(2) << ' ' << doors::at({1u, 2u}, 1) << ' ' << doors::both({1u}, {4u}, 0); }
      """), Is.EqualTo($"{Eval(module, "F", 1)} {Eval(module, "G", 2)} 6 7"));
  }

  /// <summary>Test design 4: a call that gives a function an array of its own goes to the function, one that gives a table to the copy.</summary>
  [Test]
  public void CallsOfOneFunction_AreToldApart() {
    var source = Source(ImportCSharp("""
      public static class Apart {
        private static readonly uint[] A = { 7u, 11u, 13u };
        public static uint At(uint[] t, int i) => t[i];
        public static uint F(uint[] mine, int i) => At(A, i) + At(mine, i);
      }
      """), CppProfile.Cpp20);
    Assert.That(source, Does.Match(@"at_tables\(ply_\w_a, i\) \+ at\(mine, i\)").And.Contain("constexpr std::array<std::uint32_t, 3>"));
  }

  /// <summary>Test design 4: a private function that is given both has a copy for the tables, one that is given only tables has none.</summary>
  [Test]
  public void APrivateFunctionGivenBoth_HasACopyForTables() {
    var source = Source(ImportCSharp("""
      public static class Both {
        private static readonly uint[] A = { 7u, 11u, 13u };
        private static uint At(uint[] t, int i) => t[i];
        private static uint Only(uint[] t, int i) => t[i] + 1u;
        public static uint F(uint[] mine, int i) => At(A, i) + At(mine, i) + Only(A, i);
      }
      """), CppProfile.Cpp20);
    Assert.That(source, Does.Match(@"at_tables\(ply_\w_a, i\) \+ at\(mine, i\)\) \+ only\(ply_\w_a, i\)").And.Contain("constexpr std::array<std::uint32_t, 3>").And.Not.Contain("only_tables"));
  }

  /// <summary>Test design 4: a private method has the view in its class, one of the interface of its class keeps the array.</summary>
  [TestCase("private", true)]
  [TestCase("public", false)]
  [Category("Slow")]
  public void AMethod_LooksIntoATableWhereItIsPrivate(string visibility, bool isTable) {
    var module = Legalize(ImportCSharp($$"""
      public sealed class Box {
        private readonly int _more;
        public Box(int more) => _more = more;
        {{visibility}} int At(int[] t, int i) => t[i] + _more;
        public int Get(int i) { int[] t = { 7, 11, 13 }; return At(t, i); }
      }
      public static class Boxes { public static int F(int i) => new Box(i).Get(i); }
      """), CppProfile.Cpp20);
    var files = CppEmitter.Emit(module, CppProfile.Cpp20);
    var (header, source) = (files.Single(file => file.Path.EndsWith(".hpp", StringComparison.Ordinal)), files.Single(file => file.Path.EndsWith(".cpp", StringComparison.Ordinal)));
    Assert.That(header.Content.Contains("at(std::span<const std::int32_t> t, ", StringComparison.Ordinal), Is.EqualTo(isTable), header.Content);
    Assert.That(source.Content.Contains("constexpr std::array<std::int32_t, 3> t = ", StringComparison.Ordinal), Is.EqualTo(isTable), source.Content);
    Assert.That(CompileAndRun(module, CppProfile.Cpp20, $"#include \"{header.Path}\"\n#include <iostream>\nint main() {{ std::cout << {Regex.Match(header.Content, @"namespace (\w+)").Groups[1].Value}::f(1); }}\n"), Is.EqualTo("12"));
  }

  /// <summary>Test design 4: what runs after the call, or is called through a value, keeps the array.</summary>
  [TestCase("private static System.Collections.Generic.IEnumerable<int> Each(int[] t) { foreach (var x in t) yield return x; } public static int F(int i) { foreach (var x in Each(A)) i = i * 3 + x; return i; }")]
  [TestCase("private static async System.Threading.Tasks.Task<int> One() => 1; private static async System.Threading.Tasks.Task<int> Late(int[] t) { var x = await One(); return t[x]; } public static async System.Threading.Tasks.Task<int> F(int i) => await Late(A) + i;")]
  [TestCase("private static int First(int[] t) => t[0]; public static int F(int i) { System.Func<int[], int> f = First; return f(A) + First(A) + i; }")]
  public void AFunctionThatRunsLaterOrIsAValue_KeepsTheArray(string members)
    => Assert.That(Source(ImportCSharp($"public static class Later {{ private static readonly int[] A = {{ 7, 11, 13 }}; {members} }}"), CppProfile.Cpp20), Does.Not.Contain("constexpr std::array"));

  /// <summary>Test design 1, 2, 3 and 6: a variable that names a list of numbers, as JavaScript has it.</summary>
  [TestCase("element", true)]
  [TestCase("count", true)]
  [TestCase("view", true)]
  [TestCase("part", true)]
  [TestCase("changing", true)]
  [TestCase("added", false)]
  [TestCase("null", false)]
  [TestCase("unset", false)]
  [TestCase("walked", false)]
  [TestCase("memory", true)]
  [Category("Slow")]
  public void AVariableOfAList_IsTheTableItNames(string use, bool isTable) {
    var type = IrType.List(IrType.I32);
    var table = new IrGlobal("table", type, new IrCollection(IrCollectionOp.ListOf, type, [I(3), I(5), I(8)]));
    var (list, element, array) = (L("list", type), L("element", IrType.I32), IrType.Array(IrType.I32));
    var given = new IrGlobalRef(table);
    IrExpr Get(int at) => new IrCollection(IrCollectionOp.ListGet, IrType.I32, [R(list), I(at)]);
    IrStmt[] body = use switch {
      "count" => [new IrDeclare(list, given), new IrReturn(new IrCollection(IrCollectionOp.ListCount, IrType.I32, [R(list)]))],
      "changing" => [new IrDeclare(list, given), new IrAssign(list, new IrGlobalRef(table)), new IrReturn(Get(1))],
      "added" => [new IrDeclare(list, given), new IrExprStmt(new IrCollection(IrCollectionOp.ListAdd, IrType.Void, [R(list), I(9)])), new IrReturn(Get(1))],
      "null" => [new IrDeclare(list, new IrNull(type)), new IrAssign(list, given), new IrReturn(Get(1))],
      "unset" => [new IrDeclare(L("other", type), given), new IrDeclare(list, null), new IrAssign(list, given), new IrReturn(Get(1))],
      "walked" => [new IrDeclare(list, given), new IrForEachCollection(R(list), EnumerationMode.Checked, element, null, new IrBlock([new IrReturn(R(element))])), new IrReturn(I(0))],
      _ => [new IrDeclare(list, given), new IrReturn(Get(1))]
    };
    if (use is "view" or "part" or "memory") {
      var numbers = new IrGlobal("numbers", array, new IrIntrinsic(IrIntrinsicOp.ArrayOf, array, [I(3), I(5), I(8)]));
      var (held, whole) = (L("held", array), use == "memory" ? IrType.ReadOnlyMemory(IrType.I32) : IrType.ReadOnlySpan(IrType.I32));
      (table, body) = (numbers, [
        new IrDeclare(held, new IrGlobalRef(numbers)),
        new IrAssign(held, new IrGlobalRef(numbers)),
        new IrReturn(new IrIntrinsic(IrIntrinsicOp.ViewLength, IrType.I32, [new IrIntrinsic(IrIntrinsicOp.ViewOf, whole, use == "part" ? [R(held), I(1)] : [R(held)])]))
      ]);
    }

    var module = new IrModule("Named", [Function("f", IrType.I32, [], body)]) { Globals = [table] };
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var source = Source(module, CppProfile.Cpp20);
    Assert.That(source.Contains("\nconstexpr std::array<std::int32_t, 3> ", StringComparison.Ordinal), Is.EqualTo(isTable), source);
    if (use != "unset")
      Assert.That(CompileAndRun(module, CppProfile.Cpp20, "#include \"named.hpp\"\n#include <iostream>\nint main() { std::cout << named::f(); }\n"),
        Is.EqualTo(Convert.ToString(Eval(module, "f"), CultureInfo.InvariantCulture)));
  }

  /// <summary>Test design 1, 3 and 4: a global and a static field, whose type the header declares, given to a function, a static method and a variable.</summary>
  [TestCase("global", "function", true)]
  [TestCase("global", "method", true)]
  [TestCase("global", "variable", true)]
  [TestCase("field", "function", false)]
  [TestCase("field", "variable", false)]
  [Category("Slow")]
  public void ATableOfTheModule_IsGivenToAPlace(string given, string place, bool isTable) {
    var array = IrType.Array(IrType.I32);
    var table = new IrGlobal("Numbers", array, new IrIntrinsic(IrIntrinsicOp.ArrayOf, array, [I(4), I(5), I(6)]));
    var (t, i, u, v) = (L("t", array), L("i", IrType.I32), L("u", array), L("v", array));
    var at = Function("at", IrType.I32, [t, i], new IrReturn(new IrArrayLoad(R(t), R(i)))) with { IsPublic = false };
    var box = new IrClassType("Box");
    box.Define([]);
    var method = new IrMethod("at", "at", true) { Visibility = IrVisibility.Private };
    box.DefineMembers([], place == "method" ? [method] : [], [], given == "field" ? [table] : []);
    IrExpr[] arguments = [new IrGlobalRef(table), I(2)];
    var f = Function("f", IrType.I32, [], place == "variable"
      ? [new IrDeclare(u, arguments[0]), new IrDeclare(v, R(u)), new IrReturn(Bin(IrBinaryOp.Add, new IrArrayLoad(R(u), I(0)), new IrArrayLoad(R(v), I(1))))]
      : [new IrReturn(place == "method" ? new IrMethodCall(IrType.I32, method, null, arguments) : new IrCall("at", IrType.I32, arguments))]);
    var module = new IrModule("Given", place == "variable" ? [f] : [at, f]) { Globals = [table], Types = [box] };
    Assert.That(IrVerifier.Verify(module), Is.Empty);

    var source = Source(module, CppProfile.Cpp20);
    Assert.That(source.Contains("constexpr std::array<std::int32_t, 3> ", StringComparison.Ordinal), Is.EqualTo(isTable), source);
    if (place != "method")
      Assert.That(CompileAndRun(module, CppProfile.Cpp20, "#include \"given.hpp\"\n#include <iostream>\nint main() { std::cout << given::f(); }\n"), Is.EqualTo(place == "variable" ? "9" : "6"));
  }

  /// <summary>A module without a table is left as it is.</summary>
  [Test]
  public void AModuleWithoutATable_IsTheSame() {
    var module = ImportCSharp("public static class Bare { private static int At(int[] t, int i) => t[i]; public static int F(int i) { int[] t = { i, 2 }; return At(t, 0); } }");
    Assert.That(CppTableCopies.Run(module), Is.SameAs(module));
  }

  private static string Source(IrModule module, CppProfile profile) => CppEmitter.Emit(module, profile).Single(file => file.Path.EndsWith(".cpp", StringComparison.Ordinal)).Content;

  /// <summary>Calls every public function of a source with the indices around the bounds of its tables, and gives the C++.</summary>
  private static string Check(string text, CppStandard standard) {
    var profile = AllProfiles.Single(candidate => candidate.Standard == standard);
    var module = Legalize(ImportCSharp(text), profile);
    var name = Regex.Match(text, @"static class (\w+)").Groups[1].Value.ToLowerInvariant();
    var calls = new StringBuilder();
    var expected = new List<string>();
    foreach (var function in module.Functions.Where(function => function.IsPublic))
      for (var index = -1; index <= 4; ++index) {
        calls.Append(CultureInfo.InvariantCulture, $"  show([] {{ return {name}::{Regex.Replace(function.Name, "(?<=[a-z])(?=[A-Z])", "_").ToLowerInvariant()}({index}); }});\n");
        expected.Add(Value(module, function.Name, index));
      }

    var output = CompileAndRun(module, profile, $$"""
      #include "{{name}}.hpp"
      #include <iostream>
      #include <stdexcept>

      template <typename F>
      void show(F call) {
        try {
          std::cout << +call() << std::endl;
        } catch (const std::out_of_range&) {
          std::cout << "out of range" << std::endl;
        }
      }

      int main() {
      {{calls}}}
      """, flags: ["-fsanitize=undefined", "-fsanitize-trap=undefined"]);
    Assert.That(output.ReplaceLineEndings("\n").Split('\n', StringSplitOptions.RemoveEmptyEntries), Is.EqualTo(expected));
    return Source(module, profile);
  }

  private static string Value(IrModule module, string function, int index) {
    try {
      return Convert.ToString(Eval(module, function, index), CultureInfo.InvariantCulture)!;
    } catch (IrTrapException) {
      return "out of range";
    }
  }

}
