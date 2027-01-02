using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Numerics;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.Perl;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Perl.PerlIr;

namespace Polypiler.Tests.Backends.Perl;

/// <summary>
/// The closed tagged unions in Perl (#3337): a value is the pair <c>[tag, payload]</c>, since a scalar of perl does not
/// tell a BigInt that fits 64 bits from the Number of that value. Every case runs on perl against the interpreter.
/// </summary>
[TestFixture]
public sealed class PerlUnionTests {

  private static readonly IrType _doubleOrText = IrType.Union(IrType.F64, IrType.String);

  private static readonly IrType _wordOrTruth = IrType.Union(IrType.Bool, IrType.U64);

  private static readonly IrType _pointOrNumber = IrType.Union(IrType.Struct(UnionCases.Point), IrType.I32);

  private static IrExpr Tag(IrExpr value) => new IrUnionTagOf(value);

  private static IrExpr Payload(IrExpr value, int member) => new IrUnionValue(value, member);

  /// <summary>A private function that makes the value its argument names, the last one for any other.</summary>
  private static IrFunction Maker(string name, IrType union, params (int Member, IrExpr Value)[] values) {
    var which = L("which", IrType.I32);
    return Function(name, false, union, [which], [
      .. values.SkipLast(1).Select((value, index) => new IrIf(Bin(IrBinaryOp.Equal, R(which), I(index)), Block(new IrReturn(new IrUnionOf(union, value.Member, value.Value))), null)),
      new IrReturn(new IrUnionOf(union, values[^1].Member, values[^1].Value))
    ]);
  }

  /// <summary>Two values a maker makes, compared.</summary>
  private static IrFunction Compared(string name, string maker, IrType union, IrBinaryOp op) {
    var (a, b) = (L("a", IrType.I32), L("b", IrType.I32));
    return Function(name, IrType.Bool, [a, b], new IrReturn(Bin(op, new IrCall(maker, union, [R(a)]), new IrCall(maker, union, [R(b)]))));
  }

  /// <summary>The doubles <c>==</c> treats alike or apart, then a string that reads as one of them.</summary>
  private static (int, IrExpr)[] Doubles() => [(0, F64(double.NaN)), (0, F64(-0.0)), (0, F64(0.0)), (0, F64(double.PositiveInfinity)), (1, new IrStrConst("0")), (1, new IrStrConst("0.0"))];

  /// <summary>BigInts on and around the limits of a plain perl integer, then the Number of one of them.</summary>
  private static readonly BigInteger[] _bigs = [5, (BigInteger.One << 63) - 1, BigInteger.One << 64, -(BigInteger.One << 63), BigInteger.One << 70];

  /// <summary>Places and payloads the shared cases leave out: a global, a parameter, a local assigned again, a field of an object, a copied struct, and the limits of each kind.</summary>
  private static IrModule Places(bool bigInts) {
    var global = new IrGlobal("state", _doubleOrText, new IrUnionOf(_doubleOrText, 0, F64(1.5))) { Mutability = IrGlobalMutability.Mutable };
    var (holder, field, constructor) = (new IrClassType("Holder"), new IrField("held", _doubleOrText, false), new IrConstructor("Holder.ctor"));
    holder.Inherit(null, []);
    holder.Define([field]);
    holder.DefineMembers([constructor], [], [], []);
    var held = IrType.Object(holder);
    var (self, given) = (L("this", held), L("given", _doubleOrText));
    var (which, u, h, p, s) = (L("which", IrType.I32), L("u", _doubleOrText), L("h", held), L("p", IrType.Struct(UnionCases.Point)), L("s", _pointOrNumber));
    var (point, number) = (_pointOrNumber.UnionType!.Members.ToList().FindIndex(member => member.IsStruct), _pointOrNumber.UnionType!.Members.ToList().FindIndex(member => !member.IsStruct));
    IrExpr Made() => new IrCall("Double", _doubleOrText, [R(which)]);
    var functions = new List<IrFunction> {
      Maker("Double", _doubleOrText, Doubles()),
      Compared("SameDouble", "Double", _doubleOrText, IrBinaryOp.Equal),
      Compared("OtherDouble", "Double", _doubleOrText, IrBinaryOp.NotEqual),
      Maker("Word", _wordOrTruth, (0, B(true)), (0, B(false)), (1, C(IrType.U64, -1)), (1, C(IrType.U64, 1))),
      Compared("SameWord", "Word", _wordOrTruth, IrBinaryOp.Equal),
      Function("WordIsMaximum", IrType.Bool, [which], new IrReturn(Bin(IrBinaryOp.Equal, Payload(new IrCall("Word", _wordOrTruth, [R(which)]), 1), C(IrType.U64, -1)))),
      Function("TagOf", false, IrType.I32, [u], new IrReturn(Tag(R(u)))),
      Function("Passed", IrType.I32, [which], new IrReturn(new IrCall("TagOf", IrType.I32, [Made()]))),
      Function("Global", IrType.I32, [which],
        new IrGlobalAssign(global, Made()),
        new IrReturn(Tag(new IrGlobalRef(global)))),
      Function("Assigned", IrType.I32, [which],
        new IrDeclare(u, new IrUnionOf(_doubleOrText, 1, new IrStrConst("x"))),
        new IrAssign(u, Made()),
        new IrReturn(Tag(R(u)))),
      Function("Holder.ctor", false, IrType.Void, [self, given], new IrFieldStore(R(self), field, R(given))),
      Function("Field", IrType.I32, [which],
        new IrDeclare(h, new IrNew(held, constructor, [Made()])),
        new IrReturn(Tag(new IrFieldLoad(R(h), field)))),
      // The union holds the point as it was: the store into the variable after it does not reach the payload.
      Function("Copied", IrType.I32, [which],
        new IrDeclare(p, new IrStructNew(IrType.Struct(UnionCases.Point), [I(1), F64(1.5)])),
        new IrDeclare(s, new IrUnionOf(_pointOrNumber, point, R(p))),
        new IrFieldStore(R(p), UnionCases.Point.Fields[0], R(which)),
        new IrReturn(new IrFieldLoad(Payload(R(s), point), UnionCases.Point.Fields[0]))),
      Function("Chosen", IrType.I32, [which], new IrReturn(Payload(
        new IrConditional(Bin(IrBinaryOp.Equal, R(which), I(0)), new IrUnionOf(_pointOrNumber, number, I(int.MinValue)), new IrUnionOf(_pointOrNumber, number, I(int.MaxValue))), number)))
    };
    if (bigInts) {
      var type = BigNumberUnionCases.BigOrNumber;
      functions.Add(Maker("Big", type, [.. _bigs.Select(big => (BigNumberUnionCases.Big, (IrExpr)new IrBigConst(big))), (BigNumberUnionCases.Number, F64(5))]));
      functions.Add(Compared("SameBig", "Big", type, IrBinaryOp.Equal));
      functions.Add(Function("BigTag", IrType.I32, [which], new IrReturn(Tag(new IrCall("Big", type, [R(which)])))));
      foreach (var (big, index) in _bigs.Select((big, index) => (big, index)))
        functions.Add(Function($"IsBig{index}", IrType.Bool, [which], new IrReturn(Bin(IrBinaryOp.Equal, Payload(new IrCall("Big", type, [R(which)]), BigNumberUnionCases.Big), new IrBigConst(big)))));
    }
    return new IrModule("Places", functions) { Types = [UnionCases.Point, holder], Globals = [global] };
  }

  private static IReadOnlyList<(string Function, int[] Arguments)> PlaceCalls(bool bigInts) {
    IEnumerable<(string, int[])> One(string function, int count) => Enumerable.Range(0, count).Select(which => (function, new[] { which }));
    IEnumerable<(string, int[])> Two(string function, int count) => Enumerable.Range(0, count * count).Select(pair => (function, new[] { pair / count, pair % count }));
    return [
      .. Two("SameDouble", 6), .. Two("OtherDouble", 6), .. Two("SameWord", 4), .. One("WordIsMaximum", 4),
      .. One("Passed", 6), .. One("Global", 6), .. One("Assigned", 6), .. One("Field", 6), .. One("Copied", 2), .. One("Chosen", 2),
      .. bigInts ? [.. Two("SameBig", 6), .. One("BigTag", 6), .. Enumerable.Range(0, _bigs.Length).SelectMany(index => One($"IsBig{index}", 6))] : Array.Empty<(string, int[])>()
    ];
  }

  private static IEnumerable<TestCaseData> Profiles() {
    foreach (var name in new[] { "perl/5", "perl/5.8", "perl/5.6" })
      foreach (var storage in new[] { PerlByteStorage.Array, PerlByteStorage.String })
        yield return new TestCaseData(PerlProfile.Parse(name) with { ByteStorage = storage }).SetArgDisplayNames(name, storage.ToString());
  }

  /// <summary>The form of each node: the pair, its elements, the checked payload and the comparison with the tags of the string members.</summary>
  [Test]
  public void AValue_IsThePairOfItsTagAndItsPayload() {
    var text = Emit(UnionCases.Module());

    Assert.Multiple(() => {
      Assert.That(text, Does.Contain("return [0, 7]").And.Contain("return [1, \"a\"];"), "made");
      Assert.That(text, Does.Contain("return _make($which)->[0];").And.Contain("return $u->[1] if $u->[0] == 1;"), "the tag and a tested payload");
      Assert.That(text, Does.Contain("_ply_union(_make($which), 1)"), "an untested payload");
      Assert.That(text, Does.Contain("return _ply_union_eq(_make($a_), _make($b_), 1);").And.Contain("return (_ply_union_eq(_make($a_), _make($b_), 1) ? 0 : 1);"), "compared");
    });
  }

  /// <summary>The shared cases of every backend (#1596): every kind of member, the trap of another member and the comparison.</summary>
  [TestCaseSource(nameof(Profiles))]
  public void TheCases_ComputeWhatTheInterpreterComputes(PerlProfile profile) => Run(UnionCases.Module(), UnionCases.Calls(), profile);

  /// <summary>Every other place of a union, and the limits of a double, an unsigned 64-bit integer and, where the profile has one, a BigInt.</summary>
  [TestCaseSource(nameof(Profiles))]
  public void ThePlacesAndLimits_ComputeWhatTheInterpreterComputes(PerlProfile profile)
    => Run(Places(profile.HasBigInt), PlaceCalls(profile.HasBigInt), profile);

  /// <summary>A list and an array of BigInts of which one element is set to the Number 0, as <c>OpCodes.ClearArray</c> clears the state of Whirlpool (#3015).</summary>
  [Test]
  public void TheBigNumberCases_ComputeWhatTheInterpreterComputes() => Run(BigNumberUnionCases.Module(), BigNumberUnionCases.Calls(), PerlProfile.Default);

  /// <summary>A new array of a union holds its first member's zero in every element, of a length of 0 too.</summary>
  [Test]
  public void TheFreshUnionArrays_ComputeWhatTheInterpreterComputes() => Run(FreshUnionCases.Module(), FreshUnionCases.Calls(), PerlProfile.Default);

  /// <summary>A counter used behind its loop, as by the second loop over it, stays a variable of the block; one the loop alone uses is the range's.</summary>
  [Test]
  public void ACounterUsedBehindItsLoop_IsDeclaredBeforeIt() {
    var (n, i, j, k) = (L("n", IrType.I32), L("i", IrType.I32), L("j", IrType.I32), L("k", IrType.I32));
    IrFor Counted(IrLocal counter) => new(Bin(IrBinaryOp.Less, R(counter), R(n)), Block(new IrAssign(k, R(counter))), Block(new IrAssign(counter, Bin(IrBinaryOp.Add, R(counter), I(1)))));
    var text = Emit(new IrModule("M", [Function("f", IrType.I32, [n], new IrDeclare(k, I(0)), new IrDeclare(i, I(0)), Counted(i), new IrDeclare(j, I(0)), Counted(j), new IrReturn(R(i)))]));

    Assert.That(text, Does.Contain("my $i = 0;").And.Contain("for my $j (0 .. $n - 1)").And.Not.Contain("for my $i"));
  }

  [TestCase(IrBinaryOp.Equal)]
  [TestCase(IrBinaryOp.NotEqual)]
  public void ComparingAUnionWithAStructMember_IsRefusedByName(IrBinaryOp op) {
    var (a, b) = (L("a", UnionCases.Kinds), L("b", UnionCases.Kinds));
    var module = new IrModule("M", [UnionCases.BoxConstructor(), Function("F", IrType.Bool, [a, b], new IrReturn(Bin(op, R(a), R(b))))]) { Types = [UnionCases.Point, UnionCases.Box] };

    Assert.That(Problems(module), Has.Some.Contains(PerlEmitter.OperationUnsupportedCode).And.Some.Contains($"== of {UnionCases.Kinds}"));
  }

  /// <summary>A BigInt member has no form in a profile without BigInt, which refuses it as it refuses any BigInt.</summary>
  [TestCase("perl/5.6")]
  [TestCase("perl/5.8")]
  public void ABigIntMember_IsRefusedWhereTheProfileHasNone(string profile)
    => Assert.That(Problems(BigNumberUnionCases.Module(), PerlProfile.Parse(profile)), Has.Some.Contains(PerlEmitter.TypeUnsupportedCode).And.Some.Contains("bigint"));

  /// <summary>Runs every call of a module on perl and compares what it prints with the interpreter's answers.</summary>
  private static void Run(IrModule module, IReadOnlyList<(string Function, int[] Arguments)> calls, PerlProfile profile) {
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var source = Legalized(module, profile);
    var names = PerlEmitter.FunctionNames(module);
    var truths = module.Functions.Where(function => function.ReturnType == IrType.Bool).Select(function => function.Name).ToHashSet();
    var rows = string.Join(",\n  ", calls.Select(call => $"[\\&{module.Name}::{names[call.Function]}, {(truths.Contains(call.Function) ? 1 : 0)}, {string.Join(", ", call.Arguments)}]"));
    var script = $$"""
      use strict;
      use warnings FATAL => 'all';
      use {{module.Name}};
      for my $row (
        {{rows}}
      ) {
        my ($function, $truth, @arguments) = @$row;
        my $result = eval { $function->(@arguments) };
        die $@ if $@ && $@ !~ /^InvalidCast: /;
        print $@ ? 'trap' : $truth ? ($result ? 'true' : 'false') : $result, "\n";
      }
      """;
    var directory = Directory.CreateTempSubdirectory("polypiler-perl-union-");
    try {
      File.WriteAllText(Path.Combine(directory.FullName, module.Name + ".pm"), source);
      File.WriteAllText(Path.Combine(directory.FullName, "run.pl"), script);
      var start = new ProcessStartInfo(PerlTool.Executable, ["-I", directory.FullName, Path.Combine(directory.FullName, "run.pl")]) { RedirectStandardOutput = true, RedirectStandardError = true };
      using var process = Process.Start(start)!;
      var error = process.StandardError.ReadToEndAsync();
      var output = process.StandardOutput.ReadToEnd();
      process.WaitForExit();
      Assert.That((process.ExitCode, error.Result), Is.EqualTo((0, "")), source);
      Assert.That(calls.Zip(output.ReplaceLineEndings("\n").TrimEnd('\n').Split('\n'), (call, line) => $"{call.Function}({string.Join(", ", call.Arguments)}) = {line}"),
        Is.EqualTo(calls.Select(call => $"{call.Function}({string.Join(", ", call.Arguments)}) = {UnionCases.Expected(module, call.Function, call.Arguments)}")), source);
    } finally {
      directory.Delete(true);
    }
  }

}
