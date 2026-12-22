using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Backends.CSharp;

/// <summary>
/// A NaN constant keeps its bits in C# (#2724): .NET's own NaN is <c>float.NaN</c>, any other - Java's,
/// whose sign is clear - its bits through <c>BitConverter.Int64BitsToDouble</c>, as C# folds every NaN
/// expression to .NET's; a module constant that is such a NaN is a field assigned once. The compiled C#
/// reads the bits back, as the interpreter does.
/// </summary>
[TestFixture]
public sealed class CSharpNaNBitsTests {

  private static IrFunction Bits(string name, IrExpr value)
    => new(name, true, value.Type == IrType.F32 ? IrType.I32 : IrType.I64, [], [], new IrBlock([new IrReturn(new IrIntrinsic(IrIntrinsicOp.FloatBits, value.Type == IrType.F32 ? IrType.I32 : IrType.I64, [value]))]));

  private static readonly IrModuleConst _javaNaN = new("JavaNaN", IrType.F32, [0x7FC00000L]);

  private static readonly IrModuleConst _ownNaN = new("OwnNaN", IrType.F64, [unchecked((long)0xFFF8000000000000UL)]);

  private static IrModule Module() => new("Bits", [
    Bits("JavaFloat", new IrConst(IrType.F32, 0x7FC00000L)),
    Bits("JavaDouble", new IrConst(IrType.F64, 0x7FF8000000000000L)),
    Bits("Payload", new IrConst(IrType.F64, 0x7FF0000000000001L)),
    Bits("NegativePayload", new IrConst(IrType.F32, unchecked((int)0xFFC00001))),
    Bits("DotNetFloat", new IrConst(IrType.F32, unchecked((int)0xFFC00000))),
    Bits("DotNetDouble", new IrConst(IrType.F64, unchecked((long)0xFFF8000000000000UL))),
    Bits("Infinity", new IrConst(IrType.F32, 0x7F800000L)),
    Bits("JavaConstant", new IrConstRef(_javaNaN)),
    Bits("OwnConstant", new IrConstRef(_ownNaN))
  ], [_javaNaN, _ownNaN]);

  [TestCase("JavaFloat", "2143289344")]
  [TestCase("JavaDouble", "9221120237041090560")]
  [TestCase("Payload", "9218868437227405313")]
  [TestCase("NegativePayload", "-4194303")]
  [TestCase("DotNetFloat", "-4194304")]
  [TestCase("DotNetDouble", "-2251799813685248")]
  [TestCase("Infinity", "2139095040")]
  [TestCase("JavaConstant", "2143289344")]
  [TestCase("OwnConstant", "-2251799813685248")]
  public void TheCompiledConstant_HasTheBitsOfTheIR(string function, string expected) {
    var module = Module();
    var call = new PrototypeCall(function, []);
    var build = GeneratedCSharp.Compile(LegalizedCSharp.Emit(module).Single().Content, false);
    Assert.That((build.Outcome(call), PrototypeFixture.InterpretedOutcome(module, call)), Is.EqualTo((expected, expected)));
  }

  // .NET's own NaN keeps its name; another is its bits, in every profile; a constant of other bits is no const.
  [TestCase(0)]
  [TestCase(8)]
  public void TheSpelling_IsTheNameOrTheBits(int profile) {
    var text = LegalizedCSharp.Emit(Module(), CSharpProfile.All[profile]).Single().Content;
    Assert.That(text, Does.Contain("(float)global::System.BitConverter.Int64BitsToDouble(9221120237041090560L)")
      .And.Contain("global::System.BitConverter.Int64BitsToDouble(9221120237041090560L)")
      .And.Contain("float.NaN").And.Contain("double.NaN")
      .And.Contain("private static readonly float JavaNaN = ").And.Contain("private const double OwnNaN = double.NaN;"));
  }

}
