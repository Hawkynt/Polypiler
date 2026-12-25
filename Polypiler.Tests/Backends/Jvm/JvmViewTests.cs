using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.Jvm;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Jvm.JvmTestRunner;

namespace Polypiler.Tests.Backends.Jvm;

/// <summary>Accesses to a view (#3279): calls of short methods of its class, compared with .NET's <see cref="Span{T}"/>.</summary>
[TestFixture]
public sealed class JvmViewTests {

  /// <summary>The method size up to which HotSpot inlines every call, <c>MaxInlineSize</c>.</summary>
  private const int AlwaysInlined = 35;

  /// <summary>The view under test: three of the five elements, from the second on.</summary>
  private const int Start = 1;
  private const int Length = 3;

  private static readonly int[] _indexes = [int.MinValue, -1, 0, 1, 2, 3, 4, int.MaxValue];

  private static readonly IrType[] _types = [
    IrType.I8, IrType.U8, IrType.I16, IrType.U16, IrType.I32, IrType.U32, IrType.I64, IrType.U64, IrType.F32, IrType.F64
  ];

  private static IEnumerable<TestCaseData> Types() => _types.Select(type => new TestCaseData(type).SetArgDisplayNames(type.ToString()));

  private static IrIntrinsic View(IrLocal array, params IrExpr[] range) => new(IrIntrinsicOp.ViewOf, IrType.Span(array.Type.Element!), [R(array), .. range]);

  private static IrIntrinsic Slice(IrExpr view, params IrExpr[] range) => new(IrIntrinsicOp.Slice, view.Type, [view, .. range]);

  private static IrReturn Elements(IrExpr view) => new(new IrIntrinsic(IrIntrinsicOp.ViewToArray, IrType.Array(view.Type.Element!), [view]));

  /// <summary>One function for each operation on a view of an element type.</summary>
  private static IrModule Operations(IrType type) {
    var array = L("a", IrType.Array(type));
    var i = L("i", IrType.I32);
    var n = L("n", IrType.I32);
    var value = L("v", type);
    var view = View(array, I(Start), I(Length));
    IrExprStmt Copy(IrIntrinsicOp op, IrType result) => new(new IrIntrinsic(op, result, [View(array, I(0), R(i)), View(array, I(2), R(n))]));
    return new("Views", [
      Function("Load", type, [array, i], new IrReturn(new IrArrayLoad(view, R(i)))),
      Function("Store", IrType.Void, [array, i, value], new IrStore(view, R(i), R(value))),
      Function("All", IrType.Array(type), [array], Elements(View(array))),
      Function("OfFrom", IrType.Array(type), [array, i], Elements(View(array, R(i)))),
      Function("OfRange", IrType.Array(type), [array, i, n], Elements(View(array, R(i), R(n)))),
      Function("From", IrType.Array(type), [array, i], Elements(Slice(view, R(i)))),
      Function("Range", IrType.Array(type), [array, i, n], Elements(Slice(view, R(i), R(n)))),
      Function("Size", IrType.I32, [array, i], new IrReturn(new IrIntrinsic(IrIntrinsicOp.ViewLength, IrType.I32, [Slice(view, R(i))]))),
      Function("Copy", IrType.Void, [array, i, n], Copy(IrIntrinsicOp.ViewCopy, IrType.Void)),
      Function("TryCopy", IrType.Bool, [array, i, n], new IrReturn(Copy(IrIntrinsicOp.ViewTryCopy, IrType.Bool).Expression)),
      Function("Fill", IrType.Void, [array, value], new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.ViewFill, IrType.Void, [view, R(value)]))),
      Function("Same", IrType.Bool, [array, i, n], new IrReturn(new IrIntrinsic(IrIntrinsicOp.ViewEqual, IrType.Bool, [View(array, I(0), R(i)), View(array, R(n))])))
    ]);
  }

  /// <summary>Calls every function on every index, pair of indexes and value, and prints what it returns or throws and the array after it.</summary>
  private static string Harness(string element, string values) => $$"""
    import java.lang.reflect.*;
    import java.util.*;
    public class Harness {
      static final StringBuilder OUT = new StringBuilder();
      static final int[] INDEXES = { {{string.Join(", ", _indexes)}} };
      static {{element}}[] values() { return new {{element}}[] { {{values}} }; }
      static String show(Object value) {
        if (value == null) return "-";
        if (value.getClass().isArray()) {
          StringBuilder all = new StringBuilder("[");
          for (int at = 0; at < Array.getLength(value); at++) all.append(show(Array.get(value, at))).append(';');
          return all.append(']').toString();
        }
        if (value instanceof Boolean) return (Boolean) value ? "1" : "0";
        if (value instanceof Byte) return String.format("%02X", (Byte) value);
        if (value instanceof Short) return String.format("%04X", (Short) value);
        if (value instanceof Character) return String.format("%04X", (int) (Character) value);
        if (value instanceof Integer) return String.format("%08X", (Integer) value);
        if (value instanceof Long) return String.format("%016X", (Long) value);
        if (value instanceof Float) return String.format("%08X", Float.floatToRawIntBits((Float) value));
        return String.format("%016X", Double.doubleToRawLongBits((Double) value));
      }
      static void call(Method method, Object... more) throws Exception {
        Object[] arguments = new Object[more.length + 1];
        System.arraycopy(more, 0, arguments, 1, more.length);
        arguments[0] = values();
        String result;
        try {
          result = show(method.invoke(null, arguments));
        } catch (InvocationTargetException e) {
          result = e.getCause() instanceof IndexOutOfBoundsException ? "index" : e.getCause() instanceof IllegalArgumentException ? "argument" : e.getCause().toString();
        }
        OUT.append(method.getName());
        for (Object one : more) OUT.append(' ').append(show(one));
        OUT.append(' ').append(result).append(' ').append(show(arguments[0])).append('\n');
      }
      public static void main(String[] args) throws Exception {
        Method[] methods = Views.class.getDeclaredMethods();
        Arrays.sort(methods, Comparator.comparing(Method::getName));
        for (Method method : methods)
          if (method.getName().equals("All")) call(method);
          else if (method.getName().equals("Fill")) for (int v = 0; v < 5; v++) call(method, Array.get(values(), v));
          else for (int i : INDEXES)
            if (method.getName().equals("Store")) for (int v = 0; v < 5; v++) call(method, i, Array.get(values(), v));
            else if (method.getParameterCount() == 2) call(method, i);
            else for (int n : INDEXES) call(method, i, n);
        System.out.print(OUT);
      }
    }
    """;

  /// <summary>What <see cref="Harness"/> has to print, from <see cref="Span{T}"/>.</summary>
  private static IEnumerable<string> Expected<T>(T[] values, Func<T, string> show) where T : IEquatable<T> {
    string Array(T[] array) => $"[{string.Concat(array.Select(one => show(one) + ";"))}]";

    string Line(string name, string arguments, Func<T[], string> run) {
      var array = values.ToArray();
      string result;
      try {
        result = run(array);
      } catch (IndexOutOfRangeException) {
        result = "index";
      } catch (ArgumentException) {
        result = "argument";
      }

      return $"{name}{arguments} {result} {Array(array)}";
    }

    static string Bits(int value) => value.ToString("X8", CultureInfo.InvariantCulture);
    static string Truth(bool value) => value ? "1" : "0";

    string Done(Action action) {
      action();
      return "-";
    }

    yield return Line("All", "", array => Array(array.AsSpan().ToArray()));
    foreach (var i in _indexes)
      foreach (var n in _indexes)
        yield return Line("Copy", $" {Bits(i)} {Bits(n)}", array => Done(() => array.AsSpan(0, i).CopyTo(array.AsSpan(2, n))));
    foreach (var value in values)
      yield return Line("Fill", $" {show(value)}", array => Done(() => array.AsSpan(Start, Length).Fill(value)));
    foreach (var i in _indexes)
      yield return Line("From", $" {Bits(i)}", array => Array(array.AsSpan(Start, Length)[i..].ToArray()));
    foreach (var i in _indexes)
      yield return Line("Load", $" {Bits(i)}", array => show(array.AsSpan(Start, Length)[i]));
    foreach (var i in _indexes)
      yield return Line("OfFrom", $" {Bits(i)}", array => Array(array.AsSpan(i).ToArray()));
    foreach (var i in _indexes)
      foreach (var n in _indexes)
        yield return Line("OfRange", $" {Bits(i)} {Bits(n)}", array => Array(array.AsSpan(i, n).ToArray()));
    foreach (var i in _indexes)
      foreach (var n in _indexes)
        yield return Line("Range", $" {Bits(i)} {Bits(n)}", array => Array(array.AsSpan(Start, Length).Slice(i, n).ToArray()));
    foreach (var i in _indexes)
      foreach (var n in _indexes)
        yield return Line("Same", $" {Bits(i)} {Bits(n)}", array => Truth(array.AsSpan(0, i).SequenceEqual(array.AsSpan(n))));
    foreach (var i in _indexes)
      yield return Line("Size", $" {Bits(i)}", array => Bits(array.AsSpan(Start, Length)[i..].Length));
    foreach (var i in _indexes)
      foreach (var value in values)
        yield return Line("Store", $" {Bits(i)} {show(value)}", array => Done(() => array.AsSpan(Start, Length)[i] = value));
    foreach (var i in _indexes)
      foreach (var n in _indexes)
        yield return Line("TryCopy", $" {Bits(i)} {Bits(n)}", array => Truth(array.AsSpan(0, i).TryCopyTo(array.AsSpan(2, n))));
  }

  /// <summary>
  /// Five values of each type, the first and the last the same, as Java writes them, with the lines .NET gives. Those of the
  /// floats are two NaNs, both zeros and the first again.
  /// </summary>
  private static (string Element, string Values, IEnumerable<string> Lines) Case(IrType type) => type.Kind switch {
    IrTypeKind.I8 => ("byte", "-128, 127, 0, -1, -128", Expected<sbyte>([-128, 127, 0, -1, -128], value => value.ToString("X2", CultureInfo.InvariantCulture))),
    IrTypeKind.U8 => ("byte", "-128, 127, 0, -1, -128", Expected<byte>([128, 127, 0, 255, 128], value => value.ToString("X2", CultureInfo.InvariantCulture))),
    IrTypeKind.I16 => ("short", "-32768, 32767, 0, -1, -32768", Expected<short>([-32768, 32767, 0, -1, -32768], value => value.ToString("X4", CultureInfo.InvariantCulture))),
    IrTypeKind.U16 => ("char", "32768, 32767, 0, 65535, 32768", Expected<ushort>([32768, 32767, 0, 65535, 32768], value => value.ToString("X4", CultureInfo.InvariantCulture))),
    IrTypeKind.I32 => ("int", "1 << 31, 7, 0, -1, 1 << 31", Expected([int.MinValue, 7, 0, -1, int.MinValue], value => value.ToString("X8", CultureInfo.InvariantCulture))),
    IrTypeKind.U32 => ("int", "1 << 31, 7, 0, -1, 1 << 31", Expected([0x80000000, 7u, 0u, uint.MaxValue, 0x80000000], value => value.ToString("X8", CultureInfo.InvariantCulture))),
    IrTypeKind.I64 => ("long", "1L << 63, 7, 0, -1, 1L << 63", Expected([long.MinValue, 7L, 0L, -1L, long.MinValue], value => value.ToString("X16", CultureInfo.InvariantCulture))),
    IrTypeKind.U64 => ("long", "1L << 63, 7, 0, -1, 1L << 63", Expected([1UL << 63, 7UL, 0UL, ulong.MaxValue, 1UL << 63], value => value.ToString("X16", CultureInfo.InvariantCulture))),
    IrTypeKind.F32 => ("float", string.Join(", ", new[] { "7FC00001", "7FC00000", "80000000", "00000000", "7FC00001" }.Select(bits => $"Float.intBitsToFloat(0x{bits})")),
      Expected([BitConverter.UInt32BitsToSingle(0x7FC00001), BitConverter.UInt32BitsToSingle(0x7FC00000), -0f, 0f, BitConverter.UInt32BitsToSingle(0x7FC00001)],
        value => BitConverter.SingleToUInt32Bits(value).ToString("X8", CultureInfo.InvariantCulture))),
    _ => ("double", string.Join(", ", new[] { "7FF8000000000001", "7FF8000000000000", "8000000000000000", "0000000000000000", "7FF8000000000001" }.Select(bits => $"Double.longBitsToDouble(0x{bits}L)")),
      Expected([BitConverter.UInt64BitsToDouble(0x7FF8000000000001), BitConverter.UInt64BitsToDouble(0x7FF8000000000000), -0d, 0d, BitConverter.UInt64BitsToDouble(0x7FF8000000000001)],
        value => BitConverter.DoubleToUInt64Bits(value).ToString("X16", CultureInfo.InvariantCulture)))
  };

  [TestCaseSource(nameof(Types)), Category("Slow")]
  public void EveryOperation_IsThatOfASpan(IrType type) {
    var module = Operations(type);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var (element, values, lines) = Case(type);
    Assert.That(RunHarness(JvmEmitter.Emit(module), Harness(element, values)).Split('\n'), Is.EqualTo(lines));
  }

  [TestCaseSource(nameof(Types)), Category("Slow")]
  public void LoadAndStore_AreMethodsHotSpotAlwaysInlines(IrType type) {
    var files = JvmEmitter.Emit(Operations(type), null, new JvmEmitOptions { PackageFormat = JvmPackageFormat.Class });
    var name = files.Single(file => file.Path.StartsWith("Views$Span_", StringComparison.Ordinal)).Path[..^".class".Length];
    var lengths = JvmMethodLengths.Of(Operations(type), name);
    foreach (var method in new[] { "get(", "set(" })
      Assert.That(lengths.Single(one => one.Key.StartsWith(method, StringComparison.Ordinal)).Value, Is.LessThanOrEqualTo(AlwaysInlined), method);
  }

  [Test, Category("Slow")]
  public void AnAccess_IsOneCallOfTheClassOfTheView() {
    var view = L("s", IrType.Span(IrType.I32));
    var i = L("i", IrType.I32);
    var module = new IrModule("Views", [
      Function("Load", IrType.I32, [view, i], new IrReturn(new IrArrayLoad(R(view), R(i)))),
      Function("Store", IrType.Void, [view, i], new IrStore(R(view), R(i), I(1))),
      Function("Tail", IrType.Span(IrType.I32), [view, i], new IrReturn(Slice(R(view), R(i)))),
      Function("Itself", IrType.Span(IrType.I32), [view], new IrReturn(new IrIntrinsic(IrIntrinsicOp.ViewOf, IrType.Span(IrType.I32), [R(view)])))
    ]);
    var code = JvmMethodLengths.Instructions(module);
    Assert.That(code["Load(LViews$Span_I;I)I"], Is.EqualTo(new[] { "aload_0", "iload_1", "invokevirtual", "ireturn" }));
    Assert.That(code["Store(LViews$Span_I;I)V"], Is.EqualTo(new[] { "aload_0", "iload_1", "iconst_1", "invokevirtual", "return" }));
    Assert.That(code["Tail(LViews$Span_I;I)LViews$Span_I;"], Is.EqualTo(new[] { "aload_0", "iload_1", "invokevirtual", "areturn" }));
    Assert.That(code["Itself(LViews$Span_I;)LViews$Span_I;"], Is.EqualTo(new[] { "aload_0", "areturn" }));
  }

  [Test, Category("Slow")]
  public void TheClass_HasTheMethodsTheModuleUses_AndNoOthers() {
    var array = L("a", IrType.Array(IrType.U8));
    var word = new IrIntrinsic(IrIntrinsicOp.LoadBig, IrType.U32, [View(array, I(1)), I(0)]);
    var module = new IrModule("Views", [Function("Word", IrType.U32, [array], new IrReturn(word))]);
    Assert.That(JvmMethodLengths.Of(module, "Views$Span_B").Keys, Is.EquivalentTo(new[] { "Views$Span_B([BII)V", "of([BI)LViews$Span_B;", "of([BII)LViews$Span_B;", "getIntBE(I)I" }));
  }

  [Test]
  public void AValue_IsComputedBeforeTheIndexIsChecked() {
    var array = L("a", IrType.Array(IrType.I32));
    var bytes = L("b", IrType.Array(IrType.U8));
    var i = L("i", IrType.I32);
    var calls = new IrGlobal("calls", IrType.I32, I(0));
    var module = new IrModule("Views", [
      Function("Next", IrType.I32, [], new IrGlobalAssign(calls, Bin(IrBinaryOp.Add, new IrGlobalRef(calls), I(1))), new IrReturn(new IrGlobalRef(calls))),
      Function("Calls", IrType.I32, [], new IrReturn(new IrGlobalRef(calls))),
      Function("Put", IrType.Void, [array, i], new IrStore(View(array), R(i), new IrCall("Next", IrType.I32, []))),
      Function("PutWord", IrType.Void, [bytes, i],
        new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.StoreLittle, IrType.Void, [View(bytes), R(i), new IrCall("Next", IrType.I32, [])])))
    ]) { Globals = [calls] };
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var printed = RunHarness(JvmEmitter.Emit(module), """
      public class Harness {
        public static void main(String[] args) {
          int[] a = { 9, 9 };
          byte[] b = { 9, 9, 9, 9, 9 };
          try { Views.Put(a, 2); } catch (ArrayIndexOutOfBoundsException e) { System.out.print("index "); }
          Views.Put(a, 1);
          try { Views.PutWord(b, 2); } catch (IllegalArgumentException e) { System.out.print("argument "); }
          Views.PutWord(b, 1);
          try { Views.Put(null, 0); } catch (NullPointerException e) { System.out.print("null "); }
          System.out.print(Views.Calls() + " " + java.util.Arrays.toString(a) + " " + java.util.Arrays.toString(b));
        }
      }
      """);
    Assert.That(printed, Is.EqualTo("index argument null 4 [9, 2] [9, 4, 0, 0, 0]"));
  }

}
