using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;
using static Polypiler.Tests.Backends.Cpp.CppTestHarness;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>
/// Parameters passed by <c>ref</c>, <c>out</c> and <c>in</c> are references of C++ (#3518): the place itself is the
/// argument, two references may name one place, and no reference outlives what holds its place.
/// </summary>
[TestFixture]
public sealed class CppReferenceTests {

  private static string Emitted(IrModule module)
    => CppEmitter.Emit(Legalize(module, CppProfile.Cpp20)).Single(file => file.Path.EndsWith(".cpp", StringComparison.Ordinal)).Content;

  private static string Emitted(string members) => Emitted(ImportCSharp("public static class C { " + members + " }"));

  private const string Next = " static int Next(ref int x) { x = x * 2 + 1; if (x > 1000) x = 0; return x; }";

  private const string Box = "public sealed class Box { public int Value; public int[] Data; public Box Next; public Box(int value) { Value = value; Data = new int[] { value, 2 }; } } ";

  private const string Fill = " static void Fill(ref int x, int k) { x = k; if (k > 100) Fill(ref x, k - 1); }";

  [TestCase("public static int F(int k) { var x = k; Fill(ref x, 3); return x; }" + Fill, "void fill(std::int32_t& x, std::int32_t k) {", TestName = "a parameter that is written")]
  [TestCase("public static int F(int k) { var x = k; Fill(ref x, 3); return x; }" + Fill, "  fill(x, 3);\n", TestName = "a variable")]
  [TestCase("public static int F(int k) { var x = k; Fill(ref x, 3); return x; }" + Fill, "    fill(x, ", TestName = "a reference passed on")]
  [TestCase("public static int F(int k) { var a = new int[k]; Fill(ref a[1], 3); return a[1]; }" + Fill, "  fill(ply_at(a, 1), 3);\n", TestName = "an element")]
  [TestCase("static int _g; public static int F(int k) { Fill(ref _g, k); return _g; }" + Fill, "  fill(ply_g_g, k);\n", TestName = "a global")]
  [TestCase("public static int F(int k) { Set(out var x, k); return x; } static void Set(out int x, int k) { x = k; if (k > 100) Set(out x, k - 1); }", "void set(std::int32_t& x, std::int32_t k) {", TestName = "a result")]
  [TestCase("public static int F(int k) { return Sum(in k, 9); } static int Sum(in int x, int k) => k > 0 ? Sum(in x, k - 1) + x : x;", "std::int32_t sum(const std::int32_t& x, std::int32_t k) {", TestName = "a parameter that is only read")]
  public void AReference_IsOneOfCpp(string members, string expected) => Assert.That(Emitted(members), Does.Contain(expected));

  [Test]
  public void AVariableReadBesideACallThatWritesIt_IsReadFirst() => Assert.Multiple(() => {
    Assert.That(Emitted("public static int F(int k) { var x = k; return x + Next(ref x); }" + Next), Does.Contain("held_1 = x;"));
    Assert.That(Emitted("public static int F(int k) { var x = k; return Next(ref x) + x; }" + Next), Does.Contain("held_1 = next(x);"));
    Assert.That(Emitted("public static int F(int k) { var x = k; var y = k; return y + Next(ref x); }" + Next), Does.Not.Contain("held_"));
  });

  [Test]
  public void AnElementBoundInFrontOfACallThatWrites_IsBoundFirst()
    => Assert.That(Emitted("public static int F(int k) { var a = new int[] { 1, 2, 3 }; var i = 0; Both(ref a[i], ref a[Next(ref i)]); return a[0] + a[1] + i; } static void Both(ref int a, ref int b) { a += 10; b += 100; a -= b; if (a > 1000) Both(ref b, ref a); }" + Next),
      Does.Contain("std::int32_t& held_1 = ply_at(a, i);").And.Contain("both(held_1, ply_at(a, next(i)));"));

  private const string Store = "public sealed class Store { public int[] Data = new int[] { 1, 2 }; } ";

  /// <summary>#3527: an array in a field another operand gives another one is the one of its turn; a write of elements holds nothing.</summary>
  [Category("Slow")]
  [TestCase("static int Other() { _store.Data = new int[] { 7, 8, 9 }; return 1; }", 5, true, TestName = "a field that is replaced")]
  [TestCase("static int Other() { _store.Data[1] += 4; return 1; }", 9, false, TestName = "a field whose elements are written")]
  public void AnArrayBesideACall_IsTheOneOfItsTurn(string other, int expected, bool isHeld) {
    var module = ImportCSharp(Store + "public static class C { static Store _store = new Store(); " + other + " public static int F(int k) { _store.Data = new int[] { k, 5 }; return _store.Data[Other()]; } }");
    Assert.That(Emitted(module), isHeld ? Does.Contain("held_") : Does.Not.Contain("held_"));
    Assert.That(Eval(module, "F", 3), Is.EqualTo(expected));
    Compare(module, CppProfile.Cpp20, [new("F", [3])], [$"{expected}"], _memory);
  }

  private static IrModule Listed(IrType type, IrExpr container, IrLocal holder) {
    var reference = L("x", type) with { Mode = IrLocalMode.Ref };
    IrExpr place = holder.Type.IsList ? new IrCollection(IrCollectionOp.ListGet, type, [container, I(0)]) : new IrArrayLoad(container, I(0));
    return new("M", [
      new("Set", false, IrType.Void, [reference], [], Block(new IrRefStore(reference, new IrConst(type, 1)))),
      Function("F", IrType.Void, [holder], new IrExprStmt(new IrCall("Set", IrType.Void, [new IrRef(place)])))
    ]);
  }

  [Test]
  public void APlaceNoReferenceOfCppNames_IsRefused() {
    var (list, bits) = (L("l", IrType.List(IrType.I32)), L("b", IrType.Array(IrType.Bool)));
    Assert.Multiple(() => {
      Assert.That(CppEmitter.Check(Listed(IrType.I32, R(list), list)).Select(problem => $"{problem.Code}: {problem.Message} ({problem.Cause})"),
        Is.EqualTo(new[] { "PLY1450: construct 'reference to an element of a list' cannot be emitted as C++ (function F)" }));
      Assert.That(CppEmitter.Check(Listed(IrType.Bool, R(bits), bits)).Select(problem => problem.Message), Is.EqualTo(new[] { "construct 'reference to an element of an array of bool' cannot be emitted as C++" }));
    });
  }

  /// <summary>What a call may take away from under a reference, and what a pass of the backend would otherwise know of a variable.</summary>
  private const string Program = "using System; using System.Collections.Generic; public struct Pair { public int X; public int[] D; public Pair(int x, int[] d) { X = x; D = d; } } " + Box + "public sealed class Store { public int[] Data = new int[] { 1, 2 }; } public static class C {" + Next + """
      static Store _store = new Store();
      static Box _box = new Box(1);
      static void Swap(ref int x, ref int[] a) { a = new int[] { 7, 8, 9 }; x += 5; a[0] += x; }
      static void Drop(ref int x, ref Box b) { b = new Box(40); x += 5; b.Value += x; }
      static void Replace(ref int x) { _store.Data = new int[] { 70, 80 }; x += 5; _store.Data[0] += x; }
      static void Lose(ref int x) { _box = new Box(3); x += 5; _box.Value += x; }
      static int Both(int[] a, ref int[] b) { b = new int[] { 5 }; b[0] += a[0]; return a[0] * 10 + b[0]; }
      static int Length(string s, ref string t) { t = t + "a text that is longer than fifteen"; return s.Length; }
      static int Seen(ref int[] a) { return Whole(a); }
      static int Whole(int[] a) { _store.Data = new int[] { 4, 4, 4 }; return a.Length + a[0]; }
      static void Add(ref int x, ref int y) { x += y; y += x; }
      static bool Take(int[] a, ref int at, out int value) { value = 0; if (at >= a.Length) return false; value = a[at]; at++; return true; }
      static int[] Make(int k) => new int[] { k, 1 };
      static void Null(ref int[] a, int k) { if (k > 1) a = null; }
      static void Lost(ref Box b, int k) { if (k > 1) b = null; }
      static int Written(in int[] a, int k) { a[0] = k; return a[0]; }
      static void Grown(int[] a, int k) { Swap(ref k, ref a); _box.Value = a[0] + k; }
      static int _total;
      static string[] _names = new string[] { "a" };
      static void Empty(ref int x, ref int[] a) { a = null; x += 5; }
      static int First(int[] a, int b) => a[0] * 10 + b;
      static int Other(ref int[] a) { a = new int[] { 9 }; return 1; }
      static int Turn(ref int[] a) => First(a, Other(ref a)) * 100 + a[0];
      static int Read(ref int[] a, ref int at) => First(a, Next(ref at)) + at;
      static int Counted(string s) { _total += 1; return s.Length + _total; }
      static int Renamed(string s) { _names[0] = "a name that is longer than fifteen"; return s.Length; }
      static int Named(ref string s) => Counted(s) * 100 + Renamed(s);
      static int Walk(ref Box b, int k) { var s = 0; while (_box != null && k > 0) { s += _box.Value; --k; b = b.Next; } return s; }
      static bool IsGone(ref Box b, int k) { if (k > 1) b = null; return b == null; }
      static int One(ref int k) { k += 1; return 1; }
      static List<int> _list = new List<int>();
      static int Listed() { _list = new List<int>(); _list.Add(9); return 1; }
      static int Head(List<int> l, int b) => l[0] * 10 + b;
      static void Fresh(ref int x, ref List<int> l) { l = new List<int>(); l.Add(6); x += 5; }
      public static int GlobalList(int k) { _list = new List<int>(); _list.Add(k); return Head(_list, Listed()) * 100 + _list[0]; }
      public static int GlobalLent(int k) { _list = new List<int>(); _list.Add(k); var x = k; Fresh(ref x, ref _list); return _list[0] * 10 + x; }
      static int Beside(ref List<int> l) => Head(l, Listed()) * 10 + l[0];
      static int Called(ref int[] a, Func<int> f) => First(a, f()) * 100 + a[0];
      static void Longer(ref int[] a, int k) { a = new int[] { k, k, 7 }; }
      public static int GlobalBeside(int k) { _list = new List<int>(); _list.Add(k); return Beside(ref _list); }
      public static int Closure(int k) { var a = new int[] { k }; return Called(ref a, () => { a = new int[] { 9 }; return 1; }); }
      public static int Jagged(int k) { var a = new int[][] { new int[] { k, 1 } }; Next(ref a[0][1]); return a[0][1] * 10 + a[0][0]; }
      public static int StructArray(int k) { var p = new Pair(k, new int[] { k }); var q = p; Longer(ref p.D, k); return p.D.Length * 10 + q.D.Length; }
      public static int StructsInTurn(int k) { _total = 0; var p = new Pair[] { new Pair(k, new int[] { k }), new Pair(3, new int[] { 3 }), new Pair(4, new int[] { 4 }) }; Add(ref p[_total].X, ref p[Counted("a") - 1].X); return p[0].X * 100 + p[1].X; }
      public static int HeldArray(int k) { var a = new int[] { k }; var old = a; var b = new int[] { 2, 3 }; Add(ref a[0], ref b[Other(ref a)]); return old[0] * 100 + b[1] * 10 + a[0]; }
      public static int Emptied(int k) { var a = new int[] { k }; var old = a; Empty(ref a[0], ref a); return old[0] + (a == null ? 100 : 0); }
      public static int Turned(int k) { var a = new int[] { k }; return Turn(ref a); }
      public static int Cursor(int k) { var a = new int[] { k }; var at = 1; return Read(ref a, ref at); }
      public static int Name(int k) { _total = k; _names[0] = "b" + k; return Named(ref _names[0]); }
      public static int Walked(int k) { _box = new Box(k); _box.Next = new Box(k + 1); return Walk(ref _box, 5); }
      public static int Gone(int k) { var b = new Box(k); return IsGone(ref b, k) ? 1 : 2; }
      public static int Struct(int k) { var p = new Pair(k, new int[] { k, 2 }); Next(ref p.X); Next(ref p.D[1]); return p.X * 100 + p.D[1]; }
      public static int Structs(int k) { var p = new Pair[] { new Pair(k, new int[] { k, 2 }), new Pair(3, new int[] { 3 }) }; var n = 0; Add(ref p[0].X, ref p[One(ref n)].X); return p[0].X * 100 + p[1].X + n; }
      public static int Lists(int k) { var l = new List<int[]>(); l.Add(new int[] { k, 1 }); Next(ref l[0][1]); return l[0][1] * 10 + l[0][0]; }
      public static int Element(int k) { var a = new int[] { k, 1 }; var old = a; Swap(ref a[0], ref a); return a[0] * 100 + old[0] + a.Length; }
      public static int ElementOnly(int k) { var a = new int[] { k, 1 }; Swap(ref a[0], ref a); return a[0] * 100 + a.Length; }
      public static int Field(int k) { var b = new Box(k); Drop(ref b.Value, ref b); return b.Value; }
      public static int Inner(int k) { var b = new Box(k); b.Next = new Box(k + 1); Drop(ref b.Next.Value, ref b.Next); return b.Next.Value + b.Value; }
      public static int Global(int k) { _store.Data = new int[] { k, 2 }; Replace(ref _store.Data[1]); return _store.Data[0]; }
      public static int GlobalBox(int k) { _box = new Box(k); Lose(ref _box.Value); return _box.Value; }
      public static int GlobalElement(int k) { _box = new Box(k); Lose(ref _box.Data[1]); return _box.Value; }
      public static int Lent(int k) { var a = new int[] { k }; return Both(a, ref a) * 100 + a[0]; }
      public static int Text(int k) { var s = "b" + k; return Length(s, ref s) * 100 + s.Length; }
      public static int Shown(int k) { _store.Data = new int[] { k, 1 }; return Seen(ref _store.Data) * 10 + _store.Data.Length; }
      public static int Same(int k) { var x = k; Add(ref x, ref x); return x; }
      public static int Taken(int k) { var at = k; var a = new int[] { 3, 4, 5 }; var s = 0; while (Take(a, ref at, out var v)) s = s * 10 + v; return s; }
      public static int New(int k) { Next(ref Make(k)[1]); return Next(ref Make(k)[0]); }
      public static int NewOutside(int k) => Next(ref Make(k)[k]);
      public static int Later(int k) { _store.Data = new int[] { k, 1 }; Add(ref _store.Data[1], ref _store.Data[Whole(_store.Data) - k - 1]); return _store.Data[0] * 10 + _store.Data[1]; }
      public static int Order(int k) { _store.Data = new int[] { k, 1 }; try { Add(ref _store.Data[-1], ref _store.Data[Whole(_store.Data)]); } catch (System.Exception) { } return _store.Data.Length; }
      public static int Nulled(int k) { var a = new int[] { 1 }; if (a.Length > 0) Null(ref a, k); return a.Length; }
      public static int NulledBox(int k) { var b = new Box(4); b.Value = 5; Lost(ref b, k); return b.Value; }
      public static int ReadOnly(int k) { var a = new int[] { 1 }; return Written(in a, k) * 10 + a[0]; }
      public static int Kept(int k) { var a = new int[] { k }; Grown(a, k); return _box.Value * 10 + a[0]; }
      public static int Table(int k) { var a = new int[] { 5, 6, 7 }; Next(ref a[1]); return a[1] + k; }
      public static int Loop(int k) { var s = 0; for (var i = 0; i < 6; ++i) { s += i; if (s > k) Next(ref i); } return s; }
      public static int Each(int k) { var a = new int[] { 1, k }; var s = 0; for (var i = 0; i < a.Length; ++i) { var x = a[i]; Next(ref x); s += x; if (i == 0) Null(ref a, k - 5); } return s; }
    }
    """;

  /// <summary>What a call gives: its value, or the message C++ throws the trap with.</summary>
  private static string Expected(IrModule module, PrototypeCall call) {
    try {
      return Convert.ToString(Eval(module, call.Method, [.. call.FreshArguments()!]), CultureInfo.InvariantCulture)!;
    } catch (IrTrapException exception) {
      return exception.Trap == IrTrap.NullReference ? "null reference" : "index out of range";
    }
  }

  private static void Compare(IrModule module, CppProfile profile, IReadOnlyList<PrototypeCall> calls, IReadOnlyList<string> expected, params string[] flags) {
    var legal = Legalize(module, profile);
    var header = CppEmitter.Emit(legal, profile).Single(file => file.Path.EndsWith(".hpp", StringComparison.Ordinal));
    var space = header.Path[..^4];
    var prints = calls.Select(call => $"  show([] {{ std::cout << {space}::{Named(header.Content, call.Method)}({string.Join(", ", call.Arguments)}); }});\n");
    var output = CompileAndRun(legal, profile, $$"""
      #include "{{header.Path}}"
      #include <iostream>
      // Objects that hold each other are never freed: that is the form of an object here, no fault of a reference.
      extern "C" const char* __asan_default_options() { return "detect_leaks=0"; }
      template <typename F> void show(F f) {
        try { f(); } catch (const std::exception& e) { std::cout << e.what(); }
        std::cout << '\n';
      }
      int main() {
      {{string.Concat(prints)}}}
      """, flags: flags);
    Assert.That(output.TrimEnd().ReplaceLineEndings("\n").Split('\n').Zip(calls, (value, call) => $"{call.Method}({string.Join(", ", call.Arguments)}): {value}"),
      Is.EqualTo(expected.Zip(calls, (value, call) => $"{call.Method}({string.Join(", ", call.Arguments)}): {value}")));
  }

  /// <summary>The name of an exported function in the header, whatever case and suffix the backend gave it.</summary>
  private static string Named(string header, string method) => Regex.Matches(header, @"(\w+)\(").Select(match => match.Groups[1].Value)
    .First(name => name.Replace("_", "", StringComparison.Ordinal).Equals(method, StringComparison.OrdinalIgnoreCase));

  private static readonly string[] _memory = OperatingSystem.IsLinux() ? ["-fsanitize=address,undefined", "-fno-sanitize-recover=all"] : [];

  [Test, Category("Slow")]
  public void WhatACallTakesAway_LivesUntilItReturns([Values(0, 1, 2)] int standard) {
    var module = ImportCSharp(Program);
    var calls = module.Functions.Where(function => function.IsPublic && function.Parameters is [{ Name: "k" }]).SelectMany(function => new[] { 0, 1, 2, 5 }.Select(k => new PrototypeCall(function.Name, [k]))).ToList();
    Assert.That(calls, Has.Count.GreaterThan(80));
    Compare(module, AllProfiles[standard], calls, [.. calls.Select(call => Expected(module, call))], _memory);
  }

  [Test, Category("Slow")]
  public void EveryPlace_GivesWhatTheInterpreterGives([Values(0, 1, 2)] int standard) {
    var module = ImportCSharp(GoReferenceCases.Source);
    Compare(module, AllProfiles[standard], GoReferenceCases.Calls, [.. GoReferenceCases.Calls.Select(call => Expected(module, call))], _memory);
  }

  [Test, Category("Slow")]
  public void StructsAndTextsThatMayBeNull_GiveWhatTheInterpreterGives([Values(0, 1, 2)] int standard) {
    var module = GoReferenceCases.Module;
    Compare(module, AllProfiles[standard], [.. GoReferenceCases.ModuleCalls, .. GoReferenceCases.HoledCalls.Select(call => call.Call)],
      [.. GoReferenceCases.ModuleCalls.Select(call => Expected(module, call)), .. GoReferenceCases.HoledCalls.Select(call => call.Value)], _memory);
  }

}
