using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using NUnit.Framework;
using Polypiler.Core.Backends.Jvm;
using Polypiler.Core.IR;
using Polypiler.Tests.Frontends.Jvm;
using static Polypiler.Tests.Backends.Jvm.JvmTestRunner;

namespace Polypiler.Tests.Backends.Jvm;

/// <summary>
/// Large first values of globals on the JVM (#3184): arrays of integer constants are decoded from strings, other values
/// from 256 nodes on have a method of their own; read back by <c>java -Xverify:all</c> and by the JVM frontend.
/// </summary>
[TestFixture]
public sealed class JvmInitializerTests {

  private static readonly IrType[] _integers = [IrType.I8, IrType.U8, IrType.I16, IrType.U16, IrType.I32, IrType.U32, IrType.I64, IrType.U64];

  private static readonly JvmEmitOptions _class = new() { PackageFormat = JvmPackageFormat.Class };

  private static readonly IrLocal _at = L("at", IrType.I32);

  private static IEnumerable<TestCaseData> Profiles() => JvmProfile.Names.Select(name => new TestCaseData(JvmProfile.Parse(name)).SetArgDisplayNames(name));

  private static IrIntrinsic ArrayOf(IrType element, params IrExpr[] elements) => new(IrIntrinsicOp.ArrayOf, IrType.Array(element), elements);

  private static IrCollection ListOf(IrType element, IEnumerable<IrExpr> elements) => new(IrCollectionOp.ListOf, IrType.List(element), [.. elements]);

  /// <summary>Constants of the type: its limits, 0, -1, then every size of number.</summary>
  private static IrConst[] Constants(IrType element, int count)
    => [.. new[] { long.MinValue, long.MaxValue, 0, -1 }
      .Concat(Enumerable.Range(0, count).Select(index => index * unchecked((long)0x9E3779B97F4A7C15) >> (index % 64)))
      .Take(count).Select(value => new IrConst(element, IrOperators.Wrap(element, value)))];

  /// <summary>The value as Java prints it: an unsigned one has the bits of Java's signed type, <c>u16</c> is a <c>char</c>.</summary>
  private static long Java(IrConst constant) => constant.Type.Kind switch {
    IrTypeKind.U8 => (sbyte)constant.Value,
    IrTypeKind.U32 => (int)constant.Value,
    _ => constant.Value
  };

  /// <summary>The rows <c>{ 3 * i, 3 * i + 1 }</c> of a list.</summary>
  private static IrCollection Pairs(int count)
    => ListOf(IrType.Array(IrType.I32), Enumerable.Range(0, count).Select(index => ArrayOf(IrType.I32, I(3 * index), I((3 * index) + 1))));

  private static IrModule Module(IReadOnlyList<IrGlobal> globals, params IrFunction[] functions) => new("Values", functions) { Globals = globals };

  /// <summary>The function <c>name(at)</c>: an element of an array global.</summary>
  private static IrFunction Element(string name, IrGlobal global) => Function(name, global.Type.Element!, [_at], new IrReturn(new IrArrayLoad(new IrGlobalRef(global), R(_at))));

  /// <summary>The function <c>name(at, column)</c>: a number of a list of rows.</summary>
  private static IrFunction Cell(string name, IrGlobal global) {
    var column = L("column", IrType.I32);
    var row = global.Type.Element!;
    return Function(name, row.Element!, [_at, column], new IrReturn(new IrArrayLoad(new IrCollection(IrCollectionOp.ListGet, row, [new IrGlobalRef(global), R(_at)]), R(column))));
  }

  /// <summary>The bytes of the only class, a character each: the names of its methods are in there as they are.</summary>
  private static string ClassText(IrModule module) => Encoding.Latin1.GetString(JvmEmitter.Emit(module, null, _class).Single(file => file.Path == "Values.class").GetBytes());

  private static string Run(IrModule module, string statements, JvmProfile? profile = null) {
    Assert.That(JvmEmitter.Check(module, profile), Is.Empty);
    return RunHarness(JvmEmitter.Emit(module, profile), $$"""
      public class Harness {
        public static void main(String[] args) {
          StringBuilder text = new StringBuilder();
          {{statements}}
          System.out.print(text.toString().trim());
        }
      }
      """);
  }

  private static string Loop(string function, int count) => $"for (int at = 0; at < {count}; ++at) text.append((long)Values.{function}(at)).append(' ');";

  private static string Written(IEnumerable<IrConst> constants) => string.Join(' ', constants.Select(Java));

  /// <summary>Test design 1, 2 and 13: an array of every integer type at its limits, one of 4,096 elements, in every profile.</summary>
  [TestCaseSource(nameof(Profiles))]
  public void ArrayOfConstants_OfEveryIntegerType_HasItsElements(JvmProfile profile) {
    var values = _integers.Select(element => Constants(element, 40)).Append(Constants(IrType.I16, 4096)).ToArray();
    var globals = values.Select((elements, index) => new IrGlobal($"G{index}", IrType.Array(elements[0].Type), ArrayOf(elements[0].Type, elements))).ToArray();
    var module = Module(globals, [.. globals.Select((global, index) => Element($"T{index}", global))]);
    var output = Run(module, string.Concat(values.Select((elements, index) => Loop($"T{index}", elements.Length))), profile);
    Assert.That(output, Is.EqualTo(string.Join(' ', values.Select(Written))));
  }

  /// <summary>Test design 3: 32 constants are decoded, 31 are stored.</summary>
  [TestCase(31, false)]
  [TestCase(32, true)]
  public void ArrayOfConstants_AtTheSizeDecoded_HasAHelper(int count, bool decoded) {
    var values = Constants(IrType.I32, count);
    var global = new IrGlobal("G", IrType.Array(IrType.I32), ArrayOf(IrType.I32, values));
    var module = Module([global], Element("T", global));
    Assert.That(ClassText(module).Contains("$table_I", StringComparison.Ordinal), Is.EqualTo(decoded));
    Assert.That(Run(module, Loop("T", count)), Is.EqualTo(Written(values)));
  }

  /// <summary>Test design 4: an element that is computed keeps the array stored, and has its value.</summary>
  [Test]
  public void ArrayWithAComputedElement_IsStored() {
    var before = new IrGlobal("Before", IrType.I32, I(77));
    var global = new IrGlobal("G", IrType.Array(IrType.I32), ArrayOf(IrType.I32, [.. Enumerable.Repeat(I(5), 31), new IrGlobalRef(before)]));
    var module = Module([before, global], Element("T", global));
    Assert.That(ClassText(module), Does.Not.Contain("$table_"));
    Assert.That(Run(module, Loop("T", 32)), Is.EqualTo(string.Concat(Enumerable.Repeat("5 ", 31)) + "77"));
  }

  /// <summary>Test design 5: numbers with a point, truth values and texts are stored in the class initializer at any size.</summary>
  [Test]
  public void ArrayOfOtherConstants_IsStoredInTheClassInitializer() {
    var doubles = new IrGlobal("D", IrType.Array(IrType.F64), ArrayOf(IrType.F64, [.. Enumerable.Range(0, 300).Select(index => new IrConst(IrType.F64, IrOperators.Bits(IrType.F64, index / 4.0)))]));
    var truths = new IrGlobal("B", IrType.Array(IrType.Bool), ArrayOf(IrType.Bool, [.. Enumerable.Range(0, 32).Select(index => new IrConst(IrType.Bool, index % 3 == 0 ? 1 : 0))]));
    var texts = new IrGlobal("S", IrType.Array(IrType.String), ArrayOf(IrType.String, [.. Enumerable.Range(0, 300).Select(index => new IrStrConst("t" + index))]));
    var module = Module([doubles, truths, texts], Element("T0", doubles), Element("T1", truths), Element("T2", texts));
    Assert.That(ClassText(module), Does.Not.Contain("$table_").And.Not.Contain("$init_"));
    var output = Run(module, """
      double sum = 0; for (int at = 0; at < 300; ++at) sum += Values.T0(at);
          int count = 0; for (int at = 0; at < 32; ++at) if (Values.T1(at)) ++count;
          text.append(sum).append(' ').append(count).append(' ').append(Values.T2(299));
      """);
    Assert.That(output, Is.EqualTo("11212.5 11 t299"));
  }

  /// <summary>Test design 6: the rows of a list are decoded one by one.</summary>
  [Test]
  public void RowsOfConstants_InAList_AreDecoded() {
    var rows = Enumerable.Range(0, 4).Select(row => Enumerable.Range(0, 32).Select(column => new IrConst(IrType.U8, ((row * 71) + (column * 7)) & 0xFF)).ToArray()).ToArray();
    var global = new IrGlobal("G", IrType.List(IrType.Array(IrType.U8)), ListOf(IrType.Array(IrType.U8), rows.Select(row => ArrayOf(IrType.U8, row))));
    var module = Module([global], Cell("T", global));
    Assert.That(ClassText(module), Does.Contain("$table_B"));
    Assert.That(Run(module, "for (int at = 0; at < 4; ++at) for (int column = 0; column < 32; ++column) text.append((long)Values.T(at, column)).append(' ');"), Is.EqualTo(Written(rows.SelectMany(row => row))));
  }

  /// <summary>Test design 7: a list of 254 numbers has 255 nodes and stays in the class initializer, one more has a method.</summary>
  [TestCase(254, false)]
  [TestCase(255, true)]
  public void Value_AtTheSizeOfAMethod_HasItsOwn(int numbers, bool own) {
    var global = new IrGlobal("G", IrType.List(IrType.I32), ListOf(IrType.I32, Enumerable.Range(0, numbers).Select(index => I(index * index))));
    var module = Module([global], Function("T", IrType.I32, [_at], new IrReturn(new IrCollection(IrCollectionOp.ListGet, IrType.I32, [new IrGlobalRef(global), R(_at)]))));
    Assert.That(ClassText(module).Contains("$init_G", StringComparison.Ordinal), Is.EqualTo(own));
    Assert.That(Run(module, Loop("T", numbers)), Is.EqualTo(string.Join(' ', Enumerable.Range(0, numbers).Select(index => index * index))));
  }

  /// <summary>Test design 8: a value made by a method sees the globals before it, and the ones after it see that value.</summary>
  [Test]
  public void ValuesOfGlobals_AreMadeInTheirOrder() {
    var first = new IrGlobal("First", IrType.I32, I(1000));
    var sum = Enumerable.Range(0, 200).Aggregate((IrExpr)new IrGlobalRef(first), (total, index) => Bin(IrBinaryOp.Add, total, I(index)));
    var second = new IrGlobal("Second", IrType.I32, sum);
    var third = new IrGlobal("Third", IrType.I32, Bin(IrBinaryOp.Multiply, new IrGlobalRef(second), I(2)));
    var module = Module([first, second, third], Function("T", IrType.I32, [], new IrReturn(new IrGlobalRef(third))));
    Assert.That(ClassText(module), Does.Contain("$init_Second").And.Not.Contain("$init_Third"));
    Assert.That(Run(module, "text.append(Values.T());"), Is.EqualTo("41800"));
  }

  /// <summary>Test design 9: two lists that are too long for one method together load.</summary>
  [TestCaseSource(nameof(Profiles))]
  public void Lists_TooLongForOneMethodTogether_HaveTheirElements(JvmProfile profile) {
    var (one, two) = (new IrGlobal("One", IrType.List(IrType.Array(IrType.I32)), Pairs(2500)), new IrGlobal("Two", IrType.List(IrType.Array(IrType.I32)), Pairs(2400)));
    var module = Module([one, two], Cell("T0", one), Cell("T1", two));
    var output = Run(module, "for (int at = 0; at < 2500; ++at) for (int column = 0; column < 2; ++column) text.append(Values.T0(at, column) - 3 * at).append(at < 2400 ? Values.T1(at, column) - 3 * at : 9);", profile);
    Assert.That(output, Is.EqualTo(string.Concat(Enumerable.Repeat("0011", 2400)) + string.Concat(Enumerable.Repeat("0919", 100))));
  }

  /// <summary>Test design 10: a list that is too long by itself is refused, and the message names its method.</summary>
  [Test]
  public void List_TooLongByItself_IsRefused() {
    var global = new IrGlobal("Long", IrType.List(IrType.Array(IrType.I32)), Pairs(9000));
    var problems = JvmEmitter.Check(Module([global], Cell("T", global)));
    Assert.That(problems.Select(problem => problem.Code), Is.EqualTo(new[] { JvmEmitter.UnsupportedConstructCode }));
    Assert.That(problems[0].Message, Does.Match(@"^the code of 'Values\.\$init_Long' has \d+ bytes, a method of the JVM holds 65535$"));
  }

  /// <summary>Test design 11: an array of constants in the body of a function stays stored.</summary>
  [Test]
  public void ArrayOfConstants_InAFunction_IsStored() {
    var values = Constants(IrType.I32, 32);
    var module = Module([], Function("T", IrType.I32, [_at], new IrReturn(new IrArrayLoad(ArrayOf(IrType.I32, values), R(_at)))));
    Assert.That(ClassText(module), Does.Not.Contain("$table_"));
    Assert.That(Run(module, Loop("T", 32)), Is.EqualTo(Written(values)));
  }

  /// <summary>Test design 12: the JVM frontend reads the elements of a decoded array of a global.</summary>
  [Test]
  public void ArrayOfConstants_ReadByTheFrontend_HasItsElements() {
    var values = Constants(IrType.I16, 4096);
    var global = new IrGlobal("G", IrType.Array(IrType.I16), ArrayOf(IrType.I16, values));
    var bytes = JvmEmitter.Emit(Module([global], Element("T", global)), null, _class).Single().GetBytes();
    var lifted = JvmTestHarness.ImportAndVerify("Values.class", bytes);
    foreach (var position in new[] { 0, 1, 2, 3, 100, 4095 })
      Assert.That(Convert.ToInt64(IrInterpreter.Call(lifted, "T", [position])), Is.EqualTo(values[position].Value), $"T[{position}]");
  }

}
