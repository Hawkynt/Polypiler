using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using NUnit.Framework;
using Polypiler.Core.Backends.Jvm;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Jvm.JvmTestRunner;

namespace Polypiler.Tests.Backends.Jvm;

/// <summary>
/// A word at the start of a slice made for it (#4831): one checked access of the view that is sliced, compared with .NET's
/// <see cref="BinaryPrimitives"/> over <see cref="Span{T}.Slice(int)"/>.
/// </summary>
[TestFixture]
public sealed class JvmSliceWordTests {

  /// <summary>The view: all but the first byte and the last two, so that a check against the array would pass too often.</summary>
  private const int First = 1;
  private const int Behind = 2;

  private static readonly IrType[] _types = [IrType.I16, IrType.U16, IrType.I32, IrType.U32, IrType.I64, IrType.U64, IrType.F32, IrType.F64];

  private static readonly int[] _sizes = [0, 1, 2, 3, 4, 7, 8, 9, 12];

  private static readonly int[] _starts = [int.MinValue, int.MinValue + 1, -8, -1, .. Enumerable.Range(0, 15), int.MaxValue - 7, int.MaxValue];

  private const ulong Value = 0x8182838485868788;

  /// <summary>The slices a word is read of: from the start on, of a length beside the size of the word, or at another index.</summary>
  private enum Shape { Open, Sized, Short, Long, Second, Variable }

  private static int? LengthOf(Shape shape, int size) => shape switch { Shape.Sized => size, Shape.Short => size - 1, Shape.Long => size + 1, _ => null };

  private static IrType Span => IrType.Span(IrType.U8);

  private static IrIntrinsic Word(IrExpr view, IrExpr start, Shape shape, IrType type, bool isLittle, IrExpr? stored = null) {
    IrExpr[] range = LengthOf(shape, type.Size) is { } length ? [start, I(length)] : [start];
    var slice = new IrIntrinsic(IrIntrinsicOp.Slice, Span, [view, .. range]);
    // A variable index is one the slice was made with: 0 where the start is 0.
    var index = shape switch { Shape.Second => I(1), Shape.Variable => start, _ => I(0) };
    return stored is null
      ? new(isLittle ? IrIntrinsicOp.LoadLittle : IrIntrinsicOp.LoadBig, type, [slice, index])
      : new(isLittle ? IrIntrinsicOp.StoreLittle : IrIntrinsicOp.StoreBig, IrType.Void, [slice, index, stored]);
  }

  private static IrModule Module(params Shape[] shapes) {
    var functions = new List<IrFunction>();
    foreach (var shape in shapes)
      foreach (var type in _types)
        foreach (var isLittle in new[] { true, false }) {
          var (view, start, value) = (L("view", Span), L("start", IrType.I32), L("value", type));
          var name = $"{(isLittle ? "LE" : "BE")}_{type.Kind}_{shape}";
          functions.Add(Function("Load_" + name, type, [view, start], new IrReturn(Word(R(view), R(start), shape, type, isLittle))));
          functions.Add(Function("Store_" + name, IrType.Void, [view, start, value], new IrExprStmt(Word(R(view), R(start), shape, type, isLittle, R(value)))));
        }

    return new("Words", functions);
  }

  /// <summary>Calls every function on a view of every size at every start and prints what it returns or throws, and the bytes after it.</summary>
  private static string Harness => $$"""
    import java.lang.reflect.*;
    import java.util.*;
    public class Harness {
      static Object number(Class<?> type, long bits) {
        if (type == short.class) return (short) bits;
        if (type == char.class) return (char) bits;
        if (type == int.class) return (int) bits;
        if (type == long.class) return bits;
        return type == float.class ? (Object) Float.intBitsToFloat((int) bits) : (Object) Double.longBitsToDouble(bits);
      }
      static String bits(Object value) {
        if (value == null) return "-";
        if (value instanceof Short) return Long.toHexString((Short) value & 0xFFFFL);
        if (value instanceof Character) return Long.toHexString((Character) value);
        if (value instanceof Integer) return Long.toHexString((Integer) value & 0xFFFFFFFFL);
        if (value instanceof Long) return Long.toHexString((Long) value);
        return value instanceof Float ? Long.toHexString(Float.floatToRawIntBits((Float) value) & 0xFFFFFFFFL) : Long.toHexString(Double.doubleToRawLongBits((Double) value));
      }
      public static void main(String[] args) throws Exception {
        StringBuilder out = new StringBuilder();
        Method[] methods = Words.class.getDeclaredMethods();
        Arrays.sort(methods, Comparator.comparing(Method::getName));
        for (Method method : methods) {
          if (method.getName().startsWith("$")) continue;
          Class<?>[] types = method.getParameterTypes();
          for (int size : new int[] { {{string.Join(", ", _sizes)}} })
            for (int start : new int[] { {{string.Join(", ", _starts)}} }) {
              byte[] bytes = new byte[size + {{First + Behind}}];
              for (int at = 0; at < bytes.length; at++) bytes[at] = (byte) (0x71 + 17 * at);
              Object view = types[0].getConstructor(byte[].class, int.class, int.class).newInstance(bytes, {{First}}, size);
              String result;
              try {
                result = bits(types.length == 2 ? method.invoke(null, view, start) : method.invoke(null, view, start, number(types[2], {{unchecked((long)Value).ToString(CultureInfo.InvariantCulture)}}L)));
              } catch (InvocationTargetException e) {
                result = e.getCause() instanceof IllegalArgumentException ? "argument" : e.getCause().toString();
              }
              out.append(method.getName()).append(' ').append(size).append(' ').append(start).append(' ').append(result).append(' ');
              for (byte one : bytes) out.append(Character.forDigit(one >> 4 & 15, 16)).append(Character.forDigit(one & 15, 16));
              out.append('\n');
            }
        }
        System.out.print(out);
      }
    }
    """;

  /// <summary>What <see cref="Harness"/> has to print, from .NET.</summary>
  private static IEnumerable<string> Expected(params Shape[] shapes) {
    foreach (var name in Module(shapes).Functions.Select(function => function.Name).Order(StringComparer.Ordinal)) {
      var parts = name.Split('_');
      var width = _types.First(type => type.Kind.ToString() == parts[2]).Size;
      foreach (var size in _sizes)
        foreach (var start in _starts) {
          var bytes = Enumerable.Range(0, size + First + Behind).Select(at => (byte)(0x71 + 17 * at)).ToArray();
          string result;
          try {
            result = Access(bytes.AsSpan(First, size), start, Enum.Parse<Shape>(parts[3]), width, parts[0] == "Load", parts[1] == "LE");
          } catch (ArgumentOutOfRangeException) {
            result = "argument";
          }

          yield return $"{name} {size} {start} {result} {Convert.ToHexStringLower(bytes)}";
        }
    }
  }

  private static string Access(Span<byte> view, int start, Shape shape, int width, bool isLoad, bool isLittle) {
    var slice = LengthOf(shape, width) is { } length ? view.Slice(start, length) : view[start..];
    var at = shape switch { Shape.Second => slice[1..], Shape.Variable => slice[start..], _ => slice };
    if (isLoad)
      return (width switch {
        2 => isLittle ? BinaryPrimitives.ReadUInt16LittleEndian(at) : BinaryPrimitives.ReadUInt16BigEndian(at),
        4 => isLittle ? BinaryPrimitives.ReadUInt32LittleEndian(at) : BinaryPrimitives.ReadUInt32BigEndian(at),
        _ => isLittle ? BinaryPrimitives.ReadUInt64LittleEndian(at) : BinaryPrimitives.ReadUInt64BigEndian(at)
      }).ToString("x", CultureInfo.InvariantCulture);

    switch (width, isLittle) {
      case (2, true): BinaryPrimitives.WriteUInt16LittleEndian(at, unchecked((ushort)Value)); break;
      case (2, false): BinaryPrimitives.WriteUInt16BigEndian(at, unchecked((ushort)Value)); break;
      case (4, true): BinaryPrimitives.WriteUInt32LittleEndian(at, unchecked((uint)Value)); break;
      case (4, false): BinaryPrimitives.WriteUInt32BigEndian(at, unchecked((uint)Value)); break;
      case (_, true): BinaryPrimitives.WriteUInt64LittleEndian(at, Value); break;
      default: BinaryPrimitives.WriteUInt64BigEndian(at, Value); break;
    }

    return "-";
  }

  private static bool Slices(IrModule module) => JvmEmitter.Emit(module, null, new JvmEmitOptions { PackageFormat = JvmPackageFormat.Class })
    .Any(file => Encoding.Latin1.GetString(file.GetBytes()).Contains("slice", StringComparison.Ordinal));

  // --------------------------------------------------------- Values

  private static IEnumerable<TestCaseData> Profiles() => JvmProfile.Names.Select(name => new TestCaseData(JvmProfile.Parse(name)).SetArgDisplayNames(name));

  /// <summary>Test design 1, 2 and 6: every type, order, size and start, on every profile.</summary>
  [TestCaseSource(nameof(Profiles)), Category("Slow")]
  public void AWordOfASlice_IsThatOfDotNet(JvmProfile profile) {
    var module = Module(Shape.Open, Shape.Sized);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    Assert.That(RunHarness(JvmEmitter.Emit(module, profile), Harness).Split('\n'), Is.EqualTo(Expected(Shape.Open, Shape.Sized)));
  }

  /// <summary>Test design 3 and 4: the slices that stay.</summary>
  [Test, Category("Slow")]
  public void AWordOfAnotherSlice_IsThatOfDotNet() {
    Shape[] shapes = [Shape.Short, Shape.Long, Shape.Second, Shape.Variable];
    Assert.That(RunHarness(JvmEmitter.Emit(Module(shapes)), Harness).Split('\n'), Is.EqualTo(Expected(shapes)));
  }

  // --------------------------------------------------------- Forms

  /// <summary>Test design 1, 3 and 4: a slice is made only where its end is not that of the view or the word.</summary>
  [TestCase(nameof(Shape.Open), false)]
  [TestCase(nameof(Shape.Sized), false)]
  [TestCase(nameof(Shape.Short), true)]
  [TestCase(nameof(Shape.Long), true)]
  [TestCase(nameof(Shape.Second), true)]
  [TestCase(nameof(Shape.Variable), true)]
  public void ASlice_IsMadeWhereItsEndCounts(string shape, bool isMade) => Assert.That(Slices(Module(Enum.Parse<Shape>(shape))), Is.EqualTo(isMade));

  /// <summary>A length that is no constant may be any.</summary>
  [Test]
  public void ASliceOfAVariableLength_IsMade() {
    var (view, length) = (L("view", Span), L("length", IrType.I32));
    var slice = new IrIntrinsic(IrIntrinsicOp.Slice, Span, [R(view), I(0), R(length)]);
    Assert.That(Slices(new("Words", [Function("Load", IrType.I32, [view, length], new IrReturn(new IrIntrinsic(IrIntrinsicOp.LoadLittle, IrType.I32, [slice, I(0)])))])), Is.True);
  }

  /// <summary>A word at the start of a view that is no slice, or is made of an array, is read as before.</summary>
  [Test]
  public void AWordOfAViewThatIsNoSlice_IsThatOfDotNet() {
    var (view, bytes) = (L("view", Span), L("bytes", IrType.Array(IrType.U8)));
    IrFunction Load(string name, IrLocal parameter, IrExpr source) => Function(name, IrType.I32, [parameter], new IrReturn(new IrIntrinsic(IrIntrinsicOp.LoadBig, IrType.I32, [source, I(0)])));
    var module = new IrModule("Words", [Load("Whole", view, R(view)), Load("Made", bytes, new IrIntrinsic(IrIntrinsicOp.ViewOf, Span, [R(bytes), I(1)]))]);
    Assert.That(RunHarness(JvmEmitter.Emit(module), """
      public class Harness {
        public static void main(String[] args) {
          byte[] bytes = { 1, 2, 3, 4, 5 };
          System.out.println(Integer.toHexString(Words.Whole(new Words$Span_B(bytes, 0, 5))) + " " + Integer.toHexString(Words.Made(bytes)));
        }
      }
      """), Is.EqualTo("1020304 2030405"));
  }

  // --------------------------------------------------------- Order

  /// <summary>Test design 5: the slice fails before the value is computed, which would throw itself or count a call.</summary>
  [Test]
  public void AStoredValue_IsComputedBehindTheCheckOfTheSlice() {
    var (view, start, values) = (L("view", Span), L("start", IrType.I32), L("values", IrType.Array(IrType.I32)));
    var calls = new IrGlobal("calls", IrType.I32, I(0));
    IrFunction Store(string name, IrLocal[] parameters, IrExpr value) => Function(name, IrType.Void, parameters, new IrExprStmt(Word(R(view), R(start), Shape.Open, IrType.I32, true, value)));
    var module = new IrModule("Words", [
      Function("Next", IrType.I32, [], new IrGlobalAssign(calls, Bin(IrBinaryOp.Add, new IrGlobalRef(calls), I(1))), new IrReturn(new IrGlobalRef(calls))),
      Function("Calls", IrType.I32, [], new IrReturn(new IrGlobalRef(calls))),
      Store("Counted", [view, start], new IrCall("Next", IrType.I32, [])),
      Store("Element", [view, start, values], new IrArrayLoad(R(values), I(0)))
    ]) { Globals = [calls] };
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    Assert.That(RunHarness(JvmEmitter.Emit(module), """
      public class Harness {
        static final Words$Span_B VIEW = new Words$Span_B(new byte[6], 0, 6);
        static void show(Runnable run) {
          String result = "done";
          try {
            run.run();
          } catch (IllegalArgumentException e) {
            result = "argument";
          } catch (IndexOutOfBoundsException e) {
            result = "index";
          }
          System.out.println(result + " " + Words.Calls());
        }
        public static void main(String[] args) {
          show(() -> Words.Counted(VIEW, 7));
          show(() -> Words.Counted(VIEW, 2));
          show(() -> Words.Counted(VIEW, 3));
          show(() -> Words.Element(VIEW, 7, new int[0]));
          show(() -> Words.Element(VIEW, 2, new int[0]));
          show(() -> Words.Element(VIEW, 2, new int[1]));
        }
      }
      """).Split('\n'), Is.EqualTo(new[] { "argument 0", "done 1", "argument 2", "argument 2", "index 2", "done 2" }));
  }

}
