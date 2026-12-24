using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using NUnit.Framework;
using Polypiler.Core;
using Polypiler.Core.Backends.Jvm;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Jvm.JvmTestRunner;

namespace Polypiler.Tests.Backends.Jvm;

/// <summary>
/// Lists of numbers on the JVM (#3054): a growing primitive array for each element type, run by
/// <c>java -Xverify:all</c> and compared with the IR interpreter; other lists stay <c>ArrayList</c>.
/// </summary>
[TestFixture]
public sealed class JvmNumberListTests {

  private static readonly JvmEmitOptions _class = new() { PackageFormat = JvmPackageFormat.Class };

  private static readonly IrEnumType _color = new("Color", IrType.U8, [new("Red", 1), new("Blue", 200)], isFlags: false);

  /// <summary>Each element type, its list class and three values: the least, the greatest and one between.</summary>
  private static IEnumerable<(IrType Type, string Class, long[] Values)> Elements() {
    static long D(double value) => IrOperators.Bits(IrType.F64, value);
    static long F(float value) => IrOperators.Bits(IrType.F32, value);
    yield return (IrType.Bool, "BooleanList", [0, 1, 1]);
    yield return (IrType.I8, "ByteList", [sbyte.MinValue, sbyte.MaxValue, -1]);
    yield return (IrType.U8, "ByteList", [0, 255, 128]);
    yield return (IrType.I16, "ShortList", [short.MinValue, short.MaxValue, -1]);
    yield return (IrType.U16, "CharList", [0, 65535, 32768]);
    yield return (IrType.I32, "IntList", [int.MinValue, int.MaxValue, -1]);
    yield return (IrType.U32, "IntList", [0, uint.MaxValue, 0x80000000]);
    yield return (IrType.I64, "LongList", [long.MinValue, long.MaxValue, -1]);
    yield return (IrType.U64, "LongList", [0, -1, long.MinValue]);
    yield return (IrType.F32, "FloatList", [F(float.MinValue), F(float.PositiveInfinity), F(0.5f)]);
    yield return (IrType.F64, "DoubleList", [D(double.MinValue), D(double.Epsilon), D(0.5)]);
    yield return (IrType.Enum(_color), "ByteList", [1, 200, 1]);
  }

  private static IEnumerable<TestCaseData> ElementsAndProfiles()
    => Elements().SelectMany(element => JvmProfile.Names.Select(name => new TestCaseData(element.Type, element.Class, element.Values, JvmProfile.Parse(name)).SetArgDisplayNames(element.Type.ToString(), name)));

  private static IrCollection Op(IrCollectionOp op, IrType type, params IrExpr[] arguments) => new(op, type, arguments);

  private static IrStmt Do(IrCollectionOp op, params IrExpr[] arguments) => new IrExprStmt(Op(op, IrType.Void, arguments));

  private static IrExpr Count(IrLocal list) => Op(IrCollectionOp.ListCount, IrType.I32, R(list));

  private static IrExpr Get(IrLocal list, IrExpr index) => Op(IrCollectionOp.ListGet, list.Type.Element!, R(list), index);

  /// <summary>The number of an observation is appended to the text of the function, each on its own line.</summary>
  private static IrModule Observing(IrType element, params (string Name, IrExpr Value)[] results)
    => new("Lists", [.. results.Select(result => Function(result.Name, result.Value.Type, [], new IrReturn(result.Value)))]) { Types = element.IsEnum ? [_color] : [] };

  /// <summary>What Java prints for the static methods without parameters, one line each; the class and the text of an exception where one throws.</summary>
  private static string[] Java(IrModule module, JvmProfile? profile = null, params string[] calls) {
    Assert.That(JvmEmitter.Check(module, profile), Is.Empty);
    var text = new StringBuilder();
    foreach (var call in calls)
      text.Append(CultureInfo.InvariantCulture, $"    try {{ show({module.Name}.{call}); }} catch (RuntimeException problem) {{ System.out.println(problem.getClass().getName() + \": \" + problem.getMessage()); }}\n");
    return RunHarness(JvmEmitter.Emit(module, profile), $$"""
      public class Harness {
        static void show(double value) { System.out.println(Long.toHexString(Double.doubleToRawLongBits(value))); }
        static void show(float value) { System.out.println(Integer.toHexString(Float.floatToRawIntBits(value))); }
        static void show(long value) { System.out.println(value); }
        static void show(int value) { System.out.println(value); }
        static void show(short value) { System.out.println(value); }
        static void show(byte value) { System.out.println(value); }
        static void show(char value) { System.out.println((int)value); }
        static void show(boolean value) { System.out.println(value ? 1 : 0); }
        public static void main(String[] args) {
      {{text}}
        }
      }
      """).Split('\n');
  }

  /// <summary>A value as the harness prints it: the bits of Java's signed type.</summary>
  private static string Printed(IrType type, long bits) => type.Integral.Kind switch {
    IrTypeKind.F64 => bits.ToString("x", CultureInfo.InvariantCulture),
    IrTypeKind.F32 => ((int)bits).ToString("x", CultureInfo.InvariantCulture),
    IrTypeKind.U8 => ((sbyte)bits).ToString(CultureInfo.InvariantCulture),
    IrTypeKind.U32 => ((int)bits).ToString(CultureInfo.InvariantCulture),
    _ => bits.ToString(CultureInfo.InvariantCulture)
  };

  private static string[] Classes(IrModule module, JvmEmitOptions? options = null)
    => [.. JvmEmitter.Emit(module, null, options ?? _class).Select(file => file.Path)];

  /// <summary>Every operation on a list of an element type: what each function gives follows from the contract of the operation.</summary>
  [TestCaseSource(nameof(ElementsAndProfiles))]
  public void EveryOperation_OnEveryElementType(IrType element, string listClass, long[] values, JvmProfile profile) {
    var listType = IrType.List(element);
    var arrayType = IrType.Array(element);
    var list = L("list", listType);
    var array = L("array", arrayType);
    var last = L("last", IrType.Optional(element));
    var item = L("item", element);
    var seen = L("seen", element);
    IrExpr V(int index) => C(element, values[index]);
    var make = new IrDeclare(list, Op(IrCollectionOp.ListOf, listType, V(0), V(1), V(2)));
    IrFunction F(string name, IrType type, params IrStmt[] body) => Function(name, type, [], body);

    var module = new IrModule("Lists", [
      F("First", element, make, new IrReturn(Get(list, I(0)))),
      F("Greatest", element, make, new IrReturn(Get(list, I(1)))),
      F("Set", element, make, Do(IrCollectionOp.ListSet, R(list), I(0), V(1)), new IrReturn(Get(list, I(0)))),
      F("Added", element, new IrDeclare(list, Op(IrCollectionOp.ListNew, listType)), Do(IrCollectionOp.ListAdd, R(list), V(1)), new IrReturn(Get(list, I(0)))),
      F("Inserted", element, make, Do(IrCollectionOp.ListInsert, R(list), I(0), V(1)), new IrReturn(Get(list, I(0)))),
      F("Moved", element, make, Do(IrCollectionOp.ListInsert, R(list), I(0), V(1)), new IrReturn(Get(list, I(1)))),
      F("Removed", element, make, Do(IrCollectionOp.ListRemoveAt, R(list), I(0)), new IrReturn(Get(list, I(0)))),
      F("Popped", element, make, Do(IrCollectionOp.ListRemoveAt, R(list), I(2)), new IrDeclare(last, Op(IrCollectionOp.ListRemoveLast, last.Type, R(list))), new IrReturn(new IrUnwrap(R(last)))),
      F("Left", IrType.I32, make, new IrExprStmt(Op(IrCollectionOp.ListRemoveLast, last.Type, R(list))), new IrReturn(Count(list))),
      F("None", IrType.Bool, new IrDeclare(list, Op(IrCollectionOp.ListNew, listType)), new IrReturn(new IrIsNone(Op(IrCollectionOp.ListRemoveLast, last.Type, R(list))))),
      F("Cleared", IrType.I32, make, Do(IrCollectionOp.ListClear, R(list)), new IrReturn(Count(list))),
      F("Contains", IrType.Bool, make, new IrReturn(Op(IrCollectionOp.ListContains, IrType.Bool, R(list), V(1)))),
      F("Includes", IrType.Bool, make, Do(IrCollectionOp.ListClear, R(list)), new IrReturn(Op(IrCollectionOp.ListIncludesSameValueZero, IrType.Bool, R(list), V(1)))),
      F("Equal", IrType.I32, make, new IrReturn(Op(IrCollectionOp.ListIndexOfEquals, IrType.I32, R(list), V(1)))),
      F("Strict", IrType.I32, make, Do(IrCollectionOp.ListRemoveAt, R(list), I(0)), new IrReturn(Op(IrCollectionOp.ListIndexOfStrict, IrType.I32, R(list), V(0)))),
      F("Copied", element, make, new IrDeclare(array, Op(IrCollectionOp.ListCopyToArray, arrayType, R(list))), Do(IrCollectionOp.ListSet, R(list), I(1), V(0)), new IrReturn(new IrArrayLoad(R(array), I(1)))),
      F("CopiedLength", IrType.I32, make, Do(IrCollectionOp.ListAdd, R(list), V(0)), new IrDeclare(array, Op(IrCollectionOp.ListCopyToArray, arrayType, R(list))), new IrReturn(new IrArrayLength(R(array)))),
      F("FromArray", element,
        new IrDeclare(array, new IrNewArray(arrayType, I(2))),
        new IrStore(R(array), I(1), V(1)),
        new IrDeclare(list, Op(IrCollectionOp.ListFromArray, listType, R(array))),
        new IrStore(R(array), I(1), V(0)),
        new IrReturn(Get(list, I(1)))),
      F("Walked", element, make, new IrDeclare(seen, V(0)), new IrForEachCollection(R(list), EnumerationMode.Checked, item, null, Block(new IrAssign(seen, R(item)))), new IrReturn(R(seen)))
    ]) { Types = element.IsEnum ? [_color] : [] };

    // The least value is sought in Strict after it is removed: only a type whose third value repeats it still has it.
    var first = Printed(element, values[0]);
    var greatest = Printed(element, values[1]);
    var strict = element.IsEnum ? "1" : "-1";
    var output = Java(module, profile, [.. module.Functions.Select(function => function.Name + "()")]);
    Assert.That(output, Is.EqualTo(new[] {
      first, greatest, greatest, greatest, greatest, first, greatest, greatest, "2", "1", "0", "1", "0", "1", strict, greatest, "4", greatest, Printed(element, values[2])
    }));
    Assert.That(Classes(module), Is.EqualTo(new[] { "Lists.class", $"Lists${listClass}.class" }));
  }

  /// <summary>The array behind the list grows as it is full: the sizes around its first and its second capacity, and a large one.</summary>
  [TestCase(0)]
  [TestCase(1)]
  [TestCase(8)]
  [TestCase(9)]
  [TestCase(16)]
  [TestCase(17)]
  [TestCase(1000)]
  public void Growing_KeepsEveryElement(int count) {
    var list = L("list", IrType.List(IrType.I32));
    var at = L("at", IrType.I32);
    var sum = L("sum", IrType.I32);
    IrStmt Each(params IrStmt[] body) => Block(new IrAssign(at, I(0)), new IrWhile(Bin(IrBinaryOp.Less, R(at), I(count)), Block([.. body, new IrAssign(at, Bin(IrBinaryOp.Add, R(at), I(1)))])));
    var module = new IrModule("Lists", [
      Function("Run", IrType.I32, [],
        new IrDeclare(at, I(0)),
        new IrDeclare(sum, I(0)),
        new IrDeclare(list, Op(IrCollectionOp.ListNew, list.Type)),
        Each(Do(IrCollectionOp.ListAdd, R(list), R(at))),
        Each(Do(IrCollectionOp.ListInsert, R(list), R(at), I(7))),
        Each(new IrAssign(sum, Bin(IrBinaryOp.Add, Bin(IrBinaryOp.Multiply, R(sum), I(31)), Bin(IrBinaryOp.Add, Get(list, R(at)), Get(list, Bin(IrBinaryOp.Add, R(at), I(count))))))),
        new IrReturn(Bin(IrBinaryOp.Add, R(sum), Count(list))))
    ]);
    var expected = 0;
    for (var index = 0; index < count; ++index)
      expected = unchecked(expected * 31 + 7 + index);
    Assert.That(Java(module, null, "Run()"), Is.EqualTo(new[] { unchecked(expected + 2 * count).ToString(CultureInfo.InvariantCulture) }));
  }

  /// <summary>An index outside the list is refused, also where the array behind it is longer.</summary>
  [TestCase(IrCollectionOp.ListGet, new[] { "10", "30", "-1/3", "3/3" })]
  [TestCase(IrCollectionOp.ListSet, new[] { "99", "99", "-1/3", "3/3" })]
  [TestCase(IrCollectionOp.ListRemoveAt, new[] { "20", "10", "-1/3", "3/3" })]
  [TestCase(IrCollectionOp.ListInsert, new[] { "99", "10", "-1/4", "10" })]
  public void Index_OnAndOutsideTheLimits(IrCollectionOp op, string[] expected) {
    var list = L("list", IrType.List(IrType.I32));
    var at = L("at", IrType.I32);
    IrStmt[] act = op switch {
      IrCollectionOp.ListGet => [new IrReturn(Get(list, R(at)))],
      IrCollectionOp.ListSet => [Do(op, R(list), R(at), I(99)), new IrReturn(Get(list, R(at)))],
      IrCollectionOp.ListInsert => [Do(op, R(list), R(at), I(99)), new IrReturn(Get(list, I(0)))],
      _ => [Do(op, R(list), R(at)), new IrReturn(Get(list, I(0)))]
    };
    var module = new IrModule("Lists", [Function("Run", IrType.I32, [at],
      [new IrDeclare(list, Op(IrCollectionOp.ListNew, list.Type)), .. new[] { 10, 20, 30 }.Select(value => Do(IrCollectionOp.ListAdd, R(list), I(value))), .. act])]);
    var output = Java(module, null, "Run(0)", "Run(2)", "Run(-1)", "Run(3)");
    Assert.That(output, Is.EqualTo(expected.Select(text => text.Split('/') is [var index, var length] ? $"java.lang.IndexOutOfBoundsException: Index {index} out of bounds for length {length}" : text)));
  }

  private static IEnumerable<TestCaseData> Floats() {
    foreach (var element in new[] { IrType.F32, IrType.F64 })
      foreach (var op in new[] { IrCollectionOp.ListIndexOfStrict, IrCollectionOp.ListIndexOfEquals, IrCollectionOp.ListContains, IrCollectionOp.ListIncludesSameValueZero })
        yield return new TestCaseData(element, op).SetArgDisplayNames(element.ToString(), op.ToString());
  }

  /// <summary>A NaN is found by <c>Equals</c> and not by <c>==</c>, the zeros are found as each other by both, and an absent number by none.</summary>
  [TestCaseSource(nameof(Floats))]
  public void Search_OfNaNAndZeros(IrType element, IrCollectionOp op) {
    var type = IrType.List(element);
    IrConst V(double value) => element == IrType.F32 ? F32((float)value) : F64(value);
    IrExpr Find(double value) => Op(op, op is IrCollectionOp.ListContains or IrCollectionOp.ListIncludesSameValueZero ? IrType.Bool : IrType.I32, Op(IrCollectionOp.ListOf, type, V(1.5), V(double.NaN), V(-0.0)), V(value));
    var module = Observing(element, ("Nan", Find(double.NaN)), ("Zero", Find(0.0)), ("Negative", Find(-0.0)), ("One", Find(1.5)), ("Absent", Find(2)), ("Kept", Op(IrCollectionOp.ListGet, element, Op(IrCollectionOp.ListOf, type, V(-0.0)), I(0))));
    var kept = element == IrType.F32 ? "80000000" : "8000000000000000";
    string[] expected = op switch {
      IrCollectionOp.ListIndexOfStrict => ["-1", "2", "2", "0", "-1", kept],
      IrCollectionOp.ListIndexOfEquals => ["1", "2", "2", "0", "-1", kept],
      _ => ["1", "1", "1", "1", "0", kept]
    };
    Assert.That(Java(module, null, "Nan()", "Zero()", "Negative()", "One()", "Absent()", "Kept()"), Is.EqualTo(expected));
  }

  /// <summary>
  /// A loop over 1, 2, 3 that adds up its elements and changes the list at the element 3, the last: a live one goes on over
  /// what is added, a checked one throws at the next step whatever the change was.
  /// </summary>
  [TestCase(EnumerationMode.Live, IrCollectionOp.ListAdd, "10")]
  [TestCase(EnumerationMode.Live, IrCollectionOp.ListSet, "6")]
  [TestCase(EnumerationMode.Live, IrCollectionOp.ListClear, "6")]
  [TestCase(EnumerationMode.Checked, IrCollectionOp.ListCount, "6")]
  [TestCase(EnumerationMode.Checked, IrCollectionOp.ListAdd, null)]
  [TestCase(EnumerationMode.Checked, IrCollectionOp.ListSet, null)]
  [TestCase(EnumerationMode.Checked, IrCollectionOp.ListInsert, null)]
  [TestCase(EnumerationMode.Checked, IrCollectionOp.ListRemoveAt, null)]
  [TestCase(EnumerationMode.Checked, IrCollectionOp.ListRemoveLast, null)]
  [TestCase(EnumerationMode.Checked, IrCollectionOp.ListClear, null)]
  public void Loop_ThatChangesItsList(EnumerationMode mode, IrCollectionOp change, string? expected) {
    var list = L("list", IrType.List(IrType.U8));
    var item = L("item", IrType.U8);
    var sum = L("sum", IrType.I32);
    var act = change switch {
      IrCollectionOp.ListAdd => Do(change, R(list), C(IrType.U8, 4)),
      IrCollectionOp.ListSet or IrCollectionOp.ListInsert => Do(change, R(list), I(0), C(IrType.U8, 9)),
      IrCollectionOp.ListRemoveAt => Do(change, R(list), I(0)),
      IrCollectionOp.ListRemoveLast => new IrExprStmt(Op(change, IrType.Optional(IrType.U8), R(list))),
      IrCollectionOp.ListCount => new IrExprStmt(Count(list)),
      _ => Do(change, R(list))
    };
    var module = new IrModule("Lists", [
      Function("Run", IrType.I32, [],
        new IrDeclare(sum, I(0)),
        new IrDeclare(list, Op(IrCollectionOp.ListOf, list.Type, C(IrType.U8, 1), C(IrType.U8, 2), C(IrType.U8, 3))),
        new IrForEachCollection(R(list), mode, item, null, Block(
          new IrAssign(sum, Bin(IrBinaryOp.Add, R(sum), new IrConvert(IrType.I32, R(item)))),
          new IrIf(Bin(IrBinaryOp.NotEqual, new IrConvert(IrType.I32, R(item)), I(3)), Block(new IrContinue()), null),
          act)),
        new IrReturn(R(sum)))
    ]);
    Assert.That(Java(module, null, "Run()"), Is.EqualTo(new[] { expected ?? "java.util.ConcurrentModificationException: null" }));
    if (expected is not null)
      Assert.That(IrInterpreter.Call(module, "Run", []), Is.EqualTo(int.Parse(expected, CultureInfo.InvariantCulture)));
  }

  /// <summary>Lists of references, optional numbers among them, need no box of their own: they stay <c>ArrayList</c>, and may hold lists of numbers.</summary>
  [Test]
  public void ListsOfReferences_StayArrayLists() {
    var names = L("names", IrType.List(IrType.String));
    var maybe = L("maybe", IrType.List(IrType.Optional(IrType.I32)));
    var module = new IrModule("Lists", [
      Function("Names", IrType.I32, [], new IrDeclare(names, Op(IrCollectionOp.ListOf, names.Type, new IrStrConst("a"))), new IrReturn(Count(names))),
      Function("Maybe", IrType.I32, [], new IrDeclare(maybe, Op(IrCollectionOp.ListOf, maybe.Type, new IrSome(I(5)))), new IrReturn(Count(maybe)))
    ]);
    Assert.That(Java(module, null, "Names()", "Maybe()"), Is.EqualTo(new[] { "1", "1" }));
    Assert.That(Classes(module), Is.EqualTo(new[] { "Lists.class" }));

    var rows = L("rows", IrType.List(IrType.List(IrType.I32)));
    var nested = new IrModule("Lists", [
      Function("Run", IrType.I32, [],
        new IrDeclare(rows, Op(IrCollectionOp.ListOf, rows.Type, Op(IrCollectionOp.ListOf, rows.Type.Element!, I(1)), Op(IrCollectionOp.ListOf, rows.Type.Element!, I(2), I(3)))),
        new IrReturn(Op(IrCollectionOp.ListGet, IrType.I32, Get(rows, I(1)), I(1))))
    ]);
    Assert.That(Java(nested, null, "Run()"), Is.EqualTo(new[] { "3" }));
  }

  /// <summary>An array made for the list only is kept, any other is copied: the caller may still write it.</summary>
  [Test]
  public void FreshArray_IsNotCopied() {
    var type = IrType.List(IrType.I32);
    var array = L("array", IrType.Array(IrType.I32));
    var other = L("other", type);
    IrModule From(IrLocal[] parameters, IrExpr source) => new("Lists", [Function("Run", IrType.I32, parameters, new IrReturn(Op(IrCollectionOp.ListCount, IrType.I32, Op(IrCollectionOp.ListFromArray, type, source))))]);
    static bool Copies(IrModule module) => Encoding.Latin1.GetString(JvmEmitter.Emit(module, null, _class)[0].GetBytes()).Contains("copyOf", StringComparison.Ordinal);

    var fresh = From([], new IrNewArray(array.Type, I(5)));
    Assert.That(Java(fresh, null, "Run()"), Is.EqualTo(new[] { "5" }));
    Assert.That(Copies(fresh), Is.False);
    Assert.That(Copies(From([other], Op(IrCollectionOp.ListCopyToArray, array.Type, R(other)))), Is.False);
    Assert.That(Copies(From([array], R(array))), Is.True);
  }

  /// <summary>A declared type that has the name of a list class keeps it: the list class takes a number.</summary>
  [Test]
  public void DeclaredTypeOfTheName_KeepsIt() {
    var pair = new IrStructType("Lists$IntList", [new IrField("X", IrType.I32, false)]);
    var held = L("held", IrType.Struct(pair));
    var module = Observing(IrType.I32, ("Run", Get(L("unused", IrType.List(IrType.I32)), I(0)))) with {
      Functions = [Function("Run", IrType.I32, [],
        new IrDeclare(held, new IrStructNew(held.Type, [I(4)])),
        new IrReturn(Bin(IrBinaryOp.Add, new IrFieldLoad(R(held), pair.Fields[0]), Op(IrCollectionOp.ListGet, IrType.I32, Op(IrCollectionOp.ListOf, IrType.List(IrType.I32), I(3)), I(0)))))],
      Types = [pair]
    };
    Assert.That(Java(module, null, "Run()"), Is.EqualTo(new[] { "7" }));
    Assert.That(Classes(module), Is.EquivalentTo(new[] { "Lists.class", "Lists$IntList.class", "Lists$IntList2.class" }));
  }

  /// <summary>What a Java program does with a list the translation gives it: the methods are those of a list, and the empty list has no last element.</summary>
  [Test]
  public void ListClass_UsedFromJava() {
    var type = IrType.List(IrType.I32);
    var list = L("list", type);
    var module = new IrModule("Lists", [Function("Same", type, [list], new IrReturn(R(list)))]);
    var output = RunHarness(JvmEmitter.Emit(module), """
      public class Harness {
        public static void main(String[] args) {
          Lists$IntList list = Lists.Same(Lists$IntList.of(1, 2, 3));
          list.add(4);
          System.out.println(java.util.Arrays.toString(list.toArray()) + " " + list.size() + " " + list.contains(4) + " " + list.removeLast());
          list.clear();
          try {
            list.removeLast();
          } catch (IndexOutOfBoundsException problem) {
            System.out.println(problem.getMessage() + ", " + list.size());
          }
        }
      }
      """);
    Assert.That(output, Is.EqualTo("[1, 2, 3, 4] 4 true 4\nIndex -1 out of bounds for length 0, 0"));
  }

  /// <summary>The list classes are entries of the jar, in the package of the module's class.</summary>
  [Test]
  public void ListClass_IsInThePackage() {
    var type = IrType.List(IrType.F64);
    var module = Observing(IrType.F64, ("Run", Op(IrCollectionOp.ListCount, IrType.I32, Op(IrCollectionOp.ListNew, type))));
    using var jar = new ZipArchive(new MemoryStream(JvmEmitter.Emit(module, null, new JvmEmitOptions { PackageName = "a.b" })[0].GetBytes()));
    Assert.That(jar.Entries.Select(entry => entry.FullName), Does.Contain("a/b/Lists$DoubleList.class"));
  }

}
