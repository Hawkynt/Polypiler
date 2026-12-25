using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Reflection;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.VisualBasic;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.BigInt;

namespace Polypiler.Tests.Backends.VisualBasic;

/// <summary>
/// The integers of any size in Visual Basic .NET (#3280): <c>System.Numerics.BigInteger</c>, its operators
/// and conversions, compiled by Roslyn with the options of the project, integer checks on and off. The
/// interpreter, whose arithmetic is checked against CPython, and node are the oracles.
/// </summary>
[TestFixture]
public sealed class VbNetBigIntTests {

  private static readonly IrLocal _a = new("a", IrType.BigInt), _b = new("b", IrType.BigInt);

  private static IrLocalRef R(IrLocal local) => new(local);

  private static IrBigConst Big(BigInteger value) => new(value);

  private static VisualBasicProfile Profile(bool removeIntegerChecks) => VisualBasicProfile.VbNetLatest with { RemoveIntegerChecks = removeIntegerChecks };

  private static IrFunction F(string name, IrLocal[] parameters, IrExpr result) => new(name, true, result.Type, [.. parameters], [], new IrBlock([new IrReturn(result)]));

  private static string Source(IrModule module, bool removeIntegerChecks = true) {
    var translation = VbNetFixtures.Translate(module, Profile(removeIntegerChecks));
    Assert.That(translation.Problems, Is.Empty, string.Join("\n", translation.Problems));
    return translation.Source!;
  }

  private static string Called(MethodInfo procedure, object[] arguments) {
    try {
      return BigIntCases.Show(procedure.Invoke(null, arguments));
    } catch (TargetInvocationException exception) {
      return "raise " + exception.InnerException!.GetType().Name;
    }
  }

  /// <summary>Holds every call of a module to the interpreter.</summary>
  private static string Compare(IrModule module, IEnumerable<(string Function, object[] Arguments)> calls, bool removeIntegerChecks) {
    var source = Source(module, removeIntegerChecks);
    var assembly = VbNetFixtures.Load(source, null, removeIntegerChecks);
    var procedures = module.Functions.ToDictionary(function => function.Name, function => VbNetFixtures.Procedure(assembly, function.Name));
    var mismatches = calls.Select(call => (call, Expected: BigIntCases.Interpreted(module, call.Function, call.Arguments), Actual: Called(procedures[call.Function], call.Arguments)))
      .Where(result => result.Expected != result.Actual)
      .Select(result => $"{result.call.Function}({string.Join(", ", result.call.Arguments)}): {result.Actual}, the interpreter {result.Expected}").ToList();
    Assert.That(mismatches.Take(20), Is.Empty, $"{mismatches.Count} mismatches\n{source}");
    return source;
  }

  /// <summary>#3280, test design 2 and 5: every operation at the limits of each width.</summary>
  [Test]
  public void EveryOperation_GivesWhatTheInterpreterGives([Values] bool removeIntegerChecks)
    => Compare(BigIntCases.Module(), BigIntCases.Calls(), removeIntegerChecks);

  /// <summary>#3280, test design 3 and 5: each fixed width, wrapping and trapping, at its limits and one past.</summary>
  [Test]
  public void AConversionToAFixedWidth_WrapsOrTraps([Values] bool removeIntegerChecks) {
    IrType[] types = [IrType.I8, IrType.U8, IrType.I16, IrType.U16, IrType.I32, IrType.U32, IrType.I64, IrType.U64];
    var functions = types.SelectMany(type => new[] { IrConversion.Wrap, IrConversion.Trap }.Select(contract => F($"{contract}{type.Kind}", [_a], new IrConvert(type, R(_a), contract))))
      .Concat(types.Select(type => { var x = new IrLocal("x", type); return F($"From{type.Kind}", [x], new IrConvert(IrType.BigInt, R(x))); })).ToList();
    var values = types.SelectMany(type => new[] { (BigInteger)IrOperators.Minimum(type), (BigInteger)IrOperators.Maximum(type) }).SelectMany(limit => new[] { limit - 1, limit, limit + 1 }).Distinct().ToList();
    var calls = functions.Where(function => !function.Name.StartsWith("From", StringComparison.Ordinal)).SelectMany(function => values.Select(value => (function.Name, new object[] { value })));
    object[] extremes = [sbyte.MinValue, byte.MaxValue, short.MinValue, ushort.MaxValue, int.MinValue, uint.MaxValue, long.MinValue, ulong.MaxValue];
    Compare(new("M", functions), calls.Concat(types.Zip(extremes, (type, value) => ($"From{type.Kind}", new[] { value }))), removeIntegerChecks);
  }

  /// <summary>#3280, test design 4: ties, their neighbours, a sticky bit far below, the largest finite number and what is beyond it.</summary>
  [Test]
  public void AConversionToDouble_RoundsToTheNearest([Values] bool removeIntegerChecks) {
    var random = new Random(3280);
    var tops = new[] { BigInteger.One << 53, (BigInteger.One << 53) + 1, (BigInteger.One << 53) + 2, (BigInteger.One << 53) + 3, (BigInteger.One << 54) - 1, (BigInteger.One << 54) + 2, (BigInteger.One << 54) + 6 };
    var values = tops.SelectMany(top => new[] { 0, 1, 2, 9, 10, 11, 12, 64, 900 }.SelectMany(shift => new[] { -1, 0, 1 }.Select(near => (top << shift) + near)))
      .Concat(new[] { 970, 969, 971 }.SelectMany(shift => new[] { -1, 0, 1 }.Select(near => (((BigInteger.One << 54) - 1) << shift) + near)))
      .Concat([(BigInteger)double.MaxValue, (BigInteger)double.MaxValue + 1, (BigInteger.One << 1024) - 1, BigInteger.One << 1024, BigInteger.One << 5000])
      .Concat(Enumerable.Range(0, 400).Select(_ => { var bytes = new byte[random.Next(1, 140)]; random.NextBytes(bytes); return new BigInteger(bytes); }));
    var module = new IrModule("M", [F("ToDouble", [_a], new IrConvert(IrType.F64, R(_a)))]);
    Compare(module, values.SelectMany(value => new[] { value, -value }).Select(value => ("ToDouble", new object[] { value })), removeIntegerChecks);
    Assert.That(Called(VbNetFixtures.Procedure(VbNetFixtures.Load(Source(module)), "ToDouble"), [(((BigInteger.One << 53) + 1) << 20) + 1]), Is.EqualTo(BigIntCases.Show(9.444732965739293e21)), "a tie above which a bit is set");
  }

  /// <summary>#3280, test design 5: a <c>Single</c> is truncated as well, and what is not finite traps.</summary>
  [Test]
  public void ASingle_IsTruncated([Values] bool removeIntegerChecks) {
    var x = new IrLocal("x", IrType.F32);
    Compare(new("M", [F("Of", [x], new IrConvert(IrType.BigInt, R(x), IrConversion.Trap))]),
      new[] { 0f, -2.9f, 1e30f, float.MaxValue, float.NaN, float.NegativeInfinity }.Select(value => ("Of", new object[] { value })), removeIntegerChecks);
  }

  /// <summary>#3280, test design 1: BigInt of JavaScript gives what node gives.</summary>
  [Test]
  public void TheBigIntsOfAScript_ComputeWhatNodeComputes([Values] bool removeIntegerChecks) {
    var imported = JavaScriptFrontend.Import("bigints.js", GoBigIntCases.Script);
    Assert.That(imported.Module, Is.Not.Null, string.Join("\n", imported.Diagnostics));
    var source = Source(imported.Module!, removeIntegerChecks);
    var assembly = VbNetFixtures.Load(source, null, removeIntegerChecks);
    string Outcome(PrototypeCall call) {
      var arguments = call.Arguments.Select(argument => argument is byte[] bytes ? bytes.Clone() : argument).ToArray();
      static string Text(object? value) => value is byte[] bytes ? $"[{string.Join(",", bytes)}]" : BigIntCases.Show(value);
      var result = Text(VbNetFixtures.Procedure(assembly, call.Method).Invoke(null, arguments));
      return arguments is [byte[] given] ? $"{result} | {Text(given)}" : result;
    }

    Assert.That(GoBigIntCases.Calls.Select(entry => $"{entry.Call}: {Outcome(entry.Call)}"), Is.EqualTo(GoBigIntCases.Calls.Select(entry => $"{entry.Call}: {entry.Value}")), source);
  }

  /// <summary>#3280, test design 6: the forms of a constant; a large one is parsed once, whatever reads it.</summary>
  [Test]
  public void AConstant_IsMadeOnce() {
    var large = BigInteger.Pow(10, 30);
    var global = new IrGlobal("Start", IrType.BigInt, Big(-large));
    IrBinary Sum(IrExpr left, IrExpr right) => new(IrBinaryOp.Add, left, right);
    var module = new IrModule("M", [
      F("Small", [_a], Sum(Sum(Sum(Sum(R(_a), Big(0)), Big(1)), Big(-1)), Big(long.MinValue))),
      F("Large", [_a], Sum(Sum(R(_a), Big(large)), Big(large))),
      F("Next", [_a], Sum(Sum(R(_a), Big((BigInteger)long.MaxValue + 1)), new IrGlobalRef(global)))
    ]) { Globals = [global] };
    var source = Emitted(module);
    Assert.That(source, Does.Contain("a + System.Numerics.BigInteger.Zero + System.Numerics.BigInteger.One + System.Numerics.BigInteger.MinusOne + New System.Numerics.BigInteger(&H8000000000000000L)"));
    Assert.That(source.Split("BigInteger.Parse(\"1000000000000000000000000000000\"").Length, Is.EqualTo(2), source);
    Assert.That(source.Split("BigInteger.Parse(").Length, Is.EqualTo(4), source);
    var assembly = VbNetFixtures.Load(source);
    Assert.That(new[] { "Small", "Large", "Next" }.Select(name => VbNetFixtures.Procedure(assembly, name).Invoke(null, [BigInteger.One])),
      Is.EqualTo(new object[] { long.MinValue + BigInteger.One, 2 * large + 1, (BigInteger)long.MaxValue + 2 - large }));
  }

  private static string Emitted(IrModule module) => VisualBasicEmitter.Emit(module, VisualBasicProfile.VbNetLatest)[0].Content;

  /// <summary>#3280, test design 7: a local, a global and an element nothing was stored into are zero.</summary>
  [Test]
  public void WhatNothingWasStoredInto_IsZero([Values] bool removeIntegerChecks) {
    var local = new IrLocal("unset", IrType.BigInt);
    var items = new IrLocal("items", IrType.Array(IrType.BigInt));
    var global = new IrGlobal("Total", IrType.BigInt, null);
    var module = new IrModule("M", [
      new("Unset", true, IrType.BigInt, [], [local], new IrBlock([new IrDeclare(local, null), new IrReturn(R(local))])),
      F("Shared", [], new IrGlobalRef(global)),
      new("Element", true, IrType.BigInt, [], [items], new IrBlock([
        new IrDeclare(items, new IrNewArray(IrType.Array(IrType.BigInt), new IrConst(IrType.I32, 2))),
        new IrStore(R(items), new IrConst(IrType.I32, 1), Big(BigInteger.One << 70)),
        new IrReturn(new IrArrayLoad(R(items), new IrConst(IrType.I32, 0)))]))
    ]) { Globals = [global] };
    var assembly = VbNetFixtures.Load(Source(module, removeIntegerChecks), null, removeIntegerChecks);
    Assert.That(module.Functions.Select(function => VbNetFixtures.Procedure(assembly, function.Name).Invoke(null, [])), Is.All.EqualTo(BigInteger.Zero));
  }

  /// <summary>Every language version for .NET 10, and every framework in the last version.</summary>
  private static IEnumerable<string> Profiles() => VisualBasicProfile.NetAll.Select(profile => profile.Name)
    .Concat(VisualBasicFramework.All.Where(framework => framework != VisualBasicFramework.Default).Select(framework => "vbnet/vb16.9/" + framework.Name));

  /// <summary>#3280, test design 8 and 9: every profile compiles the module without a warning, or refuses the type by name.</summary>
  [TestCaseSource(nameof(Profiles))]
  public void EveryProfile_WritesOrRefusesByName(string name) {
    var profile = VisualBasicProfile.Parse(name);
    foreach (var checks in new[] { true, false }) {
      var checkedProfile = profile with { RemoveIntegerChecks = checks };
      var translation = VbNetFixtures.Translate(BigIntCases.Module(), checkedProfile);
      if (profile.Framework!.Name is "net2.0" or "net3.5") {
        Assert.That(translation.Problems, Is.Not.Empty.And.Some.Contains("PLY2656: type 'bigint'"));
        continue;
      }

      Assert.That(translation.Problems, Is.Empty);
      Assert.That(VbNetFixtures.Complaints(translation.Source!, checkedProfile, ReferenceAssemblies.Of(profile.Framework.Name), checks), Is.Empty, translation.Source);
    }
  }

  /// <summary>The forms: the operators of the type, a helper only for the conversion .NET rounds otherwise.</summary>
  [Test]
  public void AForm_IsVisualBasicsOwnWhereItHasOne() {
    var source = Source(BigIntCases.Module());
    Assert.Multiple(() => {
      foreach (var form in new[] { "Return a + b", "Return a / b", "Return a Mod b", "Return a And b", "Return Not a", "Return a << n", "Return CUInt(a And UInteger.MaxValue)",
        "Return CInt(CUInt(a And UInteger.MaxValue))", "Return CLng(a)", "Return CType(i, System.Numerics.BigInteger)", "Return PlyBigToDouble(a)" })
        Assert.That(source, Does.Contain(form));
    });
    var masked = new IrModule("M", [F("Low", [_a, _b], new IrConvert(IrType.U8, new IrBinary(IrBinaryOp.And, R(_a), Big(255)))), F("High", [_a], new IrConvert(IrType.U8, new IrBinary(IrBinaryOp.And, R(_a), Big(256))))]);
    Assert.That(Emitted(masked), Does.Contain("Return CByte(a And New System.Numerics.BigInteger(255))").And.Contain("Return CByte(a And New System.Numerics.BigInteger(256) And Byte.MaxValue)"), "a value a mask bounds is not masked again");
  }

}
