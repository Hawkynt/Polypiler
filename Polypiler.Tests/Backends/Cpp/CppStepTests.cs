using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Cpp.CppTestHarness;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>
/// Steps whose value is used (#3359): the operator of C++ where it cannot overflow, a helper for a signed
/// integer of 32 or 64 bits, <c>std::exchange</c> where the next value is one of its own. The values of every
/// step of an integer are checked in <see cref="CppIntegerCastTests"/>.
/// </summary>
[TestFixture]
public sealed class CppStepTests {

  private static readonly IrType[] _byOperator = [IrType.I8, IrType.U8, IrType.I16, IrType.U16, IrType.U32, IrType.U64, IrType.F32, IrType.F64];
  private static readonly IrType[] _byHelper = [IrType.I32, IrType.I64];
  private static readonly IrType[] _integers = [IrType.I8, IrType.U8, IrType.I16, IrType.U16, IrType.I32, IrType.U32, IrType.I64, IrType.U64];

  private static readonly IrEnumType _flags = new("Flags", IrType.I32, [new("A", 1), new("B", 2)], isFlags: true) { IsPublic = true };
  private static readonly IrLocal _at = L("at", IrType.I32);

  private static IrArrayLoad Element(IrLocal items, IrExpr index) => new(R(items), index);

  [TestCaseSource(nameof(_byOperator))]
  public void AStepThatCannotOverflow_IsTheOperator(IrType type) {
    var x = L("x", type);
    Assert.That(Returned(x, new IrStep(R(x), true, true, false)), Is.EqualTo("x++"));
    Assert.That(Returned(x, new IrStep(R(x), false, true, false)), Is.EqualTo("x--"));
    Assert.That(Returned(x, new IrStep(R(x), true, false, false)), Is.EqualTo("(++x)"));
    Assert.That(Returned(x, new IrStep(R(x), false, false, false)), Is.EqualTo("(--x)"));
  }

  [TestCaseSource(nameof(_byHelper))]
  public void AStepOfAWideSignedInteger_CallsItsHelper(IrType type) {
    var x = L("x", type);
    Assert.That(Returned(x, new IrStep(R(x), true, true, false)), Is.EqualTo("ply_post_inc(x)"));
    Assert.That(Returned(x, new IrStep(R(x), false, true, false)), Is.EqualTo("ply_post_dec(x)"));
    Assert.That(Returned(x, new IrStep(R(x), true, false, false)), Is.EqualTo("ply_pre_inc(x)"));
    Assert.That(Returned(x, new IrStep(R(x), false, false, false)), Is.EqualTo("ply_pre_dec(x)"));
  }

  [Test]
  public void AStepOfAnElement_HasTheSameForms() {
    var (bytes, words) = (L("bytes", IrType.Array(IrType.U8)), L("words", IrType.Array(IrType.I32)));
    Assert.That(Returned(bytes, new IrStep(Element(bytes, I(1)), true, true, false)), Is.EqualTo("ply_at(bytes, 1)++"));
    Assert.That(Returned(bytes, new IrStep(Element(bytes, I(1)), false, false, false)), Is.EqualTo("(--ply_at(bytes, 1))"));
    Assert.That(Returned(words, new IrStep(Element(words, I(1)), true, true, false)), Is.EqualTo("ply_post_inc(ply_at(words, 1))"));
    Assert.That(Returned(words, new IrStep(Element(words, I(1)), false, false, false)), Is.EqualTo("ply_pre_dec(ply_at(words, 1))"));
  }

  [Test]
  public void ACheckedStep_ExchangesTheVariable() {
    var x = L("x", IrType.I32);
    Assert.That(Returned(x, new IrStep(R(x), true, true, true)), Is.EqualTo("std::exchange(x, ply_checked_add<std::int32_t>(x, 1))"));
    Assert.That(Returned(x, new IrStep(R(x), false, false, true)), Is.EqualTo("(x = ply_checked_sub<std::int32_t>(x, 1))"));
  }

  [Test]
  public void AStepOfAnEnum_IsOneOfItsNumber() {
    var x = L("x", IrType.Enum(_flags));
    const string next = "static_cast<Flags>(static_cast<std::int32_t>(static_cast<std::uint32_t>(x) + 1u))";
    Assert.That(Returned(x, new IrStep(R(x), true, true, false)), Is.EqualTo($"std::exchange(x, {next})"));
    Assert.That(Returned(x, new IrStep(R(x), true, false, false)), Is.EqualTo($"(x = {next})"));
  }

  /// <summary>Steps of elements over the ends of their type: the value and the element afterwards.</summary>
  [Test, Category("Slow")]
  public void EveryStepOfAnElement_ComputesTheValueOfTheInterpreter([Values] CppStandard standard) {
    var functions = new List<IrFunction>();
    foreach (var type in _integers)
      foreach (var increment in new[] { true, false })
        foreach (var postfix in new[] { true, false })
          foreach (var start in Ends(type)) {
            var (items, old) = (L("items", IrType.Array(type)), L("old", type));
            var next = IrOperators.Wrap(type, unchecked(start + (increment ? 1 : -1)));
            functions.Add(Function($"f{functions.Count}", IrType.Bool, [],
              new IrDeclare(items, new IrNewArray(IrType.Array(type), I(2))),
              new IrStore(R(items), I(1), C(type, start)),
              new IrDeclare(old, new IrStep(Element(items, I(1)), increment, postfix, false)),
              new IrReturn(Bin(IrBinaryOp.LogicalAnd, Holds(R(old), postfix ? start : next), Holds(Element(items, I(1)), next)))));
          }

    var profile = AllProfiles.Single(candidate => candidate.Standard == standard);
    var module = Legalize(new("Steps", functions), profile);
    Assert.That(functions.Select(function => Eval(module, function.Name)), Is.All.EqualTo(true));
    var calls = string.Concat(functions.Select(function => $"  if (!steps::{function.Name}()) std::cout << \"{function.Name} \";\n"));
    var output = CompileAndRun(module, profile, $"#include \"steps.hpp\"\n#include <iostream>\n\nint main() {{\n{calls}  std::cout << \"end\";\n}}\n", flags: ["-O0", "-fsanitize=undefined", "-fsanitize-trap=undefined"]);
    Assert.That(output.Trim(), Is.EqualTo("end"));
  }

  /// <summary>What stops a step leaves its place as it was; a closure, an enum and an array made in place are stepped where they are.</summary>
  [Test, Category("Slow")]
  public void StepsOfOtherPlaces_ComputeTheValueOfTheInterpreter([Values] CppStandard standard) {
    var ints = IrType.Array(IrType.I32);
    var (x, y, items, flag) = (L("x", IrType.I32), L("y", IrType.I32), L("items", ints), L("flag", IrType.Enum(_flags)));
    var flags = L("flags", IrType.Array(IrType.Enum(_flags)));
    var (word, next) = (L("word", IrType.U32), L("next", IrType.Function(IrType.I32)));
    var module = new IrModule("Steps", [
      Function("twice", IrType.I32, [x], new IrReturn(Bin(IrBinaryOp.Add, Bin(IrBinaryOp.Multiply, new IrStep(R(x), true, true, false), I(10)), new IrStep(R(x), true, true, false)))),
      // x = x++, where gcc warns of the operator and every warning is an error.
      Function("ownStep", IrType.I32, [x], new IrDeclare(word, new IrConvert(IrType.U32, R(x))),
        new IrReturn(new IrConvert(IrType.I32, Bin(IrBinaryOp.Add, new IrBind(word, new IrStep(R(word), true, true, false)), U(1))))),
      Function("checkedUp", IrType.I32, [x], new IrReturn(new IrStep(R(x), true, true, true))),
      Function("checkedElement", IrType.I32, [x], new IrDeclare(items, new IrNewArray(ints, I(2))), new IrStore(R(items), I(0), R(x)),
        new IrDeclare(y, new IrStep(Element(items, I(0)), false, true, true)), new IrReturn(Bin(IrBinaryOp.Subtract, R(y), Element(items, I(0))))),
      Function("elementAt", IrType.I32, [_at], new IrDeclare(items, new IrNewArray(ints, I(2))), new IrReturn(new IrStep(Element(items, R(_at)), true, false, false))),
      Function("made", IrType.I32, [_at], new IrReturn(new IrStep(new IrArrayLoad(new IrNewArray(ints, I(2)), R(_at)), false, false, false))),
      Function("enumElement", IrType.I32, [x], new IrDeclare(flags, new IrNewArray(flags.Type, I(1))), new IrDeclare(flag, new IrStep(new IrArrayLoad(R(flags), I(0)), true, false, false)),
        new IrReturn(Bin(IrBinaryOp.Add, R(x), new IrConvert(IrType.I32, R(flag))))),
      Function("shared", IrType.I32, [x], new IrDeclare(y, R(x)), new IrDeclare(next, new IrLambda(next.Type, [y], [], [], Block(new IrReturn(new IrStep(R(y), true, true, false))))),
        new IrExprStmt(new IrInvoke(IrType.I32, R(next), [])), new IrReturn(Bin(IrBinaryOp.Add, new IrInvoke(IrType.I32, R(next), []), R(y))))
    ]) { Types = [_flags] };
    var profile = AllProfiles.Single(candidate => candidate.Standard == standard);
    module = Legalize(module, profile);
    (string Name, int Argument)[] calls = [("twice", 4), ("twice", int.MaxValue), ("ownStep", 5), ("ownStep", -1), ("checkedUp", 6), ("checkedUp", int.MaxValue), ("checkedElement", 6), ("checkedElement", int.MinValue),
      ("elementAt", 1), ("elementAt", 2), ("elementAt", -1), ("made", 1), ("made", 2), ("enumElement", 8), ("shared", 3), ("shared", int.MaxValue)];
    string Expected((string Name, int Argument) call) {
      try {
        return $"{Eval(module, call.Name, call.Argument)}";
      } catch (Exception) {
        return "thrown";
      }
    }

    var shown = string.Concat(calls.Select(call => $"  show(steps::{Snake(call.Name)}, {(call.Argument == int.MinValue ? "-2147483647 - 1" : $"{call.Argument}")});\n"));
    var output = CompileAndRun(module, profile, $$"""
      #include "steps.hpp"
      #include <exception>
      #include <iostream>

      static void show(std::int32_t (*f)(std::int32_t), std::int32_t a) {
        try {
          std::cout << f(a) << '\n';
        } catch (const std::exception&) {
          std::cout << "thrown\n";
        }
      }

      int main() {
      {{shown}}}
      """, flags: ["-O0", "-fsanitize=undefined", "-fsanitize-trap=undefined"]);
    var expected = calls.Select(Expected).ToList();
    Assert.That(expected.Count(line => line == "thrown"), Is.EqualTo(5));
    Assert.That(output.ReplaceLineEndings("\n").Split('\n', StringSplitOptions.RemoveEmptyEntries), Is.EqualTo(expected));
  }

  /// <summary>Whether a value is a constant of its type; what is narrower than an <c>int</c> is compared as one.</summary>
  private static IrBinary Holds(IrExpr value, long constant)
    => value.Type.IsWideInteger ? Bin(IrBinaryOp.Equal, value, C(value.Type, constant)) : Bin(IrBinaryOp.Equal, new IrConvert(IrType.I32, value), I(constant));

  private static string Snake(string name) => string.Concat(name.Select(letter => char.IsUpper(letter) ? $"_{char.ToLowerInvariant(letter)}" : $"{letter}"));

  private static long[] Ends(IrType type) => type.IsSigned ? [0, -1, -1L << (type.Bits - 1), ~(-1L << (type.Bits - 1))] : [0, 1, type.Bits == 64 ? -1L : (1L << type.Bits) - 1];

  /// <summary>The C++ of the value of a function that returns it.</summary>
  private static string Returned(IrLocal parameter, IrExpr value) {
    var module = new IrModule("Steps", [Function("f", value.Type, [parameter], new IrReturn(value))]) { Types = [_flags] };
    var source = CppEmitter.Emit(module, CppProfile.Cpp20).Single(file => file.Path.EndsWith(".cpp", StringComparison.Ordinal)).Content;
    return source.Split('\n').Last(line => line.StartsWith("  return ", StringComparison.Ordinal))["  return ".Length..^1];
  }

}
