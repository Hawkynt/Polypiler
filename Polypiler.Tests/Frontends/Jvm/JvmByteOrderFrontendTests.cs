using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Frontends.Jvm;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Frontends.Jvm;

/// <summary>Handles of <c>MethodHandles.byteArrayViewVarHandle</c> read from class files (#3062).</summary>
[TestFixture]
public sealed class JvmByteOrderFrontendTests {

  /// <summary>Calls each function on each buffer and index, a store with each value too: its name, the index, the bits of the result or the trap, and the bytes after it.</summary>
  internal static IEnumerable<string> Calls(IrModule module, byte[][] buffers, int[] indexes, ulong[] values) {
    foreach (var function in module.Functions.Where(function => function.IsPublic).OrderBy(function => function.Name, StringComparer.Ordinal))
      foreach (var buffer in buffers)
        foreach (var index in indexes)
          foreach (var value in function.Parameters.Count == 2 ? [0UL] : values) {
            var bytes = buffer.Select(one => (sbyte)one).ToArray();
            string result;
            try {
              result = Bits(IrInterpreter.Call(module, function.Name, function.Parameters.Count == 2 ? [bytes, index] : [bytes, index, Number(function.Parameters[2].Type, value)]));
            } catch (IrException) {
              result = "index";
            }

            yield return $"{function.Name} {index} {result} {Convert.ToHexString([.. bytes.Select(one => (byte)one)])}";
          }
  }

  private static object Number(IrType type, ulong bits) => type.Kind switch {
    // The arms are of different types; without the first cast the compiler would make them all doubles.
    IrTypeKind.I16 => (object)(short)bits,
    IrTypeKind.U16 => (ushort)bits,
    IrTypeKind.I32 => (int)bits,
    IrTypeKind.I64 => (long)bits,
    IrTypeKind.F32 => BitConverter.UInt32BitsToSingle((uint)bits),
    _ => BitConverter.UInt64BitsToDouble(bits)
  };

  private static string Bits(object? value) => value switch {
    null => "-",
    float single => BitConverter.SingleToUInt32Bits(single).ToString("X8"),
    double number => BitConverter.DoubleToUInt64Bits(number).ToString("X16"),
    short number => number.ToString("X4"),
    ushort number => number.ToString("X4"),
    int number => number.ToString("X8"),
    _ => ((long)value).ToString("X16")
  };

  private static string Views(string body) => $$"""
    import java.lang.invoke.*;
    import java.nio.ByteOrder;
    public class Views { {{body}} }
    """;

  [Test, Category("Slow")]
  public void HandlesOfJavac_AreReadAsTheBytesOfAByteBuffer() {
    var types = new[] { "short", "char", "int", "long", "float", "double" };
    var handles = string.Concat(types.SelectMany(type => new[] { "LITTLE", "BIG" }, (type, order) => $$"""
        static final VarHandle {{type}}_{{order}} = MethodHandles.byteArrayViewVarHandle({{type}}[].class, ByteOrder.{{order}}_ENDIAN);
        public static {{type}} load_{{type}}_{{order}}(byte[] b, int i) { return ({{type}}) {{type}}_{{order}}.get(b, i); }
        public static void store_{{type}}_{{order}}(byte[] b, int i, {{type}} v) { {{type}}_{{order}}.set(b, i, v); }

      """));
    byte[][] buffers = [[0x80, 0xFF, 0x01, 0x7F, 0x92, 0xA3, 0x34, 0xC5, 0x56, 0xE7], [1, 2, 3], []];
    int[] indexes = [-1, 0, 1, 2, 3, 6, 7, 8, 9, int.MaxValue];
    ulong[] values = [0x8182838485868788, 0x3FF0000040490FDB];

    var module = JvmTestHarness.ImportAndVerify("Views.class", JvmTestHarness.CompileClass("Views", Views(handles)));
    Assert.That(module.Globals, Is.Empty);
    Assert.That(Calls(module, buffers, indexes, values), Is.EqualTo(OfByteBuffer(types, buffers, indexes, values)));
    Assert.That(JvmTestHarness.EmitPython(module), Does.Not.Contain("VarHandle"));
  }

  /// <summary>The same lines computed from the definition: the bytes from the index on, highest first or lowest first.</summary>
  private static IEnumerable<string> OfByteBuffer(string[] types, byte[][] buffers, int[] indexes, ulong[] values) {
    foreach (var kind in new[] { "load", "store" })
      foreach (var type in types.Order(StringComparer.Ordinal))
        foreach (var order in new[] { "BIG", "LITTLE" })
          foreach (var buffer in buffers)
            foreach (var index in indexes)
              foreach (var value in kind == "load" ? [0UL] : values) {
                var size = type switch { "short" or "char" => 2, "int" or "float" => 4, _ => 8 };
                var bytes = buffer.ToArray();
                var result = "index";
                if (index >= 0 && index <= buffer.Length - size) {
                  var word = bytes.AsSpan(index, size);
                  if (kind == "store")
                    Convert.FromHexString(value.ToString("X16")[^(2 * size)..]).CopyTo(word);

                  if (order == "LITTLE")
                    word.Reverse();
                  result = kind == "store" ? "-" : Convert.ToHexString(word);
                  if (kind == "load" && order == "LITTLE")
                    word.Reverse();
                }

                yield return $"{kind}_{type}_{order} {index} {result} {Convert.ToHexString(bytes)}";
              }
  }

  [Test]
  public void AHandle_BesideTablesAndOfAnotherClass_IsRead() {
    var classes = JvmTestHarness.CompileClasses(
      ("Views.java", Views("static final int[] T = { 5, 6 }; static final VarHandle I = MethodHandles.byteArrayViewVarHandle(int[].class, ByteOrder.LITTLE_ENDIAN); static int n = T.length; public static int first(byte[] b) { return (int) I.get(b, 0) + T[1] + n; }")),
      ("Other.java", "public class Other { public static int second(byte[] b) { return (int) Views.I.get(b, b.length > 4 ? 4 : 0); } }"));
    var module = JvmTestHarness.ImportAndVerify("views.jar", JvmTestHarness.PackJar(classes));
    var bytes = new sbyte[] { 1, 0, 0, 0, 2, 0, 0, 0 };
    var instance = IrInterpreter.Instantiate(module);
    Assert.That(instance.Call("first", bytes), Is.EqualTo(1 + 6 + 2));
    Assert.That(instance.Call("second", bytes), Is.EqualTo(2));
  }

  [TestCase("static final VarHandle H = MethodHandles.arrayElementVarHandle(int[].class); public static int f(int[] a) { return (int) H.get(a, 0); }", "PLY3105", TestName = "Refused_AnElementHandle")]
  [TestCase("static final VarHandle H = MethodHandles.byteArrayViewVarHandle(byte[].class, ByteOrder.LITTLE_ENDIAN); public static int f(byte[] a) { return (byte) H.get(a, 0); }", "PLY3105", TestName = "Refused_AHandleOfBytes")]
  [TestCase("static final VarHandle H = other(int[].class, ByteOrder.LITTLE_ENDIAN); static VarHandle other(Class<?> type, ByteOrder order) { return null; } public static int f(byte[] a) { return (int) H.get(a, 0); }", "PLY3105", TestName = "Refused_AnotherFactory")]
  [TestCase("static VarHandle H = MethodHandles.byteArrayViewVarHandle(int[].class, ByteOrder.LITTLE_ENDIAN); public static int f(byte[] a) { return (int) H.get(a, 0); }", "PLY3105", TestName = "Refused_AHandleThatCanChange")]
  [TestCase("static final VarHandle H = MethodHandles.byteArrayViewVarHandle(int[].class, ByteOrder.nativeOrder()); public static int f(byte[] a) { return (int) H.get(a, 0); }", "PLY3105", TestName = "Refused_TheOrderOfTheHost")]
  [TestCase("static int n = 3; static final VarHandle H; static { if (n > 2) H = MethodHandles.byteArrayViewVarHandle(int[].class, ByteOrder.LITTLE_ENDIAN); else H = MethodHandles.byteArrayViewVarHandle(int[].class, ByteOrder.BIG_ENDIAN); } public static int f(byte[] a) { return (int) H.get(a, 0); }", "PLY3105", TestName = "Refused_AHandleSetInABranch")]
  [TestCase("static final VarHandle H = MethodHandles.byteArrayViewVarHandle(int[].class, ByteOrder.LITTLE_ENDIAN); public static int f(byte[] a) { return (int) H.getVolatile(a, 0); }", "PLY3104", TestName = "Refused_AVolatileAccess")]
  [TestCase("static final VarHandle H = MethodHandles.byteArrayViewVarHandle(int[].class, ByteOrder.LITTLE_ENDIAN); public static long f(byte[] a) { return (long) H.get(a, 0); }", "PLY3104", TestName = "Refused_AWidenedLoad")]
  [TestCase("static final VarHandle H = MethodHandles.byteArrayViewVarHandle(long[].class, ByteOrder.LITTLE_ENDIAN); public static void f(byte[] a) { H.set(a, 0, 1); }", "PLY3104", TestName = "Refused_AWidenedStore")]
  [TestCase("static final VarHandle H = MethodHandles.byteArrayViewVarHandle(int[].class, ByteOrder.LITTLE_ENDIAN), G = MethodHandles.byteArrayViewVarHandle(int[].class, ByteOrder.BIG_ENDIAN); public static int f(byte[] a, boolean b) { return (int) (b ? H : G).get(a, 0); }", "PLY3104", TestName = "Refused_AChosenHandle")]
  [TestCase("static final VarHandle H = MethodHandles.byteArrayViewVarHandle(int[].class, ByteOrder.LITTLE_ENDIAN); public static int f(byte[] a) { VarHandle h = H; return (int) h.get(a, 0); }", "PLY3104", TestName = "Refused_AHandleInAVariable")]
  [TestCase("static final VarHandle H = MethodHandles.byteArrayViewVarHandle(int[].class, ByteOrder.LITTLE_ENDIAN); public static int f(byte[] a) { return H == null ? 1 : 0; }", "PLY3104", TestName = "Refused_AComparedHandle")]
  public void AnotherUseOfAHandle_IsRefused(string body, string code) {
    var result = JvmFrontend.Import("Views.class", JvmTestHarness.CompileClass("Views", Views(body)));
    Assert.That(result.Module, Is.Null);
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.Code), Is.EqualTo(new[] { code }));
  }

}
