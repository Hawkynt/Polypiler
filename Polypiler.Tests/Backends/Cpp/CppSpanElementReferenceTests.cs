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
/// Elements of views passed by <c>ref</c>, <c>out</c> and <c>in</c> (#4504): the argument is the element itself, and
/// the array behind the view lives until the call has returned.
/// </summary>
[TestFixture]
public sealed class CppSpanElementReferenceTests {

  private const string Helpers = """
    sealed class Store { public int[] Data = new int[] { 1, 2 }; }
    static Store _store = new Store();
    static int[] Make(int k) => new int[] { k, 1 };
    static void Mix(ref int x, ref int y) { x += y; y ^= x * 8; if (x > 100000) Mix(ref y, ref x); }
    static void Set(out int x, int k) { x = k; if (k > 100) Set(out x, k - 1); }
    static int Peek(in int x, int k) => k > 0 ? Peek(in x, k - 1) + x : x;
    static int Lose(ref int x) { _store.Data = new int[] { 70, 80 }; x += 5; _store.Data[0] += x; return x; }
    static int Swap(ref int x, ref int[] a) { a = new int[] { 7, 8, 9 }; x += 5; a[0] += x; return x; }
    static int Next(ref int x) { x = x * 2 + 1; if (x > 1000) x = 0; return x; }
    static int Fresh() { _store.Data = new int[] { 30, 40 }; return 1; }
    static void Fill(Span<int> s, int k) { Set(out s[0], k); Mix(ref s[0], ref s[1]); }

    """;

  private const string Program = Helpers + """
    sealed class Keeper {
      public int[] Data = new int[] { 1, 2 };
      int Lose(ref int x) { Data = new int[] { 70, 80 }; x += 5; Data[0] += x; return x; }
      public int Own() => Lose(ref Data.AsSpan()[1]) + Data[0];
    }
    public static int Words(int k) { Span<int> s = stackalloc int[3]; s[0] = k; s[1] = 3; Mix(ref s[0], ref s[1]); Mix(ref s[1], ref s[2]); return s[0] ^ s[1] ^ s[2]; }
    public static int Same(int k) { Span<int> s = new int[] { k, 2 }; Mix(ref s[1], ref s[1]); return s[1]; }
    public static int Shared(int k) { var a = new int[] { k, 2, 3 }; var s = a.AsSpan(1); Mix(ref s[0], ref a[1]); Mix(ref a[0], ref s[1]); return a[0] * 100 + a[1] * 10 + a[2]; }
    public static int Modes(int k) { Span<int> s = new int[2]; Set(out s[1], k); return Peek(in s[1], 2) * 10 + s[0]; }
    public static int Given(int k) { var a = new int[] { 1, 2, 3 }; Fill(a, k); Fill(a.AsSpan(1), k); return a[0] * 100 + a[1] * 10 + a[2]; }
    public static int GlobalView(int k) { _store.Data = new int[] { k, 2 }; var old = _store.Data; return Lose(ref _store.Data.AsSpan()[0]) * 100 + old[0] * 10 + _store.Data[0]; }
    public static int GlobalAlone(int k) { _store.Data = new int[] { k, 2 }; return Lose(ref _store.Data.AsSpan(1)[0]) * 100 + _store.Data[0]; }
    public static int GlobalLocal(int k) { _store.Data = new int[] { k, 2 }; var s = _store.Data.AsSpan(); return Lose(ref s[0]) * 100 + s[0] * 10 + _store.Data[0]; }
    public static int LocalView(int k) { var a = new int[] { k, 2 }; return Swap(ref a.AsSpan()[1], ref a) * 100 + a[0]; }
    public static int MadeView(int k) => Next(ref Make(k).AsSpan()[0]);
    public static int MadeTwice(int k) { var i = 0; Mix(ref Make(k).AsSpan()[i], ref Make(3).AsSpan()[Next(ref i)]); return i; }
    public static int InTurn(int k) { Span<int> s = new int[] { k, 2, 3, 4 }; var i = 0; Mix(ref s[i], ref s[Next(ref i)]); return s[0] * 100 + s[1] * 10 + i; }
    public static int InTurnView(int k) { _store.Data = new int[] { k, 2 }; var old = _store.Data; Mix(ref _store.Data.AsSpan()[0], ref _store.Data.AsSpan()[Fresh()]); return old[0] * 1000 + old[1] * 100 + _store.Data[0] + _store.Data[1]; }
    public static int Method(int k) { var s = new Keeper(); s.Data[1] = k; return s.Own(); }
    public static int Outside(int k) { Span<int> s = new int[2]; Set(out s[k], 7); return s[0] * 10 + s[1]; }
    public static int Below(int k) { Span<int> s = new int[2]; Set(out s[k - 1], 7); return s[0] * 10 + s[1]; }
    """;

  private static IrModule Import(string members) => ImportCSharp("using System; public static class C {\n" + members + "\n}");

  private static string Emitted(string members)
    => CppEmitter.Emit(Legalize(Import(Helpers + members), CppProfile.Cpp20)).Single(file => file.Path.EndsWith(".cpp", StringComparison.Ordinal)).Content;

  [TestCase("public static int F(int k) { Span<int> s = new int[k]; Mix(ref s[0], ref s[1]); return s[0]; }", "  mix(ply_at(s, 0), ply_at(s, 1));\n", TestName = "two elements")]
  [TestCase("public static int F(int k) { Span<int> s = new int[k]; Set(out s[1], k); return s[1]; }", "  set(ply_at(s, 1), k);\n", TestName = "a result")]
  [TestCase("public static int F(int k) { Span<int> s = new int[k]; return Peek(in s[1], k); }", "return peek(ply_at(s, 1), k);\n", TestName = "one that is only read")]
  [TestCase("public static void F(Span<int> s, int k) { Mix(ref s[k], ref s[k + 1]); }", "  mix(ply_at(s, k), ply_at(s, ", TestName = "a view given by the caller")]
  public void AnElementOfAView_IsThePlaceItself(string member, string expected) => Assert.That(Emitted(member), Does.Contain(expected));

  /// <summary>The array of a view made in the argument is held where the function called may let it go, and only there.</summary>
  [TestCase("public static int F() => Lose(ref _store.Data.AsSpan()[0]);", true, TestName = "a global the call replaces")]
  [TestCase("public static int F() => Next(ref _store.Data.AsSpan()[0]);", false, TestName = "a global the call leaves alone")]
  public void TheArrayOfAViewInTheArgument_IsHeldWhereTheCallReplacesIt(string member, bool isHeld)
    => Assert.That(Emitted(member), isHeld ? Does.Contain("lentArray").Or.Contain("lent_array") : Does.Not.Contain("lentArray").And.Not.Contain("lent_array"));

  /// <summary>Test design, error: no variable holds the array of a view a call returns, so one the function called replaces is refused.</summary>
  [Test]
  public void AViewACallReturnsOfAnArrayTheCallReplaces_IsRefused()
    => Assert.That(CppEmitter.Check(Import(Helpers + "static Span<int> All() => _store.Data.AsSpan(); public static int F() => Lose(ref All()[0]);"), CppProfile.Cpp20).Select(problem => problem.Message),
      Is.EqualTo(new[] { "construct 'a view a call makes of an array that is replaced meanwhile' cannot be emitted as C++" }));

  /// <summary>What a call gives: its value, or the message C++ throws the trap with.</summary>
  private static string Expected(IrModule module, PrototypeCall call) {
    try {
      return Convert.ToString(Eval(module, call.Method, [.. call.FreshArguments()!]), CultureInfo.InvariantCulture)!;
    } catch (IrTrapException) {
      return "index out of range";
    }
  }

  private static readonly string[] _memory = OperatingSystem.IsLinux() ? ["-fsanitize=address,undefined", "-fno-sanitize-recover=all"] : [];

  private static void Compare(IrModule module, CppProfile profile, IReadOnlyList<PrototypeCall> calls, IReadOnlyList<string> expected) {
    var legal = Legalize(module, profile);
    var header = CppEmitter.Emit(legal, profile).Single(file => file.Path.EndsWith(".hpp", StringComparison.Ordinal));
    string Named(string method) => Regex.Matches(header.Content, @"(\w+)\(").Select(match => match.Groups[1].Value)
      .First(name => name.Replace("_", "", StringComparison.Ordinal).Equals(method, StringComparison.OrdinalIgnoreCase));
    var prints = calls.Select(call => $"  show([] {{ std::cout << {header.Path[..^4]}::{Named(call.Method)}({string.Join(", ", call.Arguments)}); }});\n");
    var output = CompileAndRun(legal, profile, $$"""
      #include "{{header.Path}}"
      #include <iostream>
      template <typename F> void show(F f) {
        try { f(); } catch (const std::exception& e) { std::cout << e.what(); }
        std::cout << '\n';
      }
      int main() {
      {{string.Concat(prints)}}}
      """, flags: _memory);
    Assert.That(output.TrimEnd().ReplaceLineEndings("\n").Split('\n').Zip(calls, (value, call) => $"{call}: {value}"), Is.EqualTo(expected.Zip(calls, (value, call) => $"{call}: {value}")));
  }

  [Test, Category("Slow")]
  public void EveryView_GivesWhatTheInterpreterGives([Values(0, 1, 2)] int standard) {
    var module = Import(Program);
    var calls = module.Functions.Where(function => function.IsPublic).SelectMany(function => new[] { -1, 0, 1, 2, 5 }.Select(k => new PrototypeCall(function.Name, [k]))).ToList();
    Assert.That(calls, Has.Count.EqualTo(80));
    Compare(module, AllProfiles[standard], calls, [.. calls.Select(call => Expected(module, call))]);
  }

  /// <summary>The fixture of #3873 against the C# compiler's build of it.</summary>
  [Test, Category("Slow")]
  public void TheFixture_GivesWhatItsCompiledClassGives([Values(0, 1, 2)] int standard) {
    PrototypeCall[] calls = [
      new("Words", [0u]), new("Words", [1u]), new("Words", [uint.MaxValue]), new("Same", [0]), new("Part", [7]), new("Sliced", [0]), new("Sliced", [3]),
      new("Model", [0]), new("Model", [5]), new("Model", [7]), new("OutAndIn", [255]), new("OutAndIn", [256]),
      new("Outside", [-1]), new("Outside", [0]), new("Outside", [1]), new("Outside", [2])
    ];
    // A build of its own: the fixture counts in a static field, which cases beside this one would count in too.
    var compiled = GeneratedCSharp.CompileSource(PrototypeFixture.SourceOf("references/SpanElements"));
    Compare(PrototypeFixture.Imported("references/SpanElements"), AllProfiles[standard], calls,
      [.. calls.Select(call => Convert.ToString(compiled.Method(call.Method).Invoke(null, [.. call.FreshArguments()!]), CultureInfo.InvariantCulture)!)]);
  }

}
