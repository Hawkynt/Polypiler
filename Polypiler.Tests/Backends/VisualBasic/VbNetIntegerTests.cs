using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using Polypiler.Core.Backends.VisualBasic;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Backends.VisualBasic;

/// <summary>
/// Byte orders, rotations and bit counts in Visual Basic .NET (#3358): every signature of
/// <see cref="IntegerCases"/> and <see cref="FloatViewCases"/>, compiled by Roslyn with the options of the
/// project, computes what the bit-by-bit reference and .NET's <c>BinaryPrimitives</c> give, through the
/// framework's own members where it has them and through the helpers of the library where it does not.
/// </summary>
[TestFixture]
public sealed class VbNetIntegerTests {

  private const string Bits = "System.Numerics.BitOperations.";
  private const string Binary = "System.Buffers.Binary.BinaryPrimitives.";
  private const string Span = "System.MemoryExtensions.AsSpan(a, b)";

  private static readonly IrType Bytes = IrType.Array(IrType.U8);

  private static readonly string[] Frameworks = ["net4.8", "netstandard2.1", "netcoreapp3.1", "net10.0"];

  private static readonly IrIntrinsicOp[] Counts = [
    IrIntrinsicOp.PopCount, IrIntrinsicOp.LeadingZeroCount, IrIntrinsicOp.TrailingZeroCount, IrIntrinsicOp.Log2,
    IrIntrinsicOp.Parity, IrIntrinsicOp.LeadingOneCount, IrIntrinsicOp.TrailingOneCount
  ];

  private static readonly IrIntrinsicOp[] Rotations = [IrIntrinsicOp.RotateLeft, IrIntrinsicOp.RotateRight];

  private static readonly IrIntrinsicOp[] Orders = [IrIntrinsicOp.LoadLittle, IrIntrinsicOp.LoadBig, IrIntrinsicOp.StoreLittle, IrIntrinsicOp.StoreBig, IrIntrinsicOp.ByteSwap];

  private static readonly IReadOnlyList<IntegerCase> Cases = [.. IntegerCases.All.Where(@case => Counts.Contains(@case.Op) || Rotations.Contains(@case.Op) || Orders.Contains(@case.Op))];

  private static VisualBasicProfile Profile(string framework, bool removeIntegerChecks = true)
    => VisualBasicProfile.Parse("vbnet/vb16.9/" + framework) with { RemoveIntegerChecks = removeIntegerChecks };

  private static string Translated(IrModule module, VisualBasicProfile profile) {
    var translation = VbNetFixtures.Translate(module, profile);
    Assert.That(translation.Problems, Is.Empty, string.Join("\n", translation.Problems));
    return translation.Source!;
  }

  /// <summary>Test design 1, 2, 3 and 6: every operation on every width at its boundaries and at random; an older framework's file runs on this .NET as well.</summary>
  [Test, Category("Slow")]
  public void EveryInteger_ComputesWhatTheReferenceComputes([ValueSource(nameof(Frameworks))] string framework, [Values] bool removeIntegerChecks) {
    var source = Translated(IntegerCases.Module(Cases), Profile(framework, removeIntegerChecks));
    var assembly = VbNetFixtures.Load(source, null, removeIntegerChecks);
    var random = new Random(IntegerCases.Seed);
    Assert.Multiple(() => {
      foreach (var @case in Cases) {
        var function = VbNetFixtures.Procedure(assembly, @case.Function);
        var wrong = IntegerCases.Calls(@case, random, 200).FirstOrDefault(call => PrototypeFixture.InvokedOutcome(function, call) != IntegerCases.Expected(@case, call));
        Assert.That(wrong, Is.Null, () => $"{wrong}: {PrototypeFixture.InvokedOutcome(function, wrong!)}, not {IntegerCases.Expected(@case, wrong!)}");
      }
    });
  }

  /// <summary>Test design 3, 4 and 6: every class of floating-point number at every boundary of the index.</summary>
  [Test, Category("Slow")]
  public void EveryNumberInBytes_IsWhatDotNetReadsAndWrites([ValueSource(nameof(Frameworks))] string framework, [Values] bool removeIntegerChecks) {
    var source = Translated(FloatViewCases.Module(), Profile(framework, removeIntegerChecks));
    var assembly = VbNetFixtures.Load(source, null, removeIntegerChecks);
    var random = new Random(IntegerCases.Seed);
    Assert.Multiple(() => {
      foreach (var @case in FloatViewCases.All) {
        var function = VbNetFixtures.Procedure(assembly, @case.Function);
        var wrong = FloatViewCases.Calls(@case, random, 200)
          .FirstOrDefault(call => !FloatViewCases.Matches(@case, call, FloatViewCases.Expected(@case, call), PrototypeFixture.InvokedOutcome(function, call)));
        Assert.That(wrong, Is.Null, () => $"{wrong}: {PrototypeFixture.InvokedOutcome(function, wrong!)}, not {FloatViewCases.Expected(@case, wrong!)}");
      }
    });
  }

  /// <summary>Test design 5: a value that throws is evaluated before the place is checked, and a place outside the array changes nothing.</summary>
  [TestCase(1, 0, null)]
  [TestCase(1, 5, typeof(ArgumentOutOfRangeException))]
  [TestCase(0, 0, typeof(DivideByZeroException))]
  [TestCase(0, 5, typeof(DivideByZeroException))]
  public void AStore_EvaluatesItsValueFirst(int divisor, int position, Type? thrown) {
    IrLocal array = new("a", Bytes), at = new("at", IrType.I32), by = new("by", IrType.I32);
    var value = new IrBinary(IrBinaryOp.Divide, new IrConst(IrType.I32, 0x01020304), new IrLocalRef(by));
    var module = new IrModule("M", [new IrFunction("F", true, IrType.Void, [array, at, by], [], new IrBlock([
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.StoreBig, IrType.Void, [new IrLocalRef(array), new IrLocalRef(at), value]))]))]);
    var source = Translated(module, Profile("net10.0"));
    var function = VbNetFixtures.Procedure(VbNetFixtures.Load(source), "F");
    var bytes = new byte[8];
    TestDelegate call = () => function.Invoke(null, BindingFlags.DoNotWrapExceptions, null, [bytes, position, divisor], null);
    Assert.That(call, thrown is null ? Throws.Nothing : Throws.TypeOf(thrown), source);
    Assert.That(bytes, Is.EqualTo(thrown is null ? new byte[] { 1, 2, 3, 4, 0, 0, 0, 0 } : new byte[8]));
  }

  /// <summary>
  /// A handler of the exception of an index outside an array still gets it: <c>BinaryPrimitives</c> throws
  /// another, so a module that tells the two apart keeps the helper, and any other has the framework's member.
  /// </summary>
  [TestCase("catch (System.IndexOutOfRangeException) { return 7; }", false)]
  [TestCase("catch (System.ArgumentException) { return 8; } catch (System.Exception) { return 9; }", false)]
  [TestCase("catch (System.Exception e) when (e is System.IndexOutOfRangeException) { return 7; }", false)]
  [TestCase("catch (System.Exception e) { return e as System.IndexOutOfRangeException is null ? 9 : 7; }", false)]
  [TestCase("catch (System.Exception) { System.Func<int, int> f = n => { try { return a[n]; } catch (System.IndexOutOfRangeException) { return 7; } }; return f(i); }", false)]
  [TestCase("catch (System.Exception) { return 9; }", true)]
  [TestCase("catch (System.InvalidOperationException) { return 6; }", true)]
  public void AHandler_GetsTheExceptionOfAnIndexOutsideAnArray(string handler, bool isNative) {
    var module = PrototypeFixture.Import("S.cs", "public static class S { static int Read(byte[] a, int i) => a[i] | a[i + 1] << 8 | a[i + 2] << 16 | a[i + 3] << 24;"
      + " public static int F(byte[] a, int i) { try { return Read(a, i); } " + handler + " } public static double G(byte[] a, int i) => System.BitConverter.ToDouble(a, i); }");
    var source = Translated(module, Profile("net10.0"));
    Assert.That(source.Contains("BinaryPrimitives", StringComparison.Ordinal), Is.EqualTo(isNative), source);
    var assembly = VbNetFixtures.Load(source);
    Assert.Multiple(() => {
      foreach (var function in new[] { "F", "G" })
        foreach (var index in new[] { -1, 0, 1, 4, 5, 8, 9 }) {
          var call = new PrototypeCall(function, [new byte[] { 1, 2, 3, 4, 5, 6, 7, 63 }, index]);
          Assert.That(PrototypeFixture.InvokedOutcome(VbNetFixtures.Procedure(assembly, function), call), Is.EqualTo(PrototypeFixture.InterpretedOutcome(module, call)), $"{call}\n{source}");
        }
    });
  }

  /// <summary>The same for a handler among the statements inside an expression; one of every exception tells nothing apart.</summary>
  [Test]
  public void AHandlerInsideAnExpression_GetsTheExceptionAsWell([Values] bool tells, [Values(0, 5)] int position) {
    IrLocal array = new("a", Bytes), at = new("at", IrType.I32), result = new("r", IrType.I32);
    var load = new IrIntrinsic(IrIntrinsicOp.LoadLittle, IrType.I32, [new IrLocalRef(array), new IrLocalRef(at)]);
    var handler = new IrCatch(tells ? IrExceptionClass.IndexOutOfRangeException : IrExceptionClass.Exception, null, null, new IrBlock([new IrAssign(result, new IrConst(IrType.I32, 7))]));
    var guarded = new IrBlockValue(new IrBlock([new IrDeclare(result, null), new IrTry(new IrBlock([new IrAssign(result, load)]), [handler], null)]), new IrLocalRef(result));
    var inside = new IrBinary(IrBinaryOp.GreaterOrEqual, new IrLocalRef(at), new IrConst(IrType.I32, 0));
    var module = new IrModule("M", [new IrFunction("F", true, IrType.I32, [array, at], [result], new IrBlock([new IrReturn(new IrConditional(inside, guarded, new IrConst(IrType.I32, -1)))]))]);
    var source = Translated(module, Profile("net10.0"));
    Assert.That(source.Contains("BinaryPrimitives", StringComparison.Ordinal), Is.EqualTo(!tells), source);
    Assert.That(VbNetFixtures.Procedure(VbNetFixtures.Load(source), "F").Invoke(null, [new byte[] { 1, 2, 0, 0, 0, 0 }, position]), Is.EqualTo(position == 0 ? 0x0201 : 7), source);
  }

  /// <summary>A test for an interface, which no exception of an index is an object of, tells nothing apart.</summary>
  [Test]
  public void ATestForAnInterface_KeepsTheFrameworksMember() {
    var module = PrototypeFixture.Import("S.cs", "public interface I { } public class B { } public class C : B, I { } public static class S {"
      + " public static bool T(B o) => o is I; public static double F(byte[] a) => System.BitConverter.ToDouble(a, 0); }");
    Assert.That(Translated(module, Profile("net10.0")), Does.Contain("BinaryPrimitives").And.Contain("TypeOf o Is I"));
  }

  /// <summary>The body of the one function of a case, translated for a framework.</summary>
  private static string Body(string function, string framework) {
    var @case = IntegerCases.All.Concat(FloatViewCases.All).Single(candidate => candidate.Function == function);
    var source = Translated(IntegerCases.Module([@case], "Snippet"), Profile(framework));
    var lines = source.Split('\n').SkipWhile(line => !line.Contains(" " + function + "(", StringComparison.Ordinal)).Skip(1).TakeWhile(line => !line.StartsWith("    End ", StringComparison.Ordinal));
    return string.Join("\n", lines.Select(line => line.Trim()).Where(line => line != "Return"));
  }

  /// <summary>The lowering table: the framework's own member, a signed or a narrower number on its bits.</summary>
  [TestCase("RotateLeft_u32", "Return " + Bits + "RotateLeft(a, b)")]
  [TestCase("RotateRight_i64", "Return CLng(" + Bits + "RotateRight(CULng(a), b))")]
  [TestCase("RotateLeft_u8", "Return Byte.RotateLeft(a, b)")]
  [TestCase("RotateRight_i16", "Return Short.RotateRight(a, b)")]
  [TestCase("PopCount_u64", "Return " + Bits + "PopCount(a)")]
  [TestCase("LeadingZeroCount_u16", "Return " + Bits + "LeadingZeroCount(CUInt(a)) - 16")]
  [TestCase("TrailingZeroCount_u8", "Return " + Bits + "TrailingZeroCount(CUInt(a) Or 256UI)")]
  [TestCase("LeadingOneCount_u8", "Return " + Bits + "LeadingZeroCount(Not (CUInt(a) << 24))")]
  [TestCase("TrailingOneCount_u32", "Return " + Bits + "TrailingZeroCount(Not a)")]
  [TestCase("Parity_u32", "Return " + Bits + "PopCount(a) And 1")]
  [TestCase("ByteSwap_i32", "Return " + Binary + "ReverseEndianness(a)")]
  [TestCase("LoadLittle_u32", "Return " + Binary + "ReadUInt32LittleEndian(" + Span + ")")]
  [TestCase("LoadBig_i64", "Return " + Binary + "ReadInt64BigEndian(" + Span + ")")]
  [TestCase("LoadLittle_f64", "Return System.BitConverter.Int64BitsToDouble(" + Binary + "ReadInt64LittleEndian(" + Span + "))")]
  [TestCase("StoreBig_u16", Binary + "WriteUInt16BigEndian(" + Span + ", c)")]
  [TestCase("StoreLittle_f32", Binary + "WriteInt32LittleEndian(" + Span + ", System.BitConverter.SingleToInt32Bits(c))")]
  public void AnOperation_IsTheFrameworksOwn(string function, string expected) => Assert.That(Body(function, "net10.0"), Is.EqualTo(expected));

  /// <summary>Test design 7: a member stands from the first framework that has it on, and not in the one before.</summary>
  [TestCase("RotateLeft_u32", "BitOperations", "netstandard2.1", "netcoreapp3.1")]
  [TestCase("PopCount_i8", "BitOperations", "netstandard2.1", "netcoreapp3.1")]
  [TestCase("RotateLeft_u16", "UShort.RotateLeft", "netcoreapp3.1", "net8.0")]
  [TestCase("ByteSwap_u64", "BinaryPrimitives", "netstandard2.0", "netstandard2.1")]
  [TestCase("LoadBig_u32", "BinaryPrimitives", "netstandard2.0", "netstandard2.1")]
  [TestCase("StoreBig_f32", "BinaryPrimitives", "netstandard2.0", "netstandard2.1")]
  public void AMember_StandsFromItsFirstFrameworkOn(string function, string member, string before, string first) {
    Assert.That(Body(function, before), Does.Not.Contain(member));
    Assert.That(Body(function, first), Does.Contain(member));
  }

  /// <summary>Every language version for .NET 10, and every framework in the last version.</summary>
  private static IEnumerable<string> Profiles() => VisualBasicProfile.NetAll.Select(profile => profile.Name)
    .Concat(VisualBasicFramework.All.Where(framework => framework != VisualBasicFramework.Default).Select(framework => "vbnet/vb16.9/" + framework.Name));

  /// <summary>Test design 7: every profile compiles against the reference assemblies of its framework without a warning.</summary>
  [TestCaseSource(nameof(Profiles)), Category("Slow")]
  public void EveryProfile_Compiles(string name) {
    var profile = VisualBasicProfile.Parse(name);
    Assert.Multiple(() => {
      foreach (var module in new[] { IntegerCases.Module(Cases), FloatViewCases.Module() }) {
        var source = Translated(module, profile);
        Assert.That(VbNetFixtures.Complaints(source, profile, ReferenceAssemblies.Of(profile.Framework!.Name)), Is.Empty, source);
      }
    });
  }

}
