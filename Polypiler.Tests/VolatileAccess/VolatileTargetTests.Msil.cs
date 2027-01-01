using System;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using Polypiler.Core.Backends.Msil;
using Polypiler.Core.IR;
using Polypiler.Tests.Backends.Msil;

namespace Polypiler.Tests.VolatileAccess;

public sealed partial class VolatileTargetTests {

  // ---------------------------------------------------------------- MSIL (#2050)

  /// <summary>Test design row 4: each element type is ldelema of its type, volatile. and its own ldind or stind; the value round-trips.</summary>
  [TestCaseSource(nameof(Elements))]
  public void Msil_EachElementType_RoundTripsThroughVolatileIndirections(IrType element) {
    var module = Accessors(element);
    Assert.That(MsilEmitter.Check(module), Is.Empty);
    var (array, value) = Sample(element);
    MsilTestHarness.Invoke(module, "Poke", array, 1, value);
    Assert.That(array.GetValue(1), Is.EqualTo(value));
    Assert.That(MsilTestHarness.Invoke(module, "Peek", array, 1), Is.EqualTo(value));
    MsilTestHarness.WithLoadedAssembly(module, assembly => {
      var load = Body(assembly, "Peek");
      var store = Body(assembly, "Poke");
      Assert.That(Contains(load, [0xFE, 0x13, Ldind(element)]), Is.True, "volatile. ldind");
      Assert.That(Contains(store, [0xFE, 0x13, Stind(element)]), Is.True, "volatile. stind");
      Assert.That(Contains(load, [0x8F]) && Contains(store, [0x8F]), Is.True, "ldelema");
    });
  }

  /// <summary>Test design row 3: an index outside the view traps as a plain access does.</summary>
  [TestCase(2)]
  [TestCase(-1)]
  public void Msil_AnIndexOutsideTheView_Throws(int index) {
    var module = Accessors(IrType.I32);
    Assert.That(() => MsilTestHarness.Invoke(module, "Peek", new int[2], index), Throws.InstanceOf<IndexOutOfRangeException>());
    Assert.That(() => MsilTestHarness.Invoke(module, "Poke", new int[2], index, 1), Throws.InstanceOf<IndexOutOfRangeException>());
  }

  /// <summary>The scenarios: the C++ registers translate; the loop of poll holds a volatile. ldind.i4, send two volatile. stind.i1.</summary>
  [Test]
  public void Msil_ThePollingLoopAndTheTwoStores_AreVolatile() {
    var module = Imported();
    Assert.That(MsilEmitter.Check(module), Is.Empty);
    MsilTestHarness.WithLoadedAssembly(module, assembly => {
      Assert.That(Count(Body(assembly, "poll"), [0xFE, 0x13, 0x4A]), Is.EqualTo(1));
      Assert.That(Count(Body(assembly, "send"), [0xFE, 0x13, 0x52]), Is.EqualTo(2));
      Assert.That(Count(Body(assembly, "peek"), [0xFE, 0x13, 0x4A]), Is.EqualTo(1));
    });
  }

  /// <summary>The ldind opcode byte of each number, by ECMA-335 §III.3.42.</summary>
  private static byte Ldind(IrType element) => element.Kind switch {
    IrTypeKind.I8 => 0x46,
    IrTypeKind.U8 => 0x47,
    IrTypeKind.I16 => 0x48,
    IrTypeKind.U16 => 0x49,
    IrTypeKind.I32 => 0x4A,
    IrTypeKind.U32 => 0x4B,
    IrTypeKind.I64 or IrTypeKind.U64 => 0x4C,
    IrTypeKind.F32 => 0x4E,
    _ => 0x4F
  };

  /// <summary>The stind opcode byte of each number, by ECMA-335 §III.3.62.</summary>
  private static byte Stind(IrType element) => element.Kind switch {
    IrTypeKind.I8 or IrTypeKind.U8 => 0x52,
    IrTypeKind.I16 or IrTypeKind.U16 => 0x53,
    IrTypeKind.I32 or IrTypeKind.U32 => 0x54,
    IrTypeKind.I64 or IrTypeKind.U64 => 0x55,
    IrTypeKind.F32 => 0x56,
    _ => 0x57
  };

  private static byte[] Body(Assembly assembly, string name)
    => assembly.GetTypes().Select(type => type.GetMethod(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)).First(method => method is not null)!.GetMethodBody()!.GetILAsByteArray()!;

  private static int Count(byte[] body, byte[] sequence)
    => Enumerable.Range(0, body.Length - sequence.Length + 1).Count(start => body.AsSpan(start, sequence.Length).SequenceEqual(sequence));

  private static bool Contains(byte[] body, byte[] sequence) => Count(body, sequence) > 0;

  private static (Array Array, object Value) Sample(IrType element) => element.Kind switch {
    IrTypeKind.I8 => (new sbyte[3], (sbyte)-7),
    IrTypeKind.U8 => (new byte[3], (byte)250),
    IrTypeKind.I16 => (new short[3], (short)-30000),
    IrTypeKind.U16 => (new ushort[3], (ushort)65000),
    IrTypeKind.I32 => (new int[3], int.MinValue),
    IrTypeKind.U32 => (new uint[3], uint.MaxValue),
    IrTypeKind.I64 => (new long[3], long.MinValue),
    IrTypeKind.U64 => (new ulong[3], ulong.MaxValue),
    IrTypeKind.F32 => (new float[3], -1.5f),
    _ => (new double[3], double.Epsilon)
  };

}
