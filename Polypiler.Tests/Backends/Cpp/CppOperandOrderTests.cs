using System;
using System.Linq;
using System.Text.Json;
using NUnit.Framework;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Cpp.CppTestHarness;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>
/// The operands of an expression are evaluated left to right in C++ as in the IR (#3262), where C++ leaves
/// their order open and g++ evaluates arguments right to left. The interpreter is the oracle.
/// </summary>
[TestFixture]
public sealed class CppOperandOrderTests {

  private const string Prelude = """
    using System;
    using System.Collections.Generic;
    public sealed class Counter {
      public int At;
      public int[] Cells = new int[4];
      public Counter Inner;
      public int Next() { At = At + 1; return At; }
      public int Mark(int index) { Cells[index] = 7; return index; }
      public int Weigh(int a, int b) { return a * 10 + b; }
      public int Plus(int more) { return At * 10 + more; }
      public int Replace() { Inner = new Counter(); return 3; }
      public Counter Self() { At = At * 2; return this; }
    }
    public struct Spot { public int X; }
    public class Pair {
      public int Left;
      public int Right;
      public Pair(int left, int right) { Left = left; Right = right; }
    }
    public sealed class Derived : Pair {
      public Derived(Counter c) : base(c.Next(), c.Next()) { }
      public Derived(int only) : base(only, 2) { }
    }
    public static class Order {
      private static int _at;
      private static int Next() { _at = _at + 1; return _at; }
      private static bool Above(int limit) { _at = _at + 1; return _at > limit; }
      private static int Weigh(int a, int b) { return a * 10 + b; }
      private static int Three(int a, int b, int c) { return a * 100 + b * 10 + c; }
      private static int? Maybe(int a) { if (a > 5) return a; return null; }
      private static int Put(int[] cells, int value) { cells[0] = value; return value; }
      private static int[] Filled(int value) { var cells = new int[4]; for (var i = 0; i < 4; i = i + 1) cells[i] = value; return cells; }
      private static int[] Copied(int[] from) { var cells = new int[4]; Array.Copy(from, 0, cells, 0, 4); cells[0]++; return cells; }
      private static List<int> Listed(int value) { var list = new List<int>(); list.Add(value); return list; }
      private static List<int> Kept(int value) { var list = _kept; list.Add(value); return list; }
      private static List<int> Grown(int value) { _kept.Add(value); return _kept; }
      private static int First(List<int> a, List<int> b) { return a[0] + b[0]; }
      private static int Two(Pair a, Pair b) { return a.Left + b.Left; }
      private static int Total(List<int> list) { var sum = 0; foreach (var item in list) sum = sum + item; return sum; }
      private static int Guarded(int[] cells, int at) { try { return cells[at]; } catch (IndexOutOfRangeException e) { return -1; } }
      private static int Later(int value) { Func<int> late = () => value * 2; return late(); }
      private static readonly List<int> _kept = new List<int>();
      private static int Twice(int a) { return a * 2; }
      private static int Seen(ReadOnlySpan<int> view, int more) { var sum = more; for (var i = 0; i < view.Length; i++) sum = sum * 10 + view[i]; return sum; }
      private static int[] Counted() { return new int[] { Next(), Next(), Next() }; }
      private static int Sum(int[] cells, int more) { return cells[0] + cells[1] + cells[2] + cells[3] + more; }
    """;

  /// <summary>The functions of test design 1, 3, 6 to 8 and 10 to 12, each a method without parameters that returns a number.</summary>
  private static readonly (string Name, string Body)[] _bodies = [
    // Two operands with an effect, of every kind of node that takes several.
    ("Arguments", "_at = 0; return Weigh(Next(), Next());"),
    ("ThreeArguments", "_at = 0; return Three(Next(), Next(), Next());"),
    ("Nested", "_at = 0; return Weigh(Weigh(Next(), Next()), Weigh(Next(), Next()));"),
    ("OfMethod", "var c = new Counter(); return c.Weigh(c.Next(), c.Next());"),
    ("OfConstructor", "_at = 0; var p = new Pair(Next(), Next()); return Weigh(p.Left, p.Right);"),
    ("Subtraction", "_at = 0; return Next() - Next();"),
    ("Comparison", "_at = 0; return Next() < Next() ? 1 : 0;"),
    ("OfBase", "var d = new Derived(new Counter()); return Weigh(d.Left, d.Right);"),
    ("OfBaseWithoutEffect", "var d = new Derived(1); return Weigh(d.Left, d.Right);"),
    // One reads what the other writes: a field, a global, an array element; either way round.
    ("FieldThenWrite", "var c = new Counter(); return Weigh(c.At, c.Next());"),
    ("WriteThenField", "var c = new Counter(); return Weigh(c.Next(), c.At);"),
    ("GlobalThenWrite", "_at = 3; return Weigh(_at, Next());"),
    ("WriteThenGlobal", "_at = 3; return Weigh(Next(), _at);"),
    ("ElementThenWrite", "var c = new Counter(); return Weigh(c.Cells[1], c.Mark(1));"),
    ("WriteThenElement", "var c = new Counter(); return Weigh(c.Mark(1), c.Cells[1]);"),
    ("ListThenWrite", "var list = new List<int>(); list.Add(4); list.Add(5); return Weigh(list.Count, Drop(list));"),
    // A list evaluates its elements in order; what one of them holds must not overtake the one in front.
    ("InList", "_at = 0; var cells = new int[] { Next(), Weigh(Next(), Next()), Next() }; return cells[0] * 1000 + cells[1] * 10 + cells[2];"),
    ("OfFunctionValue", "_at = 0; Func<int, int, int> weigh = (a, b) => a * 10 + b; return weigh(Next(), Weigh(Next(), Next()));"),
    // A function that writes what it was given has an effect, one that writes what it made has none.
    ("WriteOfParameter", "var cells = new int[2]; return Weigh(Put(cells, 3), cells[0]);"),
    ("WriteOfItsOwn", "return Sum(Filled(1), Sum(Filled(2), 0));"),
    ("ListsOfTheirOwn", "return First(Listed(1), Listed(2)) + First(Kept(5), Listed(0));"),
    ("CopiesOfTheirOwn", "var cells = new int[] { 1, 2, 3, 4 }; return Weigh(Sum(Copied(cells), 0), Sum(Copied(cells), Put(cells, 9)));"),
    ("ObjectsOfTheirOwn", "return Two(new Pair(1, 2), new Derived(3));"),
    ("OfLoopAndCatch", "var cells = new int[] { 1, 2 }; return Weigh(Total(Listed(3)), Guarded(cells, 5)) + Weigh(Guarded(cells, 1), Put(cells, 6));"),
    ("OfClosure", "_at = 1; return Weigh(Later(_at), Next()) + Weigh(Next(), Later(_at));"),
    ("GlobalList", "_kept.Clear(); _kept.Add(3); return First(_kept, Grown(4));"),
    ("ReplacedReceiverInPlace", "var c = new Counter(); c.Inner = new Counter(); c.Inner.At = 5; return c.At == 0 && c.Inner.Plus(c.Replace()) == 53 ? c.Inner.At : 9;"),
    ("RowOfList", "_at = 0; var rows = new List<int[]>(); rows.Add(new int[4]); rows.Add(new int[] { 1, 1, 1, 1 }); return Sum(rows[_at], Next());"),
    ("ReadOfItsOwn", "_at = 1; return Sum(Filled(_at), Next());"),
    // Only what the source evaluates is evaluated.
    ("RightOfAnd", "_at = 0; return Above(5) && Weigh(Next(), Next()) > 0 ? _at : _at + 100;"),
    ("RightOfOr", "_at = 0; return Above(5) || Weigh(Next(), Next()) == 23 ? _at : _at + 100;"),
    ("ArmTaken", "_at = 0; return Above(0) ? Weigh(Next(), Next()) : Weigh(Next(), 0);"),
    ("ArmNotTaken", "_at = 0; return Above(5) ? Weigh(Next(), Next()) : _at;"),
    ("Pure", "_at = 4; return Weigh(Twice(_at), Twice(_at + 1));"),
    ("Fallback", "_at = 0; return Maybe(2) ?? Weigh(Next(), Next());"),
    ("WhileCondition", "_at = 0; var passes = 0; while (Weigh(Next(), Next()) < 60) passes = passes + 1; return Weigh(passes, _at);"),
    ("DoCondition", "_at = 0; var passes = 0; do { passes = passes + 1; } while (Next() - Next() < 0 && _at < 9); return Weigh(passes, _at);"),
    ("ForCondition", "_at = 0; var sum = 0; for (var i = 0; Weigh(Next(), Next()) < 60; i = i + 1) sum = sum + i; return Weigh(sum, _at);"),
    ("ForStep", "_at = 0; var sum = 0; for (var i = 0; i < 60; i = Weigh(Next(), Next())) sum = sum + i; return Weigh(sum, _at);"),
    // A store evaluates the array, the index and the value, C++ the value first.
    ("StoreIndex", "_at = 0; var cells = new int[4]; cells[Next()] = Next(); return Sum(cells, 0) + cells[1] * 100;"),
    ("StoreIntoField", "var c = new Counter(); c.At = 1; c.Inner = new Counter(); c.Self().Inner.At = c.Next(); return Weigh(c.Inner.At, c.At);"),
    ("StoreIntoElement", "_at = 0; var spots = new Spot[3]; spots[1].X = Next(); spots[Next()].X = Next(); return Three(spots[1].X, spots[2].X, _at);"),
    // An array is the same one before and after a later operand writes it; its index is that of its turn.
    ("ArrayBesideWrite", "var c = new Counter(); return Sum(c.Cells, c.Mark(2));"),
    ("RowByIndex", "_at = 0; var rows = new int[][] { new int[4], new int[] { 1, 1, 1, 1 }, new int[] { 9, 9, 9, 9 } }; return Sum(rows[_at + 1], Next());"),
    ("RowOfObject", "var c = new Counter(); c.Inner = new Counter(); c.Inner.Cells[0] = 5; return Sum(c.Self().Inner.Cells, c.Mark(2));"),
    // A view keeps the array it is made of, also one nobody else holds.
    ("ViewOfNewArray", "_at = 0; return Seen(Counted().AsSpan(1), Next());"),
    ("ViewOfVariable", "_at = 0; var cells = new int[] { 1, 2, 3 }; return Seen(cells.AsSpan(_at), Next());"),
    ("CopyIntoViews", "_at = 0; var cells = new int[4]; var from = new int[] { 7, 8 }; from.AsSpan().CopyTo(cells.AsSpan(Next())); return Sum(cells, cells[1] * 100);"),
    ("ArrayReplacedByClosure", "var a = new int[] { 1, 1, 1, 1 }; Func<int> f = () => { a = new int[] { 5, 5, 5, 5 }; return 1; }; return Sum(a, f()) * 100 + Sum(a, 0);"),
    ("ArrayBesideClosure", "var a = new int[] { 1, 1, 1, 1 }; Func<int> f = () => { a[0] = 5; return 1; }; return Sum(a, f());"),
    ("InClosure", "_at = 0; Func<int> late = () => Weigh(Next(), Next()); return late();"),
    // A receiver is tested for null before the arguments run, and stays the object it was.
    ("NullReceiver", "_at = 0; var c = new Counter(); try { return c.Inner.Weigh(Next(), Next()); } catch (NullReferenceException) { return _at; }"),
    ("NullReceiverInPlace", "_at = 0; var c = new Counter(); try { return Above(0) && c.Inner.Weigh(Next(), Next()) > 0 ? 7 : 8; } catch (NullReferenceException) { return _at; }"),
    ("ReplacedReceiver", "var c = new Counter(); c.Inner = new Counter(); c.Inner.At = 5; return c.Inner.Plus(c.Replace());"),
    ("ReceiverWithEffect", "var c = new Counter(); c.At = 1; return c.Self().Weigh(c.At, c.Next());"),
    // The effect of an operand in front of a trap has happened, that of one behind it has not.
    ("TrapAfterEffect", "_at = 0; var cells = new int[2]; try { return Weigh(Next(), cells[9]); } catch (IndexOutOfRangeException) { return _at; }"),
    ("EffectAfterTrap", "_at = 0; var cells = new int[2]; try { return Weigh(cells[9], Next()); } catch (IndexOutOfRangeException) { return _at; }")
  ];

  private static IrModule Module(params (string Name, string Body)[] bodies) => ImportCSharp($$"""
    {{Prelude}}
      private static int Drop(List<int> list) { list.RemoveAt(0); return list[0]; }
      {{string.Join("\n  ", bodies.Select(body => $"public static int {body.Name}() {{ {body.Body} }}"))}}
    }
    """);

  private static string Source(IrModule module) => CppEmitter.Emit(module).Single(file => file.Path.EndsWith(".cpp", StringComparison.Ordinal)).Content;

  /// <summary>The definition of a function in the source of a module of one body.</summary>
  private static string Written(string body) {
    var source = Source(Legalize(Module(("Value", body)), CppProfile.Default));
    return source[source.LastIndexOf("std::int32_t value() {", StringComparison.Ordinal)..];
  }

  /// <summary>Test design 1, 3, 6 to 8, 10 to 12: every function gives the interpreter's value, compiled without a warning.</summary>
  [Test, Category("Slow")]
  public void OperandsWithAnEffect_GiveTheInterpretersValue([Values("cpp17", "cpp20", "cpp23")] string standard) {
    var profile = AllProfiles.Single(each => each.Standard.ToString().Equals(standard, StringComparison.OrdinalIgnoreCase));
    var module = Module(_bodies);
    var expected = string.Join("\n", _bodies.Select(body => $"{body.Name} {Eval(module, body.Name)}"));
    var calls = string.Join("\n", _bodies.Select(body => $"  std::cout << \"{body.Name} \" << order::{JsonNamingPolicy.SnakeCaseLower.ConvertName(body.Name)}() << '\\n';"));

    var actual = CompileAndRun(Legalize(module, profile), profile, $"#include \"order.hpp\"\n#include <iostream>\nint main() {{\n{calls}\n}}\n");

    Assert.That(actual.Trim().ReplaceLineEndings("\n"), Is.EqualTo(expected));
  }

  /// <summary>Test design 4: operands that commute stay where they are.</summary>
  [TestCase("return Weigh(_at, _at + 1);")]
  [TestCase("return Weigh(Twice(_at), Twice(_at + 1));")]
  [TestCase("return Weigh(1, Next());")]
  [TestCase("return Next();")]
  [TestCase("var list = new List<int>(); list.Add(1); return Weigh(list.Count, list[0]);")]
  [TestCase("var local = 3; return Weigh(local, Next());")]
  [TestCase("return Sum(Filled(1), Sum(Filled(2), 0));")]
  [TestCase("return First(Listed(1), Listed(2));")]
  [TestCase("var cells = new int[4]; return Sum(Copied(cells), Sum(Copied(cells), 0));")]
  [TestCase("return Two(new Pair(1, 2), new Derived(3));")]
  [TestCase("var cells = new int[2]; return Weigh(Total(Listed(1)), Guarded(cells, Total(Listed(2))));")]
  [TestCase("var cells = new int[] { Next(), Next() }; return cells[0];")]
  [TestCase("var cells = new int[2]; return cells[0] - cells[1];")]
  [TestCase("var cells = new int[4]; var from = new int[2]; from.AsSpan(1).CopyTo(cells.AsSpan(2)); return cells[2];")]
  public void OperandsThatCommute_StayInPlace(string body)
    => Assert.That(Written(body), Does.Not.Contain("held").And.Not.Contain("[&]"));

  /// <summary>Test design 5: an operand is held for a later one, so the last one of a conflict is not.</summary>
  [Test]
  public void OnlyTheEarlierOperandsOfAConflict_AreHeld()
    => Assert.That(Written("return Three(Next(), 5, _at);"), Does.Contain("  std::int32_t held_1 = next();\n  return three(held_1, 5, "));

  /// <summary>Test design 3: a function that writes a list it did not make has an effect.</summary>
  [TestCase("return First(Kept(1), Kept(2));", "held_1 = kept(1);")]
  [TestCase("var cells = new int[2]; return Weigh(Put(cells, 3), Put(cells, 4));", "held_1 = put(cells, 3);")]
  [TestCase("return Two(new Derived(new Counter()), new Derived(new Counter()));", "held_1 = std::make_shared<Derived>(")]
  public void AWriteOfWhatTheFunctionDidNotMake_IsAnEffect(string body, string held) => Assert.That(Written(body), Does.Contain(held));

  /// <summary>Test design 6: where an operand is not always evaluated, the variables are those of a lambda in its place.</summary>
  [Test]
  public void AConditionalOperand_IsALambdaInPlace()
    => Assert.That(Written("return Above(5) && Weigh(Next(), Next()) > 0 ? 1 : 0;"),
      Does.Contain("(above(5) && [&]() -> bool { std::int32_t ply_held1 = next(); return (weigh(ply_held1, next()) > 0); }())"));

  /// <summary>Test design 8 and 9: an array is not copied, only the index it is read by is held.</summary>
  [Test]
  public void AContainer_IsNotCopied() {
    Assert.That(Written("var c = new Counter(); return Sum(c.Cells, c.Mark(2));"), Does.Not.Contain("held"));
    Assert.That(Written("var rows = new int[][] { new int[4], new int[4] }; return Sum(rows[_at], Next());"), Does.Contain("std::int32_t held_1 = ").And.Not.Contain("std::vector<std::int32_t> held_"));
  }

  /// <summary>Test design 13: the array of a view is held where nothing else keeps it, as a std::span of a temporary dangles.</summary>
  [Test]
  public void AViewOfANewArray_IsHeldWithTheArray()
    => Assert.That(Written("return Seen(Counted().AsSpan(1), Next());"), Does.Match(@"std::vector<std::int32_t> held_1 = counted\(\);\n  std::span<const std::int32_t> held_2 = .*\(held_1, 1\)"));

  /// <summary>Test design 10: braces, whose elements C++ evaluates in order, only where the order matters.</summary>
  [Test]
  public void ABaseConstructor_TakesBracesWhereTheOrderMatters()
    => Assert.That(Source(Legalize(Module(("Value", "return new Derived(1).Left + new Derived(new Counter()).Left;")), CppProfile.Default)),
      Does.Contain(" : Pair{ply_nonnull(c)->next(), ply_nonnull(c)->next()} {").And.Contain(" : Pair(only, 2) {"));

  /// <summary>Test design 12: the receiver is held in front of the arguments, tested, and only when one of them is held or replaces it.</summary>
  [Test]
  public void AReceiver_IsTestedBeforeItsArguments() {
    Assert.That(Written("var c = new Counter(); return c.Inner.Weigh(Next(), Next());"), Does.Match(@"receiver_\d+ = ply_nonnull\(ply_nonnull\(c\)->inner\);\n  std::int32_t held_\d+ = next\(\);"));
    Assert.That(Written("var c = new Counter(); return c.Weigh(1, Next());"), Does.Not.Contain("receiver_"));
  }

  private static IrFunction Weigh() {
    var (a, b) = (L("a", IrType.I32), L("b", IrType.I32));
    return Function("weigh", false, IrType.I32, [a, b], new IrReturn(Bin(IrBinaryOp.Add, Bin(IrBinaryOp.Multiply, R(a), I(10)), R(b))));
  }

  private static IrCall Call(string name, params IrExpr[] arguments) => new(name, IrType.I32, arguments);

  private static void GivesTheInterpretersValue(IrModule module) {
    var expected = Eval(module, "Value")!.ToString();
    foreach (var profile in AllProfiles)
      Assert.That(CompileAndRun(module, profile, "#include \"order.hpp\"\n#include <iostream>\nint main() { std::cout << order::value(); }\n"), Is.EqualTo(expected), profile.Name);
  }

  /// <summary>Test design 2 and 3: an argument assigns the variable the others read, as a spread of a call's result does; a variable is stepped beside its reads.</summary>
  [Test, Category("Slow")]
  public void AVariableAssignedInAnOperand_IsReadAfterIt() {
    var (taken, step, before) = (L("taken", IrType.Array(IrType.I32)), L("step", IrType.I32), L("before", IrType.I32));
    var made = new IrIntrinsic(IrIntrinsicOp.ArrayOf, IrType.Array(IrType.I32), [I(3), I(4)]);
    GivesTheInterpretersValue(new IrModule("Order", [Weigh(), Function("Taken", IrType.I32, [],
      new IrDeclare(taken, new IrNewArray(IrType.Array(IrType.I32), I(0))),
      new IrDeclare(step, I(1)),
      new IrDeclare(before, Call("weigh", new IrArrayLoad(new IrBind(taken, made), I(0)), new IrArrayLoad(R(taken), I(1)))),
      new IrReturn(Call("weigh", R(before), Bin(IrBinaryOp.Subtract, R(step), new IrStep(R(step), true, true, false))))),
      Function("Value", IrType.I32, [], new IrReturn(Call("weigh", Call("Taken"), Call("Taken"))))]));
  }
}
