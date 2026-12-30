using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Cpp.CppTestHarness;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>
/// The searches of a list in C++: each finds an element by the equality it has in the IR.
/// </summary>
[TestFixture]
public sealed class CppListSearchTests {

  private static readonly IrCollectionOp[] _searches = [IrCollectionOp.ListContains, IrCollectionOp.ListIndexOfEquals, IrCollectionOp.ListIndexOfStrict, IrCollectionOp.ListIncludesSameValueZero];

  /// <summary>What a list may hold: the elements, of which the last is searched for as a value of its own.</summary>
  private static (IrType Element, IrExpr[] Values, IrTypeDeclaration[] Types) Case(string elements) {
    var pair = new IrStructType("Pair");
    pair.Define([new("x", IrType.F64, false), new("y", IrType.I32, false)]);
    IrExpr Pair(double x, long y) => new IrStructNew(IrType.Struct(pair), [F64(x), I(y)]);
    IrExpr Some(IrExpr value) => new IrSome(value);
    return elements switch {
      "int" => (IrType.I32, [I(3), I(-5), I(3)], []),
      "bool" => (IrType.Bool, [B(false), B(true), B(true)], []),
      "text" => (IrType.String, [new IrStrConst("a"), new IrStrConst("bc"), new IrStrConst("bc")], []),
      "double" => (IrType.F64, [F64(1.5), F64(-0.0), F64(0.0)], []),
      "doubleNaN" => (IrType.F64, [F64(1.5), F64(double.NaN), F64(double.NaN)], []),
      "floatNaN" => (IrType.F32, [F32(1.5f), F32(float.NaN), F32(float.NaN)], []),
      "optionalInt" => (IrType.Optional(IrType.I32), [Some(I(3)), new IrNone(IrType.Optional(IrType.I32)), Some(I(4)), Some(I(4))], []),
      "optionalNone" => (IrType.Optional(IrType.F64), [Some(F64(3)), new IrNone(IrType.Optional(IrType.F64)), new IrNone(IrType.Optional(IrType.F64))], []),
      "optionalNaN" => (IrType.Optional(IrType.F64), [new IrNone(IrType.Optional(IrType.F64)), Some(F64(double.NaN)), Some(F64(double.NaN))], []),
      "struct" => (IrType.Struct(pair), [Pair(1, 2), Pair(double.NaN, 4), Pair(double.NaN, 4)], [pair]),
      _ => throw new ArgumentOutOfRangeException(nameof(elements))
    };
  }

  /// <summary>Every search finds what the interpreter finds, and what is not there is not found.</summary>
  [TestCase("int"), TestCase("bool"), TestCase("text"), TestCase("double"), TestCase("doubleNaN"), TestCase("floatNaN")]
  [TestCase("optionalInt"), TestCase("optionalNone"), TestCase("optionalNaN"), TestCase("struct")]
  [Category("Slow")]
  public void ASearch_ComparesAsTheIrSays(string elements) {
    var (element, values, types) = Case(elements);
    var type = IrType.List(element);
    var list = L("list", type);
    var functions = (from op in _searches from held in new IrExpr[][] { values[..^1], [values[0]], [] } select (op, held)).Select((search, index) => Function($"f{index}", IrType.I32, [],
      new IrDeclare(list, new IrCollection(IrCollectionOp.ListOf, type, search.held)), new IrReturn(Number(search.op, R(list), values[^1])))).ToList();
    Run(new IrModule("Search", functions) { Types = types }, functions, null);
  }

  /// <summary>
  /// #4540: two records are equal by their fields, also in a list, in another record and in a generic function; a list in
  /// one, and an object of another class, only where they are the same one.
  /// </summary>
  [Test, Category("Slow")]
  public void ARecord_IsComparedByItsFields([Values] CppStandard standard) => GivesTheValuesOfDotNet("""
    using System.Collections.Generic;
    public sealed record Point(int X, double Y);
    public sealed record Outer(Point P, double? D);
    public sealed record Deep(Outer O, List<int> L);
    public readonly record struct Maybe(double? D, int X);
    public sealed class Mark { public int X; public Mark(int x) => X = x; }
    public static class Found {
      private static bool Same<T>(T a, T b) => EqualityComparer<T>.Default.Equals(a, b);
      private static List<Point> Points() { var l = new List<Point> { new Point(1, 2.0), new Point(3, double.NaN) }; return l; }
      private static double Real(int n) => n > 1 ? double.NaN : n;
      public static int Record(int n) => Points().IndexOf(new Point(n, double.NaN));
      public static int Contained(int n) => Points().Contains(new Point(n, 2.0)) ? 1 : 0;
      public static int Missing(int n) { var l = Points(); if (n > 1) l.Add(null); return l.IndexOf(null); }
      public static int Object(int n) { var m = new Mark(n); var l = new List<Mark> { new Mark(n), m }; return l.IndexOf(m); }
      public static int Inside(int n) => new Outer(new Point(3, 1.0), 1.0) == new Outer(new Point(n, 1.0), 1.0) ? 1 : 0;
      public static int InsideNull(int n) => new Outer(null, 1.0) == new Outer(n > 1 ? null : new Point(n, 1.0), 1.0) ? 1 : 0;
      public static int Optional(int n) => new Outer(null, double.NaN) == new Outer(null, Real(n)) ? 1 : 0;
      public static int InStruct(int n) => new Maybe(double.NaN, 1) == new Maybe(Real(n), 1) ? 1 : 0;
      public static int NoValue(int n) => new Maybe(null, 1) == new Maybe(Real(n), 1) ? 1 : 0;
      public static int Generic(int n) => Same(new Point(3, 1.0), new Point(n, 1.0)) ? 1 : 0;
      public static int OfList(int n) { var a = new List<int> { n }; var b = new List<int> { n }; return new Deep(null, a) == new Deep(null, n > 1 ? a : b) ? 1 : 0; }
      public static int WithList(int n) { var a = new List<int> { n }; var b = new List<int> { n }; var l = new List<Deep> { new Deep(new Outer(null, null), a) }; return l.IndexOf(new Deep(new Outer(null, null), n > 1 ? a : b)); }
    }
    """, "found", """
    Record: -1 1
    Contained: 1 0
    Missing: -1 2
    Object: 1 1
    Inside: 0 1
    InsideNull: 0 1
    Optional: 0 1
    InStruct: 0 1
    NoValue: 0 0
    Generic: 0 1
    OfList: 0 1
    WithList: -1 0
    """, [1, 3], standard);

  /// <summary>#4540: a generic definition that is given <c>null</c>, which has no type C++ could compare by.</summary>
  [Test, Category("Slow")]
  public void ARecordComparedWithNull_IsNotNull() {
    var point = new IrClassType("Point") { IsRecord = true };
    point.Define([]);
    point.DefineMembers([], [], [], []);
    var type = IrType.Object(point);
    var a = L("a", type);
    var functions = new[] { new IrGenericEquals(R(a), new IrNull(type)), new IrGenericEquals(new IrNull(type), R(a)), new IrGenericEquals(R(a), R(a)) }
      .Select((equality, index) => Function($"f{index}", IrType.I32, [], new IrDeclare(a, new IrNull(type)), new IrReturn(new IrConditional(equality, I(1), I(0))))).ToList();
    Run(new IrModule("Search", functions) { Types = [point] }, functions, "1 1 1 ");
  }

  /// <summary>A search as a number.</summary>
  private static IrExpr Number(IrCollectionOp op, IrExpr list, IrExpr sought) => op is IrCollectionOp.ListContains or IrCollectionOp.ListIncludesSameValueZero
    ? new IrConditional(new IrCollection(op, IrType.Bool, [list, sought]), I(1), I(0))
    : new IrCollection(op, IrType.I32, [list, sought]);

  /// <summary>Compares what functions without a parameter give in C++ with the interpreter, and with the values given.</summary>
  private static void Run(IrModule module, IReadOnlyList<IrFunction> functions, string? values, params CppProfile[] profiles) {
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var driver = $"#include \"search.hpp\"\n#include <iostream>\nint main() {{ {string.Concat(functions.Select(function => $"std::cout << search::{function.Name}() << ' ';"))} }}\n";
    var expected = string.Concat(functions.Select(function => Convert.ToString(Eval(module, function.Name), CultureInfo.InvariantCulture) + " "));
    if (values is not null)
      Assert.That(expected, Is.EqualTo(values));
    foreach (var profile in profiles is [] ? AllProfiles : profiles)
      Assert.That(CompileAndRun(Legalize(module, profile), profile, driver), Is.EqualTo(expected), profile.Standard.ToString());
  }

}
