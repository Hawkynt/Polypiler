using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using NUnit.Framework;
using Polypiler.Core.Backends.Jvm;
using Polypiler.Core.Frontends.Jvm;
using Polypiler.Core.IR;
using Polypiler.Tests.Frontends.Jvm;
using static Polypiler.Tests.Backends.Jvm.JvmTestRunner;

namespace Polypiler.Tests.Backends.Jvm;

/// <summary>
/// Constant tables on the JVM (#2969): from 32 elements on decoded from string constants, read back by
/// <c>java -Xverify:all</c> and by the JVM frontend, and the refusal of a method over 65,535 bytes of code.
/// </summary>
[TestFixture]
public sealed class JvmTableTests {

  private static readonly IrType[] _elements = [IrType.I8, IrType.U8, IrType.I16, IrType.U16, IrType.I32, IrType.U32, IrType.I64, IrType.U64];

  private static readonly JvmEmitOptions _class = new() { PackageFormat = JvmPackageFormat.Class };

  private static IEnumerable<TestCaseData> Profiles() => JvmProfile.Names.Select(name => new TestCaseData(JvmProfile.Parse(name)).SetArgDisplayNames(name));

  /// <summary>The first <paramref name="count"/> elements of a table of the type: its limits, 0, -1, then every size of number.</summary>
  private static long[] Values(IrType element, int count)
    => [.. new[] { long.MinValue, long.MaxValue, 0, -1, 0x80, 0x7F, 0x8000, 0x7FFF, int.MinValue, int.MaxValue }
      .Concat(Enumerable.Range(0, count).Select(index => index * unchecked((long)0x9E3779B97F4A7C15) >> (index % 64)))
      .Take(count).Select(value => IrOperators.Wrap(element, value))];

  private static readonly IrLocal _at = L("at", IrType.I32);

  /// <summary>A module whose functions <c>T0</c>, <c>T1</c> and so on return an element of the first, the second table and so on.</summary>
  private static IrModule Module(params IrModuleConst[] tables)
    => new("Tables", [.. tables.Select((table, index) => Function($"T{index}", table.Type.Element!, [_at], new IrReturn(new IrArrayLoad(new IrConstRef(table), R(_at)))))], tables);

  private static IrModuleConst Table(string name, IrType element, params long[] values) => new(name, IrType.Array(element), values);

  /// <summary>An element as Java prints it: an unsigned one has the bits of Java's signed type, <c>u16</c> is a <c>char</c>.</summary>
  private static long Java(IrType element, long value) => element.Kind switch {
    IrTypeKind.U8 => (sbyte)value,
    IrTypeKind.U32 => (int)value,
    _ => value
  };

  private static void ReadsBack(JvmProfile profile, IrModule module) {
    Assert.That(JvmEmitter.Check(module, profile), Is.Empty);
    var output = RunHarness(JvmEmitter.Emit(module, profile), $$"""
      public class Harness {
        public static void main(String[] args) {
          StringBuilder text = new StringBuilder();
      {{string.Join("\n", module.Constants.Select((table, index) => $"    for (int at = 0; at < {table.Values.Count}; ++at) text.append((long)Tables.T{index}(at)).append(' ');\n    text.append('\\n');"))}}
          System.out.print(text);
        }
      }
      """);
    Assert.That(output, Is.EqualTo(string.Join('\n', module.Constants.Select(table => string.Concat(table.Values.Select(value => Java(table.Type.Element!, value) + " "))))));
  }

  /// <summary>The <c>CONSTANT_Utf8_info</c> entries of the only class (JVMS §4.4.7): the length in bytes, and the text where it is ASCII.</summary>
  private static List<(int Length, string Text)> Utf8(IrModule module) {
    var bytes = JvmEmitter.Emit(module, null, _class).Single().GetBytes();
    var entries = new List<(int, string)>();
    var at = 10;
    for (var index = 1; index < BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(8)); ++index)
      switch (bytes[at]) {
        case 1:
          var length = BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(at + 1));
          entries.Add((length, Encoding.Latin1.GetString(bytes, at + 3, length)));
          at += 3 + length;
          break;
        case 5 or 6:
          at += 9;
          ++index;
          break;
        case 7 or 8:
          at += 3;
          break;
        default:
          at += 5;
          break;
      }

    return entries;
  }

  private static string[] Helpers(IrModule module) => [.. Utf8(module).Select(entry => entry.Text).Where(text => text.StartsWith("$table_", StringComparison.Ordinal))];

  /// <summary>Test design 1, 2, 4 and 10: every element type at its limits, an S-box, an empty table and one of one element, in every profile.</summary>
  [TestCaseSource(nameof(Profiles))]
  public void Table_OfEveryType_HasItsElements(JvmProfile profile)
    => ReadsBack(profile, Module([
      .. _elements.Select((element, index) => Table($"Of{index}", element, Values(element, 100))),
      Table("Box", IrType.U8, [.. Enumerable.Range(0, 256).Select(index => (long)(byte)((index * 167) + 13))]),
      Table("None", IrType.I32),
      Table("One", IrType.I64, long.MinValue)
    ]));

  /// <summary>Test design 3: from 32 elements on a table is decoded, below it is stored.</summary>
  [TestCase(31, false)]
  [TestCase(32, true)]
  [TestCase(33, true)]
  public void Table_AtTheSizeDecoded_HasAHelper(int count, bool decoded) {
    var module = Module(Table("Table", IrType.I32, Values(IrType.I32, count)));
    Assert.That(Helpers(module), Is.EqualTo(decoded ? new[] { "$table_I" } : []));
    ReadsBack(JvmProfile.Default, module);
  }

  /// <summary>Test design 5: the code units at every limit of modified UTF-8, and surrogates without their partner.</summary>
  [Test]
  public void Table_OfAnyCodeUnit_IsUnchanged() {
    long[] units = [0, 1, 0x7F, 0x80, 0x7FF, 0x800, 0xD800, 0xDBFF, 0xDC00, 0xDFFF, 0xFFFE, 0xFFFF];
    ReadsBack(JvmProfile.Default, Module(Table("Table", IrType.U16, [.. Enumerable.Range(0, 48).Select(index => units[index % units.Length])])));
  }

  /// <summary>Test design 6: 21,845 units of three bytes fill a constant of 65,535 bytes; an element more starts the next, never inside an element.</summary>
  [TestCase("u16", 21845, 65535, 0)]
  [TestCase("u16", 21846, 65535, 3)]
  [TestCase("i32", 10922, 65532, 0)]
  [TestCase("i32", 10923, 65532, 6)]
  [TestCase("i64", 5461, 65532, 0)]
  [TestCase("i64", 5462, 65532, 12)]
  public void Table_OverOneConstant_IsCutBetweenElements(string type, int count, int first, int second) {
    var element = type switch { "u16" => IrType.U16, "i32" => IrType.I32, _ => IrType.I64 };
    // Every unit differs from its neighbours and takes three bytes; the last element is one no other constant holds.
    var values = Enumerable.Range(0, count).Select(index => IrOperators.Wrap(element, 0x0801_0802_0803_0804L + (index % 1000 * 0x0001_0001_0001_0001L))).ToArray();
    values[^1] = IrOperators.Wrap(element, 0x7EEE_7EED_7EEC_7EEBL);
    var module = Module(Table("Table", element, values));
    var texts = Utf8(module).Where(entry => entry.Text[0] >= '\u0080').Select(entry => entry.Length);
    Assert.That(texts, Is.EqualTo(second == 0 ? new[] { first } : [first, second]));
    ReadsBack(JvmProfile.Default, module);
  }

  /// <summary>Test design 7: tables of one array type share the helper; <c>u8</c> and <c>i8</c> are both <c>byte[]</c>.</summary>
  [Test]
  public void Tables_OfOneArrayType_ShareOneHelper()
    => Assert.That(Helpers(Module(
      Table("A", IrType.U8, Values(IrType.U8, 40)), Table("B", IrType.I8, Values(IrType.I8, 50)), Table("C", IrType.U64, Values(IrType.U64, 60)))), Is.EqualTo(new[] { "$table_B", "$table_J" }));

  /// <summary>Test design 9: the initializer of the module reads the table after it is made.</summary>
  [Test]
  public void Table_IsMadeBeforeTheInitializerRuns() {
    var table = Table("Table", IrType.I32, Values(IrType.I32, 40));
    var global = new IrGlobal("Third", IrType.I32, null);
    var module = new IrModule("Tables", [
      Function("Start", false, IrType.Void, [], new IrGlobalAssign(global, new IrArrayLoad(new IrConstRef(table), I(3)))),
      Function("Read", IrType.I32, [], new IrReturn(new IrGlobalRef(global)))
    ], [table]) { Globals = [global], Initializer = "Start" };
    Assert.That(JvmEmitter.Check(module), Is.Empty);
    Assert.That(RunHarness(JvmEmitter.Emit(module), "public class Harness { public static void main(String[] args) { System.out.println(Tables.Read()); } }"), Is.EqualTo("-1"));
  }

  /// <summary>Test design 11: tables of numbers with a point, truth values and texts are stored element by element.</summary>
  [Test]
  public void Table_OfAnotherType_IsStored() {
    var module = Module(
      Table("Doubles", IrType.F64, [.. Enumerable.Range(0, 32).Select(index => IrOperators.Bits(IrType.F64, index / 4.0))]),
      Table("Truths", IrType.Bool, [.. Enumerable.Range(0, 32).Select(index => index % 3 == 0 ? 1L : 0L)]),
      IrModuleConst.OfStrings("Texts", IrType.Array(IrType.String), [.. Enumerable.Range(0, 32).Select(index => "t" + index)]));
    Assert.That(Helpers(module), Is.Empty);
    var output = RunHarness(JvmEmitter.Emit(module), """
      public class Harness {
        public static void main(String[] args) {
          double sum = 0; for (int at = 0; at < 32; ++at) sum += Tables.T0(at);
          int truths = 0; for (int at = 0; at < 32; ++at) if (Tables.T1(at)) ++truths;
          int length = 0; for (int at = 0; at < 32; ++at) length += Tables.T2(at).length();
          System.out.println(sum + " " + truths + " " + length);
        }
      }
      """);
    Assert.That(output, Is.EqualTo("124.0 11 86"));
  }

  /// <summary>Test design 12: the JVM frontend reads the decoded tables of the class, one constant and two.</summary>
  [Test, Category("Slow")]
  public void Table_ReadByTheFrontend_HasItsElements() {
    var tables = _elements.Select((element, index) => Table($"Of{index}", element, Values(element, 40)))
      .Append(Table("Long", IrType.I32, [.. Enumerable.Range(0, 12000).Select(index => IrOperators.Wrap(IrType.I32, index * 2654435761L))])).ToArray();
    var lifted = JvmTestHarness.ImportAndVerify("Tables.class", JvmEmitter.Emit(Module(tables), null, _class).Single().GetBytes());
    for (var index = 0; index < tables.Length; ++index)
      foreach (var position in new[] { 0, 1, 2, 3, 17, 39, tables[index].Values.Count - 1 })
        Assert.That(Convert.ToInt64(IrInterpreter.Call(lifted, $"T{index}", [position])), Is.EqualTo(Java(tables[index].Type.Element!, tables[index].Values[position])), $"T{index}[{position}]");
  }

  /// <summary>Test design 12: a method of the decoder's name in a class of somebody else is no decoder where the text does not fit the table; the class is refused, not read without the table (#2982).</summary>
  [TestCase("new int[1]", "abcd", TestName = "Table_OfAnotherDecoder_LongerThanTheArray_IsRefused")]
  [TestCase("new int[2]", "abc", TestName = "Table_OfAnotherDecoder_EndingInsideAnElement_IsRefused")]
  public void Table_OfAnotherDecoder_IsRefused(string array, string text) {
    var bytes = JvmTestHarness.CompileClass("Other", $$"""
      public class Other {
        static final int[] TABLE = $table_I({{array}}, 0, "{{text}}");
        static int[] $table_I(int[] table, int at, String text) { return table; }
        public static int seven() { return 7; }
      }
      """);
    Assert.That(JvmFrontend.Import("Other.class", bytes).Diagnostics.Select(diagnostic => diagnostic.Message),
      Is.EqualTo(new[] { "the value of the static array 'Other.TABLE' cannot be read from the static initializer of the class" }));
  }

  /// <summary>A function of <paramref name="bytes"/> bytes of code: <c>x = x * 3</c> has four, <c>x = x * 6</c> five, the return two.</summary>
  private static IrModule LongFunction(int bytes) {
    var x = L("x", IrType.I32);
    var longer = (bytes - 2) % 4;
    IrStmt Step(int by) => new IrAssign(x, Bin(IrBinaryOp.Multiply, R(x), I(by)));
    return new("Tables", [Function("Long", IrType.I32, [x], [.. Enumerable.Repeat(Step(6), longer), .. Enumerable.Repeat(Step(3), ((bytes - 2) / 4) - longer), new IrReturn(R(x))])]);
  }

  /// <summary>Test design 8: the longest method the JVM takes runs, a byte more is refused by the check and by the emission.</summary>
  [Test, Category("Slow")]
  public void Method_AtTheLimitOfTheJvm_RunsAndOneByteMoreIsRefused() {
    var longest = LongFunction(65535);
    Assert.That(JvmEmitter.Check(longest), Is.Empty);
    Assert.That(RunHarness(JvmEmitter.Emit(longest), "public class Harness { public static void main(String[] args) { System.out.println(Tables.Long(1)); } }"),
      Is.EqualTo(Enumerable.Repeat(3, 16382).Aggregate(6, (product, factor) => unchecked(product * factor)).ToString(CultureInfo.InvariantCulture)));

    const string refusal = "the code of 'Tables.Long' has 65536 bytes, a method of the JVM holds 65535";
    var tooLong = LongFunction(65536);
    Assert.That(JvmEmitter.Check(tooLong).Select(problem => (problem.Code, problem.Message)), Is.EqualTo(new[] { (JvmEmitter.UnsupportedConstructCode, refusal) }));
    Assert.That(() => JvmEmitter.Emit(tooLong), Throws.ArgumentException.With.Message.Contains(refusal));
  }

}
