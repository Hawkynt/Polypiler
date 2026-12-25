using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Backends.VisualBasic;
using Polypiler.Core.Backends.VisualBasic.Net;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.String;

namespace Polypiler.Tests.Backends.VisualBasic;

/// <summary>
/// The numbers of ECMA-262 in Visual Basic .NET: <c>ToInt32</c> and <c>ToUint32</c> (#3249), the texts of
/// numbers and Booleans (#3250) and <c>parseInt</c> (#3251). Each operation is compiled by Roslyn with the
/// options of its project, integer checks on and off, and computes what the IR interpreter computes; the
/// texts of doubles are held to the committed ones of node as well.
/// </summary>
[TestFixture]
public sealed class VbNetNumberTests {

  /// <summary>The functions of the conversions module the backend writes.</summary>
  private static readonly IReadOnlyList<string> _texts = [.. NumberTextModules.Functions.Where(name => name == "BoolEcma"
    || new[] { "FormatEcma", "Hex", "Binary", "Octal", "Sign", "Decimal", "ParseInt" }.Any(prefix => name.StartsWith(prefix, StringComparison.Ordinal)))];

  private static IrModule Texts { get; } = NumberTextModules.Operations with { Functions = [.. NumberTextModules.Operations.Functions.Where(function => _texts.Contains(function.Name))] };

  /// <summary>A module of one function <c>F</c> of parameters.</summary>
  private static IrModule Module(IrType[] parameters, Func<IrExpr[], IrExpr> body) {
    var locals = parameters.Select((type, index) => new IrLocal("p" + index, type)).ToArray();
    var result = body([.. locals.Select(local => new IrLocalRef(local))]);
    return new("M", [new IrFunction("F", true, result.Type, [.. locals], [], new IrBlock([new IrReturn(result)]))]);
  }

  private static IrModule Word(IrIntrinsicOp op) => Module([IrType.F64], p => new IrIntrinsic(op, op == IrIntrinsicOp.ToInt32 ? IrType.I32 : IrType.U32, [p[0]]));

  private static VisualBasicProfile Profile(bool removeIntegerChecks) => VisualBasicProfile.VbNetLatest with { RemoveIntegerChecks = removeIntegerChecks };

  private static string Compare(IrModule module, IEnumerable<PrototypeCall> calls, bool removeIntegerChecks) {
    var translation = VbNetFixtures.Translate(module, Profile(removeIntegerChecks));
    Assert.That(translation.Problems, Is.Empty, string.Join("\n", translation.Problems));
    var assembly = VbNetFixtures.Load(translation.Source!, null, removeIntegerChecks);
    var procedures = module.Functions.ToDictionary(function => function.Name, function => VbNetFixtures.Procedure(assembly, function.Name));
    var mismatches = calls.Select(call => (call, Expected: PrototypeFixture.InterpretedOutcome(module, call), Actual: PrototypeFixture.InvokedOutcome(procedures[call.Method], call)))
      .Where(result => result.Expected != result.Actual).Select(result => $"{result.call}: {result.Actual}, the interpreter {result.Expected}").ToList();
    Assert.That(mismatches.Take(20), Is.Empty, $"{mismatches.Count} mismatches\n{translation.Source}");
    return translation.Source!;
  }

  /// <summary>Numbers of the test design of #3249: fractions, the 32- and 64-bit limits with their neighbours, what is not finite, zeros and a subnormal.</summary>
  private static IEnumerable<double> Words() {
    var limits = new[] { 0, 1, 1.5, 1.9, 123456, 5e-324, 1L << 31, 1L << 32, 1L << 53, 9223372036854775808.0, 18446744073709551616.0, 1.2089258196146292e24, 1e300, double.MaxValue, double.NaN, double.PositiveInfinity };
    foreach (var limit in limits)
      foreach (var value in new[] { limit, limit - 1, limit + 1, limit - 0.5, limit + 0.5, Math.BitDecrement(limit), Math.BitIncrement(limit) })
        foreach (var signed in new[] { value, -value })
          yield return signed;
  }

  /// <summary>#3249, test design 1 to 6.</summary>
  [Test]
  public void AWord_IsTheOneOfEcma262([Values(IrIntrinsicOp.ToInt32, IrIntrinsicOp.ToUint32)] IrIntrinsicOp op, [Values] bool removeIntegerChecks)
    => Compare(Word(op), Words().Select(value => new PrototypeCall("F", [value])), removeIntegerChecks);

  /// <summary>#3249, the values the standard defines, written out.</summary>
  [TestCase(4294967295.0, -1, 4294967295u)]
  [TestCase(-2147483649.5, 2147483647, 2147483647u)]
  [TestCase(1e21, -559939584, 3735027712u)]
  [TestCase(double.NaN, 0, 0u)]
  [TestCase(double.NegativeInfinity, 0, 0u)]
  public void AWord_HasThePublishedValue(double value, int signed, uint unsigned) {
    object? Called(IrIntrinsicOp op, bool removed) => VbNetFixtures.Procedure(VbNetFixtures.Load(VbNetFixtures.Translate(Word(op), Profile(removed)).Source!, null, removed), "F").Invoke(null, [value]);
    Assert.Multiple(() => {
      foreach (var removed in new[] { true, false }) {
        Assert.That(Called(IrIntrinsicOp.ToInt32, removed), Is.EqualTo(signed));
        Assert.That(Called(IrIntrinsicOp.ToUint32, removed), Is.EqualTo(unsigned));
      }
    });
  }

  /// <summary>#3250, test design 1 and 3 to 7, and #3251, test design 1 and 7: every form of the conversions module.</summary>
  [TestCase(true)]
  [TestCase(false)]
  public void TheTextsOfNumbers_AreThoseOfTheInterpreter(bool removeIntegerChecks)
    => Compare(Texts, NumberTextModules.Calls().Where(call => _texts.Contains(call.Method)), removeIntegerChecks);

  /// <summary>#3250, test design 1: the committed texts of node for the reference vectors.</summary>
  [Test]
  public void ADouble_IsWrittenAsNodeWritesIt() {
    var source = VbNetFixtures.Translate(Texts).Source!;
    var write = VbNetFixtures.Procedure(VbNetFixtures.Load(source), "FormatEcma").CreateDelegate<Func<double, string>>();
    var vectors = NumberTextModules.Vectors().Where(vector => vector.Kind == "f64").Select(vector => (Value: BitConverter.UInt64BitsToDouble(vector.Bits), vector.Ecma)).ToList();
    Assert.That(vectors, Has.Count.GreaterThan(100));
    Assert.That(vectors.Where(vector => write(vector.Value) != vector.Ecma).Select(vector => $"{vector.Ecma}: {write(vector.Value)}").Take(20), Is.Empty, source);
  }

  /// <summary>#3250, test design 3 and 4: the thresholds of the layout, written out as ECMA-262 lays them out.</summary>
  [TestCase(1e21, "1e+21")]
  [TestCase(123456789012345680000.0, "123456789012345680000")]
  [TestCase(1e20, "100000000000000000000")]
  [TestCase(1e15, "1000000000000000")]
  [TestCase(-999999999999999.0, "-999999999999999")]
  [TestCase(1234567890123456.5, "1234567890123456.5")]
  [TestCase(1e-6, "0.000001")]
  [TestCase(-1.5e-6, "-0.0000015")]
  [TestCase(1e-7, "1e-7")]
  [TestCase(-1.25e-7, "-1.25e-7")]
  [TestCase(-0.0, "0")]
  [TestCase(5e-324, "5e-324")]
  [TestCase(double.MaxValue, "1.7976931348623157e+308")]
  [TestCase(double.NaN, "NaN")]
  [TestCase(double.NegativeInfinity, "-Infinity")]
  public void ADouble_HasTheLayoutOfEcma262(double value, string text)
    => Assert.That(VbNetFixtures.Procedure(VbNetFixtures.Load(VbNetFixtures.Translate(Texts).Source!), "FormatEcma").Invoke(null, [value]), Is.EqualTo(text));

  /// <summary>#3250, test design 3: around each power of ten both neighbours, and random bits.</summary>
  [Test]
  public void ADouble_AroundThePowersOfTen_IsWrittenAsTheInterpreterWritesIt() {
    var write = VbNetFixtures.Procedure(VbNetFixtures.Load(VbNetFixtures.Translate(Texts).Source!), "FormatEcma").CreateDelegate<Func<double, string>>();
    var random = new Random(3250);
    var values = Enumerable.Range(-9, 34).Select(exponent => Math.Pow(10, exponent)).SelectMany(power => new[] { power, Math.BitDecrement(power), Math.BitIncrement(power), power * 1.5, power * 1.2345678901234567 })
      .Concat(Enumerable.Range(0, 2000).Select(_ => BitConverter.Int64BitsToDouble(random.NextInt64(long.MinValue, long.MaxValue))))
      .Concat(Enumerable.Range(0, 2000).Select(_ => Math.Pow(10, random.NextDouble() * 32 - 9)));
    Assert.That(values.SelectMany(value => new[] { value, -value }).Where(value => write(value) != NumberTextOperations.FormatEcma(value)).Take(20), Is.Empty);
  }

  /// <summary>#3250, test design 5 and 6: radices, paddings, cases and both modes for every integer type at its limits.</summary>
  [Test]
  public void AnInteger_IsWrittenInEveryRadix([Values] bool removeIntegerChecks) {
    var forms = new (int Radix, int Digits, bool Upper, RadixMode Mode)[] {
      (2, 0, false, RadixMode.TwoComplement), (8, 5, false, RadixMode.TwoComplement), (16, 99, true, RadixMode.TwoComplement), (16, 1, false, RadixMode.TwoComplement),
      (2, 0, false, RadixMode.SignMagnitude), (7, 99, false, RadixMode.SignMagnitude), (10, 0, false, RadixMode.SignMagnitude), (10, 1, true, RadixMode.SignMagnitude),
      (10, 6, false, RadixMode.SignMagnitude), (16, 1, true, RadixMode.SignMagnitude), (36, 3, true, RadixMode.SignMagnitude)
    };
    var types = new (IrType Type, object[] Values)[] {
      (IrType.I8, [sbyte.MinValue, (sbyte)-1, (sbyte)0, sbyte.MaxValue]), (IrType.U8, [(byte)0, byte.MaxValue]),
      (IrType.I16, [short.MinValue, (short)-1, (short)0, short.MaxValue]), (IrType.U16, [(ushort)0, ushort.MaxValue]),
      (IrType.I32, [int.MinValue, -1, 0, int.MaxValue]), (IrType.U32, [0u, uint.MaxValue]),
      (IrType.I64, [long.MinValue, -1L, 0L, long.MaxValue]), (IrType.U64, [0UL, ulong.MaxValue])
    };
    var functions = new List<IrFunction>();
    var calls = new List<PrototypeCall>();
    foreach (var (type, values) in types)
      foreach (var (radix, digits, upper, mode) in forms) {
        var name = $"F{type.Kind}R{radix}D{digits}{(upper ? "U" : "L")}{mode}";
        functions.Add(Module([type], p => NumberTextOperations.Radix(p[0], radix, digits, upper, mode)).Functions[0] with { Name = name });
        calls.AddRange(values.Select(value => new PrototypeCall(name, [value])));
      }
    Compare(new("M", functions), calls, removeIntegerChecks);
  }

  /// <summary>#3250: a Boolean and a negative constant, whose member would bind to the digits alone.</summary>
  [Test]
  public void AConstant_IsWritten() {
    var module = Module([IrType.Bool], p => new IrIntrinsic(IrIntrinsicOp.StrConcat, IrType.String, [
      new IrIntrinsic(IrIntrinsicOp.FormatBoolEcma, IrType.String, [p[0]]), new IrIntrinsic(IrIntrinsicOp.FormatEcma, IrType.String, [new IrConst(IrType.I32, -5)])]));
    var source = VisualBasicEmitter.Emit(module, VisualBasicProfile.VbNetLatest)[0].Content;
    Assert.That(VbNetFixtures.Procedure(VbNetFixtures.Load(source), "F").Invoke(null, [true]), Is.EqualTo("true-5"), source);
  }

  /// <summary>#3251, test design 2 to 6: a computed radix, texts without a digit, white space, ties of rounding, numbers too large.</summary>
  [Test]
  public void ParseInt_ReadsWhatTheInterpreterReads([Values] bool removeIntegerChecks) {
    var module = Module([IrType.String, IrType.I32], p => new IrIntrinsic(IrIntrinsicOp.ParseIntEcma, IrType.F64, [p[0], p[1]]));
    string Binary(int zeros, string tail) => "1" + new string('0', zeros) + tail;
    string[] texts = [
      .. NumberTextModules.Texts, "+", "-", "+-1", "- 1", "0x", "-0x", "0xg", "0x1Ag", " -0x1Ag", "x", "\u0141", "\u017F", "\uFF11", "@", "[", "`", "{", "/", ":", "+0", "-00",
      .. "\t\n\v\f\r \u00A0\u1680\u2000\u200A\u2028\u2029\u202F\u205F\u3000\uFEFF\u0085\u200B".Select(space => space + "11"),
      Binary(52, "1"), Binary(52, "11"), Binary(52, "01"), Binary(53, "1"), Binary(53, "10"), Binary(53, "11"), Binary(53, "01"), Binary(58, "0"), Binary(70, "1"), Binary(52, "1" + new string('0', 30)), Binary(52, "1" + new string('0', 30) + "1"),
      Binary(52, "11" + new string('0', 30)), Binary(1022, ""), Binary(1023, ""), Binary(1100, ""), new string('1', 1023), new string('1', 1024), new string('9', 400), "20000000000001", "20000000000003", "3FFFFFFFFFFFFFF", "10000000000000080", "10000000000000081", "vvvvvvvvvvvvv", "zzzzzzzzzzzzzzzzzzzzz", "000000000000000zzzzzzz9"
    ];
    Compare(module, texts.SelectMany(text => new[] { 0, 1, -1, 2, 3, 4, 7, 8, 10, 16, 32, 35, 36, 37 }.Select(radix => new PrototypeCall("F", [text, radix]))), removeIntegerChecks);
  }

  /// <summary>Every language version for .NET 10, and every framework in the last version.</summary>
  private static IEnumerable<string> Profiles() => VisualBasicProfile.NetAll.Select(profile => profile.Name)
    .Concat(VisualBasicFramework.All.Where(framework => framework != VisualBasicFramework.Default).Select(framework => "vbnet/vb16.9/" + framework.Name));

  /// <summary>#3249 to #3251, the last row of each test design: every profile, against the reference assemblies of its framework, compiles without a warning what it does not refuse by name.</summary>
  [TestCaseSource(nameof(Profiles))]
  public void EveryProfile_WritesOrRefusesByName(string name) {
    var profile = VisualBasicProfile.Parse(name);
    var modern = VbNetCapabilities.Standard.Has(VbNetCapabilities.ShortestFloatText, profile);
    var floating = new[] { "FormatEcma", "ParseInt", "ParseInt16", "ParseInt36", "ParseInt7" };
    foreach (var checks in new[] { true, false }) {
      var checkedProfile = profile with { RemoveIntegerChecks = checks };
      var functions = Texts.Functions.Append(Word(IrIntrinsicOp.ToInt32).Functions[0]).Append(Word(IrIntrinsicOp.ToUint32).Functions[0] with { Name = "U" });
      var module = new IrModule("M", [.. functions.Where(function => modern || !floating.Contains(function.Name))]);
      var translation = VbNetFixtures.Translate(module, checkedProfile);
      Assert.That(translation.Problems, Is.Empty);
      Assert.That(VbNetFixtures.Complaints(translation.Source!, checkedProfile, ReferenceAssemblies.Of(profile.Framework!.Name), checks), Is.Empty, translation.Source);
    }

    var problems = VbNetFixtures.Translate(Texts, profile).Problems;
    if (modern)
      Assert.That(problems, Is.Empty);
    else
      Assert.That(problems, Has.Some.Contains("PLY2657: 'FormatEcma'").And.Some.Contains("PLY2657: 'ParseIntEcma'"));
  }

  /// <summary>#3257: the length of an array that is a <c>UInteger</c>, which less 1 is a <c>Long</c> and no bound of an array.</summary>
  [Test]
  public void AnArray_TakesALengthOfAnUnsignedInteger([Values] bool removeIntegerChecks) {
    var module = Module([IrType.U32], p => new IrArrayLength(new IrNewArray(IrType.Array(IrType.U8), p[0])));
    var source = Compare(module, new[] { 0u, 1u, 3u }.Select(length => new PrototypeCall("F", [length])), removeIntegerChecks);
    var function = VbNetFixtures.Procedure(VbNetFixtures.Load(source, null, removeIntegerChecks), "F");
    foreach (var length in new[] { 0x80000000u, uint.MaxValue })
      Assert.That(() => function.Invoke(null, [length]), Throws.InnerException.TypeOf<OverflowException>(), source);
    Assert.That(VbNetFixtures.Snippet("public static int F(int n) { return new byte[n].Length; }").Source, Does.Contain("New Byte(n - 1) {}"));
  }

  /// <summary>The forms: a helper only where Visual Basic has no expression.</summary>
  [Test]
  public void AForm_IsVisualBasicsOwnWhereItHasOne() {
    var source = VbNetFixtures.Translate(Texts).Source!;
    Assert.That(source, Does.Contain("x.ToString(\"D5\", System.Globalization.CultureInfo.InvariantCulture)").And.Contain("If(x, \"true\", \"false\")")
      .And.Contain("PlyParseInt(x, 0)").And.Contain("PlyRadixSigned(CLng(x), 16, 4, True)"));
    Assert.That(VbNetFixtures.Translate(Word(IrIntrinsicOp.ToInt32)).Source, Does.Contain("Return PlyToInt32(p0)").And.Not.Contain("PlyBits"));
    Assert.That(VbNetHelpers.Needs(VbNetHelpers.Word("Integer", true)), Is.EqualTo(new[] { VbNetHelpers.Bits, "PlyWrapInteger" }));
  }

}
