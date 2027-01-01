using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Cpp.CppTestHarness;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>
/// An operand C++ needs twice is evaluated once (#3382): the array a copy or a fill goes over, the units of a
/// text and the flag of a test. The functions count the evaluations; .NET 10 gives the results written here.
/// </summary>
[TestFixture]
public sealed class CppSingleEvaluationTests {

  private const string Source = """
    using System;

    public static class Once {
      [Flags]
      public enum Marks { None = 0, First = 1, Second = 2, Both = 3 }

      private static int _calls;
      private static int[] _held = { 1, 2, 3 };
      private static char[] _units = { 'a', 'b', 'c' };

      private static int[] Made() { ++_calls; return new int[] { 1, 2, 3 }; }
      private static int[] None() { ++_calls; return new int[0]; }
      private static int[] Held() { ++_calls; return _held; }
      private static char[] Units() { ++_calls; return _units; }
      private static int One() { ++_calls; return 1; }
      private static Marks Mark(Marks mark) { ++_calls; return mark; }

      private static int Digits(int[] values) {
        int digits = _calls * 10 + values.Length;
        for (int i = 0; i < values.Length; ++i)
          digits = digits * 10 + values[i];
        return digits;
      }

      public static int CopyOfMade() { _calls = 0; int[] copy = Made().AsSpan().ToArray(); return Digits(copy); }
      public static int CopyOfNone() { _calls = 0; int[] copy = None().AsSpan().ToArray(); return Digits(copy); }
      public static int CopyOfHeld() { _calls = 0; int[] copy = Held().AsSpan().ToArray(); copy[0] = 9; return Digits(copy) * 10 + _held[0]; }
      public static int CopyOfPart() { _calls = 0; int[] copy = Made().AsSpan(One(), 2).ToArray(); return Digits(copy); }
      public static int CopyOfNamed() { _calls = 0; int[] named = Made(); int[] copy = named.AsSpan().ToArray(); copy[0] = 9; return Digits(copy) * 10 + named[0]; }
      public static int FillOfView() { _calls = 0; Held().AsSpan().Fill(7); return Digits(_held); }
      public static int FillOfArray() { _calls = 0; Array.Fill(Held(), 6); return Digits(_held); }
      public static int ClearOfArray() { _calls = 0; Array.Clear(Held()); return Digits(_held); }
      public static int FillOfNamed() { _calls = 0; int[] named = Made(); Array.Fill(named, 5); return Digits(named); }
      public static int Text() { _calls = 0; string text = new string(Units()); return _calls * 10 + text.Length; }
      public static bool Flag(int marks, int flag) { _calls = 0; return ((Marks)marks).HasFlag(Mark((Marks)flag)) && _calls == 1; }
    }
    """;

  private static readonly (string Function, int Result)[] _results = [
    ("CopyOfMade", 13123), ("CopyOfNone", 10), ("CopyOfHeld", 139231), ("CopyOfPart", 2223), ("CopyOfNamed", 139231),
    ("FillOfView", 13777), ("FillOfArray", 13666), ("ClearOfArray", 13000), ("FillOfNamed", 13555), ("Text", 13)
  ];

  /// <summary>Whether a value has a flag, for the values 0 to 3 and in each of them the flags 0 to 3.</summary>
  private const string Flags = "1000110010101111";

  private static string Emit(IrModule module, CppProfile profile)
    => CppEmitter.Emit(Legalize(module, profile), profile).Single(file => file.Path.EndsWith(".cpp", StringComparison.Ordinal)).Content;

  /// <summary>The text of a function of the source, up to the end of its body.</summary>
  private static string Body(string cpp, string function) {
    var start = cpp.LastIndexOf($" {function}(", StringComparison.Ordinal);
    return cpp[start..cpp.IndexOf("\n}\n", start, StringComparison.Ordinal)];
  }

  [Test, Category("Slow")]
  public void AnOperandWithAnEffect_HasItOnce_InEveryStandard() {
    var module = ImportCSharp(Source);
    foreach (var (function, result) in _results)
      Assert.That(Eval(module, function), Is.EqualTo(result), function);

    var calls = string.Concat(_results.Select(entry => $"  std::cout << once::{CppName(entry.Function)}() << ' ';\n"));
    var driver = $$"""
      #include "once.hpp"
      #include <iostream>
      int main() {
      {{calls}}  for (int marks = 0; marks < 4; ++marks)
          for (int flag = 0; flag < 4; ++flag)
            std::cout << once::flag(marks, flag);
      }
      """;
    CompileAndRunAllStandards(module, driver, output
      => Assert.That(output, Is.EqualTo(string.Join(' ', _results.Select(entry => entry.Result)) + " " + Flags)));
  }

  private static string CppName(string name) => string.Concat(name.Select((unit, index) => char.IsUpper(unit) ? (index > 0 ? "_" : "") + char.ToLowerInvariant(unit) : unit.ToString()));

  /// <summary>The array a call makes becomes the copy, without a view; a part of one goes through the helper.</summary>
  [TestCase("copy_of_none", "std::vector<std::int32_t> copy = std::vector<std::int32_t>(none());")]
  [TestCase("copy_of_part", "ply_to_vector<std::int32_t>(ply_view_of<")]
  [TestCase("fill_of_view", "ply_fill(*held(), 7)")]
  [TestCase("fill_of_array", "ply_fill(*held(), 6)")]
  [TestCase("clear_of_array", "ply_fill(*held(), ")]
  [TestCase("text", "ply_str_of_units(units())")]
  [TestCase("flag", "(~static_cast<std::int32_t>(static_cast<Marks>(marks)) & static_cast<std::int32_t>(mark(static_cast<Marks>(flag)))) == 0")]
  public void AnOperandThatIsNotNamed_IsWrittenOnce(string function, string code)
    => Assert.That(Body(Emit(ImportCSharp(Source), CppProfile.Cpp20), function), Does.Contain(code));

  /// <summary>A variable has no effect: the C++ is what one would write.</summary>
  [Test]
  public void ANamedOperand_KeepsTheAlgorithmsOfTheLibrary() {
    var cpp = Emit(ImportCSharp(Source), CppProfile.Cpp20);
    Assert.That(Body(cpp, "fill_of_named"), Does.Contain("std::fill(").And.Not.Contain("ply_fill"));
    Assert.That(Body(cpp, "copy_of_named"), Does.Contain("begin(), ").And.Not.Contain("ply_view_of").And.Not.Contain("ply_to_vector"));
  }

  /// <summary>A field of a named object is named, one of an object a call gives is not.</summary>
  [TestCase("this.all.fill(2);", "std::fill(this->all->begin(), this->all->end(), static_cast<std::uint8_t>(2u));")]
  [TestCase("this.self().all.fill(2);", "ply_fill(*ply_nonnull(this->self())->all, static_cast<std::uint8_t>(2u));")]
  public void AFieldOfANamedObject_IsNamed(string statement, string code) {
    var script = $$"""
      export class Box {
        constructor() { /** @type {uint8[]} */ this.all = new Uint8Array(3); this.kept = this.all; }
        /** @returns {Box} */
        self() { return this; }
        /** @returns {uint8[]} */
        run() { {{statement}} return this.kept; }
      }
      """;
    var result = JavaScriptFrontend.Import("box.js", script);
    Assert.That(result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty);
    Assert.That(Emit(result.Module!, CppProfile.Cpp20), Does.Contain(code).And.Not.Contain("ply_view_of"));
  }

  /// <summary>A flag that is a constant is tested as in the source.</summary>
  [Test]
  public void AConstantFlag_IsComparedWithItself() {
    var cpp = Emit(ImportCSharp("[System.Flags] public enum Marks { None = 0, First = 1 } public static class Snippet { public static bool Has(Marks marks) { return marks.HasFlag(Marks.First); } }"), CppProfile.Cpp20);
    Assert.That(cpp, Does.Contain("& static_cast<std::int32_t>(").And.Not.Contain("(~"));
  }

  /// <summary>Bounds outside the array throw after one evaluation.</summary>
  [Test, Category("Slow")]
  public void BoundsOutsideTheArray_Throw() {
    var module = ImportCSharp("using System; public static class Snippet { private static int _calls; public static int Calls() { return _calls; } private static int[] Made() { ++_calls; return new int[] { 1, 2, 3 }; } public static int Run() { return Made().AsSpan(0, 9).ToArray().Length; } }");
    CompileAndRunAllStandards(module, """
      #include "snippet.hpp"
      #include <iostream>
      #include <stdexcept>
      int main() {
        try {
          std::cout << snippet::run();
        } catch (const std::out_of_range&) {
          std::cout << "out of range after " << snippet::calls();
        }
      }
      """, output => Assert.That(output, Is.EqualTo("out of range after 1")));
  }

}
