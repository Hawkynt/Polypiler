using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Backends.Testing;

/// <summary>
/// The cases of the closed tagged unions every backend that writes them is checked on (#1596, #1598,
/// #1599): a module whose public functions take and return plain values and make, test, read and
/// compare unions inside, with the calls and what the interpreter answers to each.
/// </summary>
internal static class UnionCases {

  /// <summary><c>union&lt;i32, str&gt;</c>: member 0 is the number, member 1 the string.</summary>
  public static readonly IrType NumberOrText = IrType.Union(IrType.I32, IrType.String);

  /// <summary><c>union&lt;bool, f64, i32, str&gt;</c>, four members in their canonical order.</summary>
  public static readonly IrType Four = IrType.Union(IrType.Bool, IrType.F64, IrType.I32, IrType.String);

  /// <summary>A struct of two fields.</summary>
  public static readonly IrStructType Point = new("Point", [new IrField("X", IrType.I32, false), new IrField("Y", IrType.F64, false)]);

  private static readonly IrField _boxValue = new("value", IrType.I32, false);

  private static readonly IrConstructor _boxConstructor = new("Box.ctor");

  /// <summary>A class with one field, which a constructor sets.</summary>
  public static readonly IrClassType Box = MakeBox();

  private static IrClassType MakeBox() {
    var box = new IrClassType("Box");
    box.Inherit(null, []);
    box.Define([_boxValue]);
    box.DefineMembers([_boxConstructor], [], [], []);
    return box;
  }

  /// <summary>A union of a struct, an optional number, an object and a string: every kind of member.</summary>
  public static readonly IrType Kinds = IrType.Union(IrType.Struct(Point), IrType.Optional(IrType.I32), IrType.Object(Box), IrType.String);

  /// <summary>A union of an optional number and a string, which can be compared.</summary>
  public static readonly IrType OptionalOrText = IrType.Union(IrType.Optional(IrType.I32), IrType.String);

  /// <summary>A union of an object and a string, whose objects compare by identity.</summary>
  public static readonly IrType BoxOrText = IrType.Union(IrType.Object(Box), IrType.String);

  /// <summary>The constructor of <see cref="Box"/>, which a module that makes one has to have.</summary>
  public static IrFunction BoxConstructor() {
    var self = new IrLocal("this", IrType.Object(Box));
    return new IrFunction("Box.ctor", false, IrType.Void, [self], [], new IrBlock([new IrFieldStore(new IrLocalRef(self), _boxValue, I(4))]));
  }

  private static int Index(IrType union, IrType member) => union.UnionType!.Members.ToList().IndexOf(member);

  private static IrConst I(int value) => new(IrType.I32, value);

  private static IrLocal Which => new("which", IrType.I32);

  private static IrExpr Is(IrLocal local, int value) => new IrBinary(IrBinaryOp.Equal, new IrLocalRef(local), I(value));

  private static IrFunction Public(string name, IrType returns, IrLocal[] parameters, IrExpr result)
    => new(name, true, returns, parameters, [], new IrBlock([new IrReturn(result)]));

  /// <summary>A private function of a union that returns, by its argument, the member made by each branch in turn and the last one otherwise.</summary>
  private static IrFunction Maker(string name, IrType union, params (int Member, IrExpr Value)[] members) {
    var which = Which;
    var body = members.SkipLast(1).Select((member, index) => (IrStmt)new IrIf(Is(which, index), new IrBlock([new IrReturn(new IrUnionOf(union, member.Member, member.Value))]), null))
      .Append(new IrReturn(new IrUnionOf(union, members[^1].Member, members[^1].Value)));
    return new IrFunction(name, false, union, [which], [], new IrBlock([.. body]));
  }

  private static IrCall Made(string maker, IrType union, IrLocal which) => new(maker, union, [new IrLocalRef(which)]);

  /// <summary>The module of the cases.</summary>
  public static IrModule Module() {
    var which = Which;
    var (a, b) = (new IrLocal("a", IrType.I32), new IrLocal("b", IrType.I32));
    var u = new IrLocal("u", NumberOrText);
    var tested = new IrFunction("Tested", true, IrType.String, [which], [u], new IrBlock([
      new IrDeclare(u, Made("Make", NumberOrText, which)),
      new IrIf(new IrBinary(IrBinaryOp.Equal, new IrUnionTagOf(new IrLocalRef(u)), I(1)), new IrBlock([new IrReturn(new IrUnionValue(new IrLocalRef(u), 1) { IsTested = true })]), null),
      new IrReturn(new IrStrConst("number"))
    ]));
    var point = Index(Kinds, IrType.Struct(Point));
    var optional = Index(Kinds, IrType.Optional(IrType.I32));
    var box = Index(Kinds, IrType.Object(Box));
    var text = Index(Kinds, IrType.String);
    IrExpr Kind(int member) => new IrUnionValue(Made("Kind", Kinds, which), member);
    return new IrModule("Unions", [
      BoxConstructor(),
      Maker("Make", NumberOrText, (0, I(7)), (1, new IrStrConst("a"))),
      Public("Tag", IrType.I32, [which], new IrUnionTagOf(Made("Make", NumberOrText, which))),
      Public("Text", IrType.String, [which], new IrUnionValue(Made("Make", NumberOrText, which), 1)),
      Public("Amount", IrType.I32, [which], new IrUnionValue(Made("Make", NumberOrText, which), 0)),
      tested,
      Public("Same", IrType.Bool, [a, b], new IrBinary(IrBinaryOp.Equal, Made("Make", NumberOrText, a), Made("Make", NumberOrText, b))),
      Public("Differs", IrType.Bool, [a, b], new IrBinary(IrBinaryOp.NotEqual, Made("Make", NumberOrText, a), Made("Make", NumberOrText, b))),
      Maker("Pick", Four, (0, new IrConst(IrType.Bool, 1)), (1, new IrConst(IrType.F64, BitConverter.DoubleToInt64Bits(2.5))), (2, I(3)), (3, new IrStrConst("s"))),
      Public("FourTag", IrType.I32, [which], new IrUnionTagOf(Made("Pick", Four, which))),
      Public("FourDouble", IrType.F64, [which], new IrUnionValue(Made("Pick", Four, which), 1)),
      Maker("Kind", Kinds,
        (point, new IrStructNew(IrType.Struct(Point), [I(1), new IrConst(IrType.F64, BitConverter.DoubleToInt64Bits(1.5))])),
        (optional, new IrSome(I(9))), (optional, new IrNone(IrType.Optional(IrType.I32))),
        (box, new IrNew(IrType.Object(Box), _boxConstructor, [])), (box, new IrNull(IrType.Object(Box))),
        (text, new IrStrConst("t"))),
      Public("KindTag", IrType.I32, [which], new IrUnionTagOf(Made("Kind", Kinds, which))),
      Public("KindY", IrType.F64, [which], new IrFieldLoad(Kind(point), Point.Fields[1])),
      Public("KindNumber", IrType.I32, [which], new IrCoalesce(Kind(optional), I(-1))),
      Public("KindBoxed", IrType.I32, [which], new IrConditional(new IrIsNull(Kind(box)), I(-1), new IrFieldLoad(Kind(box), _boxValue))),
      Maker("Maybe", OptionalOrText, (0, new IrSome(I(5))), (0, new IrNone(IrType.Optional(IrType.I32))), (1, new IrStrConst("m"))),
      Public("SameMaybe", IrType.Bool, [a, b], new IrBinary(IrBinaryOp.Equal, Made("Maybe", OptionalOrText, a), Made("Maybe", OptionalOrText, b))),
      Maker("Boxed", BoxOrText, (0, new IrNew(IrType.Object(Box), _boxConstructor, [])), (0, new IrNull(IrType.Object(Box))), (1, new IrStrConst("b"))),
      Public("SameBox", IrType.Bool, [a, b], new IrBinary(IrBinaryOp.Equal, Made("Boxed", BoxOrText, a), Made("Boxed", BoxOrText, b)))
    ]) { Types = [Point, Box] };
  }

  /// <summary>The functions of the cases over unions of numbers, Booleans and strings alone.</summary>
  public static readonly string[] ScalarFunctions = ["Tag", "Text", "Amount", "Tested", "Same", "Differs", "FourTag", "FourDouble"];

  /// <summary>The module of the cases over unions of numbers, Booleans and strings alone, without the struct and the class.</summary>
  public static IrModule ScalarModule() {
    var module = Module();
    return module with { Functions = [.. module.Functions.Where(function => ScalarFunctions.Contains(function.Name) || function.Name is "Make" or "Pick")], Types = [] };
  }

  /// <summary>Every call of the cases: each function with each branch of its maker and one past them.</summary>
  public static IReadOnlyList<(string Function, int[] Arguments)> Calls() {
    var calls = new List<(string, int[])>();
    foreach (var function in new[] { "Tag", "Text", "Amount", "Tested" })
      calls.AddRange([(function, [0]), (function, [1])]);

    foreach (var function in new[] { "Same", "Differs" })
      calls.AddRange([(function, [0, 0]), (function, [0, 1]), (function, [1, 1])]);

    foreach (var function in new[] { "FourTag", "FourDouble" })
      calls.AddRange(Enumerable.Range(0, 4).Select(which => (function, new[] { which })));

    foreach (var function in new[] { "KindTag", "KindY", "KindNumber", "KindBoxed" })
      calls.AddRange(Enumerable.Range(0, 6).Select(which => (function, new[] { which })));

    calls.AddRange([("SameMaybe", [0, 0]), ("SameMaybe", [1, 1]), ("SameMaybe", [0, 1]), ("SameMaybe", [2, 2]), ("SameMaybe", [1, 2])]);
    calls.AddRange([("SameBox", [0, 0]), ("SameBox", [1, 1]), ("SameBox", [2, 2]), ("SameBox", [0, 2])]);
    return calls;
  }

  /// <summary>
  /// What the interpreter answers to a call, as the runners of the generated code write it: a number
  /// as JavaScript's <c>String</c> and Python's <c>str</c> write a double that holds an integer or 2.5,
  /// <c>true</c>/<c>false</c>, a string as it is, and <c>trap</c> for a call that traps with <c>InvalidCast</c>.
  /// </summary>
  public static string Expected(IrModule module, string function, int[] arguments) {
    try {
      return Show(IrInterpreter.Call(module, function, [.. arguments.Cast<object>()]));
    } catch (IrTrapException exception) when (exception.Trap == IrTrap.InvalidCast) {
      return "trap";
    }
  }

  /// <summary>A result as the runners write it.</summary>
  public static string Show(object? value) => value switch {
    bool truth => truth ? "true" : "false",
    double number => number.ToString(CultureInfo.InvariantCulture),
    _ => Convert.ToString(value, CultureInfo.InvariantCulture)!
  };

}
