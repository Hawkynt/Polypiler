using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using NUnit.Framework;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Cpp.CppTestHarness;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>
/// A new list that a loop fills by its counter is appended to (#4666): the index is the length in every pass. Every function
/// gives the values the interpreter gives for the module as it was imported.
/// </summary>
[TestFixture]
public sealed class CppIndexFillTests {

  /// <summary>Test design 1 to 4 and 6; each list has the name of its function.</summary>
  private const string Filled = """
    function sum(a) { let s = a.length; for (let i = 0; i < a.length; i++) s = (s * 7 + a[i]) & 0xffff; return s; }
    /** @param {number} n */ export function plain(n) { const plain = []; for (let i = 0; i < 4; i++) plain[i] = (n + i) & 255; return sum(plain); }
    /** @param {number} n */ export function none(n) { const none = []; for (let i = 0; i < 0; i++) none[i] = (n + i) & 255; return sum(none); }
    /** @param {number} n */ export function given(n) { const given = []; for (let i = 0; i < n; i++) given[i] = (i * 3) & 255; return sum(given); }
    /** @param {number} n */ export function half(n) { const half = []; const end = n / 2; for (let i = 0; i < end; i++) half[i] = (i * 5) & 255; return sum(half); }
    /** @param {number} n */ export function length(n) { const d = [n & 255, 7, 9]; const length = []; for (let i = 0; i < d.length; i++) length[i] = d[i] ^ 1; return sum(length); }
    /** @param {number} n */ export function tested(n) { const tested = []; let i = 0; while (i < 3) { tested[i] = (n * i) & 255; i++; } return sum(tested); }
    /** @param {number} n */ export function last(n) { const last = []; for (let i = 0; i < 5; i++) last[i] = i === 0 ? n & 255 : (last[i - 1] * 3 + last.length) & 255; return sum(last); }
    /** @param {number} n */ export function changed(n) { const changed = []; for (let i = 0; i < 5; i++) { changed[i] = (n + i) & 255; changed[i] ^= 5; if (i > 2) continue; } return sum(changed); }
    /** @param {number} n */ export function ended(n) { const ended = []; for (let i = 0; i < 6; i++) { if (i === n) break; ended[i] = i + 1; } return sum(ended); }
    /** @param {number} n */ export function rows(n) { const rows = []; for (let i = 0; i < 3; i++) { const row = []; for (let j = 0; j < 2; j++) row[j] = (n + i * j) & 255; rows[i] = row; } return sum(rows[2]) + rows.length; }
    /** @param {number} n */ export function two(n) { const two = [], other = []; for (let i = 0; i < 3; i++) { two[i] = (n + i) & 255; other[i] = two[i] ^ 3; } return sum(two) * 3 + sum(other); }
    /** @param {number} n */ export function thrown(n) { const d = [1, 2, 3]; const thrown = []; for (let i = 0; i < n; i++) thrown[i] = d[i] * 2; return sum(thrown); }
    /** @param {number} n */ export function reset(n) { let reset = [1, 2]; let i = reset.length; const s = i * n; reset = []; for (i = 0; i < 3; i++) reset[i] = (s + i) & 255; return sum(reset); }
    /** @param {number} n */ export function closure(n) { const make = () => { const closure = []; for (let i = 0; i < 3; i++) closure[i] = (n + i) & 255; return closure; }; return sum(make()); }
    class Part { constructor(v) { this.v = v; } }
    /** @param {number} n */ export function objects(n) { const objects = []; for (let i = 0; i < 3; i++) objects[i] = new Part((n + i) & 255); return objects[2].v * 10 + objects.length; }
    """;

  /// <summary>Test design 5: the index may be something else than the length, or the list is no longer the loop's alone.</summary>
  private const string Kept = """
    function sum(a) { let s = a.length; for (let i = 0; i < a.length; i++) s = (s * 7 + a[i]) & 0xffff; return s; }
    function grow(a) { if (a.length < 3) a.push(8); return a.length; }
    /** @param {number} n */ export function behind(n) { const behind = []; behind.push(n & 255); for (let i = 0; i < 3; i++) behind[i] = (n + i) & 255; return sum(behind); }
    /** @param {number} n */ export function second(n) { const second = []; second[0] = 4; for (let i = 1; i < 4; i++) second[i] = (n + i) & 255; return sum(second); }
    /** @param {number} n */ export function wide(n) { const wide = []; for (let i = 0; i < n; i += 2) wide[i] = 4; return sum(wide); }
    /** @param {number} n */ export function down(n) { const down = []; for (let i = 0; i > n; i--) down[i] = 4; return sum(down); }
    /** @param {number} n */ export function skipped(n) { const skipped = []; for (let i = 0; i < 4; i++) { if (i === n) continue; skipped[i] = i; } return sum(skipped); }
    /** @param {number} n */ export function some(n) { const some = []; for (let i = 0; i < 4; i++) if (i < n) some[i] = i; return sum(some); }
    /** @param {number} n */ export function again(n) { const again = []; for (let j = 0; j < 2; j++) for (let i = 0; i < 3; i++) again[i] = (n + i + j) & 255; return sum(again); }
    /** @param {number} n */ export function moved(n) { const moved = []; for (let i = 0; i < 6; i++) { if (i === n) i++; moved[i] = i; } return sum(moved); }
    /** @param {number} n */ export function more(n) { const more = []; for (let i = 0; i < 3; i++) { more[i] = (n + i) & 255; if (i === n) more.push(1); } return sum(more); }
    /** @param {number} n */ export function less(n) { const less = []; for (let i = 0; i < 3; i++) { less[i] = (n + i) & 255; if (i === n) less.pop(); } return sum(less); }
    /** @param {number} n */ export function passed(n) { const passed = []; let s = 0; for (let i = 0; i < 3; i++) { passed[i] = (n + i) & 255; s += grow(passed); } return s + sum(passed); }
    /** @param {number} n */ export function shared(n) { const shared = []; const add = () => { shared.push(n & 255); }; add(); for (let i = 0; i < 3; i++) shared[i] = (n + i) & 255; return sum(shared); }
    /** @param {number} n */ export function ahead(n) { const ahead = []; for (let i = 1; i < 3; i++) ahead[i] = (n + i) & 255; return ahead.length; }
    /** @param {number} n */ export function hidden(n) { let hidden = [1]; const add = () => { hidden.push(9); }; hidden = []; for (let i = 0; i < 3; i++) { if (i === n) add(); hidden[i] = (n + i) & 255; } return sum(hidden); }
    /** @param {number} n */ export function jumped(n) { const jumped = []; let i = 0; const skip = () => { i++; }; for (i = 0; i < 4; i++) { if (i === n) skip(); jumped[i] = i; } return sum(jumped); }
    /** @param {number} n */ export function renewed(n) { let renewed = []; for (let i = 0; i < 3; i++) { renewed[i] = (n + i) & 255; if (i === n) renewed = []; } return sum(renewed); }
    """;

  private static string Append(string list) => $@"if \([^\n]* == static_cast<std::int32_t>\((\(\*)?{list}\)?(\.|->)size\(\)\)\) \{{";

  [Test, Category("Slow")]
  public void AListFilledByItsIndex_IsAppendedTo([Values] CppStandard standard) {
    var source = Check(Filled, standard);
    Assert.Multiple(() => {
      foreach (var name in Names(Filled).Append("row").Append("other")) {
        Assert.That(source, Does.Not.Match(Append(name)), name);
        Assert.That(source, Does.Match($@"\b{name}(\.|->)push_back\("), name);
        Assert.That(source, Does.Not.Match($@"while \([^\n]*\b{name}(\.|->)size\(\)"), name);
      }
    });
  }

  [Test, Category("Slow")]
  public void AnyOtherList_KeepsTheTest([Values] CppStandard standard) {
    var source = Check(Kept, standard);
    Assert.Multiple(() => {
      foreach (var name in Names(Kept))
        Assert.That(source, Does.Match(Append(name)), name);
    });
  }

  private static IEnumerable<string> Names(string text) => Regex.Matches(text, @"export function (\w+)").Select(match => match.Groups[1].Value);

  /// <summary>The C++ of a module of JavaScript, whose functions give the values of the interpreter for the numbers around 0.</summary>
  private static string Check(string text, CppStandard standard) {
    var profile = AllProfiles.Single(candidate => candidate.Standard == standard);
    var imported = JavaScriptFrontend.Import("fills.js", text);
    Assert.That(imported.Diagnostics, Is.Empty, () => string.Join("\n", imported.Diagnostics));
    var module = Legalize(imported.Module!, profile);
    var calls = new StringBuilder();
    var expected = new List<string>();
    foreach (var name in Names(text))
      for (var number = -2; number <= 7; ++number) {
        calls.Append(CultureInfo.InvariantCulture, $"  show(\"{name} {number}\", [] {{ return fills::{name}({number}); }});\n");
        expected.Add($"{name} {number}: {Value(imported.Module!, name, number)}");
      }

    var output = CompileAndRun(module, profile, $$"""
      #include "fills.hpp"
      #include <iostream>
      #include <stdexcept>

      template <typename F>
      void show(const char* name, F call) {
        std::cout << name << ": ";
        try {
          std::cout << static_cast<double>(call()) << '\n';
        } catch (const std::exception&) {
          std::cout << "trap\n";
        }
      }

      int main() {
        std::cout.precision(17);
      {{calls}}}
      """, flags: ["-fsanitize=undefined", "-fsanitize-trap=undefined"]);
    Assert.That(output.ReplaceLineEndings("\n").Split('\n', StringSplitOptions.RemoveEmptyEntries), Is.EqualTo(expected));
    return Text(module, profile);
  }

  private static string Text(IrModule module, CppProfile profile)
    => CppEmitter.Emit(module, profile).Single(file => file.Path.EndsWith(".cpp", StringComparison.Ordinal)).Content.ReplaceLineEndings("\n");

  private static string Value(IrModule module, string function, double number) {
    try {
      return Convert.ToDouble(Eval(module, function, number), CultureInfo.InvariantCulture).ToString("R", CultureInfo.InvariantCulture);
    } catch (IrTrapException) {
      return "trap";
    }
  }

  private static readonly IrType _numbers = IrType.List(IrType.I32);
  private static readonly IrLocal _list = L("list", _numbers);
  private static readonly IrLocal _n = L("n", IrType.I32);

  private static IrExprStmt Do(IrCollectionOp op, params IrExpr[] arguments) => new(new IrCollection(op, IrType.Void, arguments));

  private static IrExpr Count => new IrCollection(IrCollectionOp.ListCount, IrType.I32, [R(_list)]);

  private static IrIf Write(IrExpr index, IrExpr value) => new(Bin(IrBinaryOp.Equal, index, Count), Block(Do(IrCollectionOp.ListAdd, R(_list), value)), Block(Do(IrCollectionOp.ListSet, R(_list), index, value)));

  private static IrFor To(IrLocal counter, IrExpr end, params IrStmt[] body)
    => new(Bin(IrBinaryOp.Less, Widened(R(counter)), Widened(end)), Block(body), Block(new IrAssign(counter, counter.Type == IrType.U8 ? new IrConvert(IrType.U8, Bin(IrBinaryOp.Add, Widened(R(counter)), I(1)), IrConversion.Wrap) : Bin(IrBinaryOp.Add, R(counter), CppCounters.One(counter.Type)))));

  private static IrExpr Widened(IrExpr value) => value.Type == IrType.U8 ? new IrConvert(IrType.I32, value) : value;

  private static string Text(IrLocal counter, params IrStmt[] body) {
    var function = Function("f", _numbers, [_n], new IrDeclare(_list, new IrCollection(IrCollectionOp.ListNew, _numbers, [])), new IrDeclare(counter, new IrConst(counter.Type, 0)),
      To(counter, new IrConst(counter.Type, counter.Type == IrType.F64 ? BitConverter.DoubleToInt64Bits(9) : 9), body), new IrReturn(R(_list)));
    return Text(Legalize(new("Lists", [function]), CppProfile.Cpp20), CppProfile.Cpp20);
  }

  private static IEnumerable<TestCaseData> Counters() {
    yield return new TestCaseData(IrType.I32, true).SetArgDisplayNames("i32");
    yield return new TestCaseData(IrType.I64, true).SetArgDisplayNames("i64");
    yield return new TestCaseData(IrType.F64, true).SetArgDisplayNames("f64");
    // Starts again at 0 behind 255 elements.
    yield return new TestCaseData(IrType.U8, false).SetArgDisplayNames("u8");
  }

  /// <summary>The index is the counter by a temporary, which goes with the test.</summary>
  [TestCaseSource(nameof(Counters))]
  public void ACounterOfAnotherType_IsConverted(IrType type, bool isFilled) {
    var (counter, index, value) = (L("k", type), L("at", IrType.I32), L("made", IrType.I32));
    var text = Text(counter, new IrDeclare(index, new IrConvert(IrType.I32, R(counter), type.IsFloat ? IrConversion.Trap : IrConversion.Wrap)), new IrDeclare(value, Bin(IrBinaryOp.Xor, R(_n), I(3))), Write(R(index), R(value)));
    if (isFilled)
      Assert.That(text, Does.Contain("    list.push_back(n ^ 3);\n  }\n").And.Not.Contain(" at = "));
    else
      Assert.That(text, Does.Contain("list.size())) {"));
  }

  [Test]
  public void ATemporarySomethingElseReads_Stays() {
    var (counter, index, value, sum) = (L("k", IrType.I64), L("at", IrType.I32), L("made", IrType.I32), L("sum", IrType.I32));
    var text = Text(counter, new IrDeclare(index, new IrConvert(IrType.I32, R(counter), IrConversion.Wrap)), new IrDeclare(value, Bin(IrBinaryOp.Xor, R(_n), I(3))), Write(R(index), R(value)),
      new IrDeclare(sum, Bin(IrBinaryOp.Xor, R(index), R(value))), Do(IrCollectionOp.ListSet, R(_list), I(0), R(sum)));
    Assert.That(text, Does.Contain("push_back(made)").And.Contain(" at = ").And.Not.Contain("list.size()"));
  }

  /// <summary>A counter that is only looked at in front of the loop still starts with 0; one that is moved there does not.</summary>
  [Test]
  public void ACounterThatIsNamedInFront_IsWhatItWasGiven([Values] bool isMoved) {
    var (counter, seen) = (L("k", IrType.I32), L("seen", IrType.I32));
    IrStmt between = isMoved ? new IrIf(Bin(IrBinaryOp.Equal, R(_n), I(3)), Block(new IrAssign(counter, I(2))), null) : new IrDeclare(seen, Bin(IrBinaryOp.Add, R(counter), I(2)));
    var function = Function("f", _numbers, [_n], new IrDeclare(_list, new IrCollection(IrCollectionOp.ListNew, _numbers, [])), new IrDeclare(counter, I(0)), between, To(counter, I(9), Write(R(counter), R(_n))), new IrReturn(R(_list)));
    Assert.That(Text(Legalize(new("Lists", [function]), CppProfile.Cpp20), CppProfile.Cpp20), isMoved ? Does.Contain("list.size())) {") : Does.Contain("push_back(n)").And.Not.Contain("list.size()"));
  }

  /// <summary>An index that is no counter, and one the pass makes of something else.</summary>
  [Test]
  public void AnotherIndex_KeepsTheTest([Values] bool isMade) {
    var (counter, index) = (L("k", IrType.I32), L("at", IrType.I32));
    var text = isMade ? Text(counter, new IrDeclare(index, Bin(IrBinaryOp.Xor, R(counter), R(_n))), Write(R(index), R(_n))) : Text(counter, Write(R(_n), I(4)));
    Assert.That(text, Does.Contain("list.size())) {"));
  }

  /// <summary>A write that appends to another list than the one it measures is none.</summary>
  [Test]
  public void TwoLists_StayAsTheyAre() {
    var (counter, other) = (L("k", IrType.I32), L("other", _numbers));
    var write = new IrIf(Bin(IrBinaryOp.Equal, R(counter), Count), Block(Do(IrCollectionOp.ListAdd, R(other), I(4))), Block(Do(IrCollectionOp.ListSet, R(_list), I(0), I(5))));
    var function = Function("f", _numbers, [_n, other], new IrDeclare(_list, new IrCollection(IrCollectionOp.ListNew, _numbers, [])), new IrDeclare(counter, I(0)), To(counter, I(9), write), new IrReturn(R(_list)));
    var module = new IrModule("Lists", [function]);
    Assert.That(CppIndexFills.Run(module), Is.SameAs(module));
  }

  [Test]
  public void AModuleWithoutSuchALoop_StaysItself() {
    var module = new IrModule("Lists", [Function("f", IrType.I32, [_n], new IrReturn(R(_n))), Function("g", IrType.I32, [_n, _list], Write(R(_n), I(4)), new IrReturn(R(_n)))]);
    Assert.That(CppIndexFills.Run(module), Is.SameAs(module));
  }

}
