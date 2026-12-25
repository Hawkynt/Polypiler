using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using NUnit.Framework;
using Polypiler.Cli;
using Polypiler.Core.Backends.Jvm;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.Frontends.Jvm;
using Polypiler.Core.IR;
using Polypiler.Tests.Frontends.Jvm;
using static Polypiler.Tests.Backends.Jvm.JvmTestRunner;

namespace Polypiler.Tests.Backends.Jvm;

/// <summary>
/// Values of 2, 4 and 8 bytes in a byte array (#3062): one access of a <c>VarHandle</c> from Java 9 on, the single bytes
/// on Java 8, both compared with .NET's <see cref="BinaryPrimitives"/>.
/// </summary>
[TestFixture]
public sealed class JvmByteOrderTests {

  private const string Handle = "java/lang/invoke/VarHandle";

  private const int Start = 2;
  private const int Length = 9;

  private static readonly IrType[] _types = [IrType.I16, IrType.U16, IrType.I32, IrType.U32, IrType.I64, IrType.U64, IrType.F32, IrType.F64];

  private static readonly int[] _indexes = [int.MinValue, -1, 0, 1, 2, 4, 5, 6, 7, 8, 9, 10, 11, 12, int.MaxValue];

  /// <summary>Every byte different; all ones; signalling NaNs of both widths in both orders; too short for some or for all.</summary>
  private static readonly byte[][] _buffers = [
    [0x80, 0xFF, 0x01, 0x7F, 0x92, 0xA3, 0x34, 0xC5, 0x56, 0xE7, 0x68, 0xF9],
    [.. Enumerable.Repeat((byte)0xFF, 12)],
    [0x01, 0x00, 0xA0, 0x7F, 0x01, 0x00, 0x00, 0x00, 0x00, 0x00, 0xF4, 0x7F],
    [0x7F, 0xF4, 0x00, 0x00, 0x7F, 0xA0, 0x00, 0x01, 0x00, 0x00, 0x00, 0x01],
    [1, 2, 3, 4, 5, 6, 7], [1, 2, 3], [1], []
  ];

  private static readonly ulong[] _values = [0x8182838485868788, 0x0123456789ABCDEF, ulong.MaxValue, 0x7FF400007FA00001, 0];

  private static IEnumerable<TestCaseData> Profiles() => JvmProfile.Names.Select(name => new TestCaseData(JvmProfile.Parse(name)).SetArgDisplayNames(name));

  private static string Text(JvmProfile profile, IrModule module)
    => string.Concat(JvmEmitter.Emit(module, profile, new JvmEmitOptions { PackageFormat = JvmPackageFormat.Class }).Select(file => Encoding.Latin1.GetString(file.GetBytes())));

  /// <summary>The bytes accessed: the array, or a view of 9 of them from the third on.</summary>
  private static IrExpr Bytes(IrLocal array, bool view)
    => view ? new IrIntrinsic(IrIntrinsicOp.ViewOf, IrType.Span(IrType.U8), [R(array), I(Start), I(Length)]) : R(array);

  /// <summary>A load and a store of each type, in each order, on an array and on a view of 9 bytes from the third on.</summary>
  private static IrModule Accesses() {
    var functions = new List<IrFunction>();
    foreach (var type in _types)
      foreach (var little in new[] { true, false })
        foreach (var view in new[] { false, true }) {
          var name = $"{(little ? "LE" : "BE")}_{type.Kind}_{(view ? "View" : "Array")}";
          var array = L("b", IrType.Array(IrType.U8));
          var index = L("i", IrType.I32);
          var value = L("v", type);
          functions.Add(Function("Load_" + name, type, [array, index],
            new IrReturn(new IrIntrinsic(little ? IrIntrinsicOp.LoadLittle : IrIntrinsicOp.LoadBig, type, [Bytes(array, view), R(index)]))));
          functions.Add(Function("Store_" + name, IrType.Void, [array, index, value],
            new IrExprStmt(new IrIntrinsic(little ? IrIntrinsicOp.StoreLittle : IrIntrinsicOp.StoreBig, IrType.Void, [Bytes(array, view), R(index), R(value)]))));
        }

    return new("Words", functions);
  }

  /// <summary>Calls every function of <see cref="Accesses"/> on every buffer, index and value and prints what it returns or throws, and the bytes after it.</summary>
  private static string Harness => $$"""
    import java.lang.reflect.*;
    import java.util.*;
    public class Harness {
      static final StringBuilder OUT = new StringBuilder();
      static Object number(Class<?> type, long bits) {
        if (type == short.class) return (short) bits;
        if (type == char.class) return (char) bits;
        if (type == int.class) return (int) bits;
        if (type == long.class) return bits;
        return type == float.class ? (Object) Float.intBitsToFloat((int) bits) : (Object) Double.longBitsToDouble(bits);
      }
      static String bits(Object value) {
        if (value == null) return "-";
        if (value instanceof Short) return String.format("%04X", (Short) value);
        if (value instanceof Character) return String.format("%04X", (int) (Character) value);
        if (value instanceof Integer) return String.format("%08X", (Integer) value);
        if (value instanceof Long) return String.format("%016X", (Long) value);
        return value instanceof Float ? String.format("%08X", Float.floatToRawIntBits((Float) value)) : String.format("%016X", Double.doubleToRawLongBits((Double) value));
      }
      static void call(Method method, byte[] buffer, int index, Object... more) throws Exception {
        byte[] bytes = buffer.clone();
        Object[] arguments = more.length == 0 ? new Object[] { bytes, index } : new Object[] { bytes, index, more[0] };
        String result;
        try {
          result = bits(method.invoke(null, arguments));
        } catch (InvocationTargetException e) {
          result = e.getCause() instanceof IndexOutOfBoundsException ? "index" : e.getCause() instanceof IllegalArgumentException ? "argument" : e.getCause().toString();
        }
        OUT.append(method.getName()).append(' ').append(index).append(' ').append(result).append(' ');
        for (byte one : bytes) OUT.append(String.format("%02X", one));
        OUT.append('\n');
      }
      public static void main(String[] args) throws Exception {
        byte[][] buffers = { {{string.Join(", ", _buffers.Select(buffer => $"{{ {string.Join(", ", buffer.Select(one => (sbyte)one))} }}"))}} };
        int[] indexes = { {{string.Join(", ", _indexes)}} };
        long[] values = { {{string.Join(", ", _values.Select(value => $"{unchecked((long)value).ToString(CultureInfo.InvariantCulture)}L"))}} };
        Method[] methods = Words.class.getDeclaredMethods();
        Arrays.sort(methods, Comparator.comparing(Method::getName));
        for (Method method : methods)
          if (!method.getName().startsWith("$")) for (byte[] buffer : buffers)
            for (int index : indexes)
              if (method.getName().startsWith("Load_")) call(method, buffer, index);
              else for (long value : values) call(method, buffer, index, number(method.getParameterTypes()[2], value));
        System.out.print(OUT);
      }
    }
    """;

  /// <summary>What <see cref="Harness"/> has to print, from <see cref="BinaryPrimitives"/>.</summary>
  private static IEnumerable<string> Expected() {
    foreach (var function in Accesses().Functions.OrderBy(function => function.Name, StringComparer.Ordinal)) {
      var parts = function.Name.Split('_');
      var little = parts[1] == "LE";
      var view = parts[3] == "View";
      var size = _types.First(type => type.Kind.ToString() == parts[2]).Size;
      foreach (var buffer in _buffers)
        foreach (var index in _indexes)
          foreach (var value in parts[0] == "Load" ? [0UL] : _values) {
            var bytes = buffer.ToArray();
            var isMade = !view || buffer.Length >= Start + Length;
            var isInside = isMade && index >= 0 && index <= (view ? Length : buffer.Length) - size;
            var result = view ? "argument" : "index";
            if (isInside)
              result = Access(bytes.AsSpan(index + (view ? Start : 0)), parts[0] == "Load", little, size, value);
            yield return $"{function.Name} {index} {result} {Convert.ToHexString(bytes)}";
          }
    }
  }

  private static string Access(Span<byte> at, bool isLoad, bool little, int size, ulong value) {
    if (isLoad)
      return size switch {
        2 => (little ? BinaryPrimitives.ReadUInt16LittleEndian(at) : BinaryPrimitives.ReadUInt16BigEndian(at)).ToString("X4"),
        4 => (little ? BinaryPrimitives.ReadUInt32LittleEndian(at) : BinaryPrimitives.ReadUInt32BigEndian(at)).ToString("X8"),
        _ => (little ? BinaryPrimitives.ReadUInt64LittleEndian(at) : BinaryPrimitives.ReadUInt64BigEndian(at)).ToString("X16")
      };

    switch (size, little) {
      case (2, true): BinaryPrimitives.WriteUInt16LittleEndian(at, (ushort)value); break;
      case (2, false): BinaryPrimitives.WriteUInt16BigEndian(at, (ushort)value); break;
      case (4, true): BinaryPrimitives.WriteUInt32LittleEndian(at, (uint)value); break;
      case (4, false): BinaryPrimitives.WriteUInt32BigEndian(at, (uint)value); break;
      case (_, true): BinaryPrimitives.WriteUInt64LittleEndian(at, value); break;
      default: BinaryPrimitives.WriteUInt64BigEndian(at, value); break;
    }

    return "-";
  }

  [TestCaseSource(nameof(Profiles)), Category("Slow")]
  public void EveryAccess_IsThatOfBinaryPrimitives(JvmProfile profile) {
    var printed = RunHarness(JvmEmitter.Emit(Accesses(), profile), Harness);
    Assert.That(printed.Split('\n'), Is.EqualTo(Expected()));
  }

  [Test]
  public void Handles_AreMadeOncePerWidthAndOrder() {
    // The class of the views reads the handles of the module's.
    var files = JvmEmitter.Emit(Accesses(), JvmProfile.Java17, new JvmEmitOptions { PackageFormat = JvmPackageFormat.Class });
    var made = files.ToDictionary(file => file.Path, file => Encoding.Latin1.GetString(file.GetBytes()));
    Assert.That(made["Words.class"], Does.Contain("byteArrayViewVarHandle").And.Contain(Handle));
    Assert.That(made["Words$Span_B.class"], Does.Not.Contain("byteArrayViewVarHandle"));
    foreach (var name in new[] { "$vh_le_S", "$vh_be_S", "$vh_le_I", "$vh_be_I", "$vh_le_J", "$vh_be_J" })
      Assert.That(made["Words.class"].Split(name), Has.Length.EqualTo(2), name);
  }

  [Test]
  public void Handles_AreOnlyThoseTheModuleUses() {
    var array = L("b", IrType.Array(IrType.U8));
    var word = new IrModule("Words", [Function("Word", IrType.F32, [array], new IrReturn(new IrIntrinsic(IrIntrinsicOp.LoadBig, IrType.F32, [R(array), I(0)])))]);
    Assert.That(Text(JvmProfile.Java21, word), Does.Contain("$vh_be_I").And.Not.Contain("$vh_le").And.Not.Contain("_S").And.Not.Contain("_J"));

    var one = new IrModule("Words", [Function("One", IrType.U8, [array], new IrReturn(new IrArrayLoad(R(array), I(0))))]);
    Assert.That(Text(JvmProfile.Java21, one), Does.Not.Contain(Handle));
  }

  [Test]
  public void Java8_HasNoHandle() => Assert.That(Text(JvmProfile.Java8, Accesses()), Does.Not.Contain(Handle).And.Not.Contain("$vh_"));

  [Test]
  public void Accesses_InAClassAndALambda_AreThoseOfDotNet() {
    var imported = CSharpFrontend.Import("Places.cs", """
      using System;
      using System.Buffers.Binary;
      public sealed class Reader {
        private readonly byte[] _bytes;
        private int _at;
        public Reader(byte[] bytes) { this._bytes = bytes; }
        public uint Next() { var word = BinaryPrimitives.ReadUInt32BigEndian(this._bytes.AsSpan(this._at)); this._at += 4; return word; }
      }
      public static class Places {
        public static uint Second(byte[] bytes) { var reader = new Reader(bytes); reader.Next(); return reader.Next(); }
        public static int Lambda(byte[] bytes, int at) { Func<int, int> word = i => BinaryPrimitives.ReadInt16LittleEndian(bytes.AsSpan(i)); return word(at); }
      }
      """);
    Assert.That(imported.Diagnostics, Is.Empty);
    var module = JvmEmitter.Legalize(imported.Module!, () => PrecomputedImplementations.Module);
    var names = imported.Module!.Functions.Select(function => function.Name).ToArray();
    string Name(string end) => names.Single(name => name.EndsWith(end, StringComparison.Ordinal));
    var type = imported.Module.Name;
    var printed = RunHarness(JvmEmitter.Emit(module), $$"""
      public class Harness {
        public static void main(String[] args) {
          byte[] b = { 0, 0, 0, 0, (byte) 0x89, 0x10, 0x20, (byte) 0xF0 };
          System.out.println(Integer.toHexString({{type}}.{{Name("Second")}}(b)) + " " + {{type}}.{{Name("Lambda")}}(b, 6));
        }
      }
      """);
    Assert.That(printed, Is.EqualTo("891020f0 -4064"));
  }

  [Test]
  public void AnAccess_InTheInitializerOfTheModule_FindsItsHandle() {
    var bytes = new IrIntrinsic(IrIntrinsicOp.ArrayOf, IrType.Array(IrType.U8), [.. Enumerable.Range(1, 8).Select(value => C(IrType.U8, value))]);
    var first = new IrGlobal("first", IrType.U64, C(IrType.U64, 0));
    var module = new IrModule("Start", [
      Function("First", IrType.U64, [], new IrReturn(new IrGlobalRef(first))),
      Function("Begin", false, IrType.Void, [], new IrGlobalAssign(first, new IrIntrinsic(IrIntrinsicOp.LoadBig, IrType.U64, [bytes, I(0)])))
    ]) { Globals = [first], Initializer = "Begin" };
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var printed = RunHarness(JvmEmitter.Emit(module), "public class Harness { public static void main(String[] args) { System.out.println(Long.toHexString(Start.First())); } }");
    Assert.That(printed, Is.EqualTo("102030405060708"));
  }

  [Test, Category("Slow")]
  public void TheClass_ReadBackByTheFrontend_ComputesTheSame() {
    // A view is a class of its own, which the frontend does not read: the accesses on arrays.
    var module = Accesses();
    module = module with { Functions = [.. module.Functions.Where(function => function.Name.EndsWith("Array", StringComparison.Ordinal))] };
    var file = JvmEmitter.Emit(module, JvmProfile.Java21, new JvmEmitOptions { PackageFormat = JvmPackageFormat.Class }).Single();
    var read = JvmTestHarness.ImportAndVerify("Words.class", file.GetBytes());
    Assert.That(read.Globals, Is.Empty);

    var expected = Expected().Where(line => line.Split(' ')[0].EndsWith("Array", StringComparison.Ordinal));
    Assert.That(JvmByteOrderFrontendTests.Calls(read, _buffers, _indexes, _values), Is.EqualTo(expected));
  }

}
