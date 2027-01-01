using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using Polypiler.Cli;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Core.IR.Interpreter;
using Polypiler.Core.Optimize;
using Polypiler.Core.Optimize.Target;
using static Polypiler.Tests.Backends.Cpp.CppTestHarness;

namespace Polypiler.Tests.Backends.Cpp;

/// <summary>Calls of functions that make a word of consecutive bytes, as one load (#4714).</summary>
[TestFixture]
public sealed class CppWordCallTests {

  private static readonly IrType _bytes = IrType.Array(IrType.U8);
  private static readonly IrType _list = IrType.List(IrType.U8);
  private static readonly IrType _view = IrType.ReadOnlySpan(IrType.U8);
  private static readonly IrLocal _a = L("a", _bytes), _b = L("b", _bytes), _l = L("l", _list), _v = L("v", _view), _s = L("s", IrType.Array(IrType.I8));
  private static readonly IrLocal _n = L("n", IrType.I32), _w = L("w", IrType.I64);

  private static IrConvert As(IrType type, IrExpr value, IrConversion contract = IrConversion.Wrap) => new(type, value, contract);

  private static IrExpr Plus(IrExpr index, long amount) => Bin(IrBinaryOp.Add, index, C(index.Type, amount));

  private static IrExpr Byte(IrExpr bytes, IrExpr index) => bytes.Type.IsList ? new IrCollection(IrCollectionOp.ListGet, IrType.U8, [bytes, index]) : new IrArrayLoad(bytes, index);

  private static IrExpr[] At(IrExpr bytes, params int[] indexes) => [.. indexes.Select(index => Byte(bytes, I(index)))];

  private static IrExpr[] From(IrExpr bytes, IrExpr index, int count = 4) => [.. Enumerable.Range(0, count).Select(offset => Byte(bytes, offset == 0 ? index : Plus(index, offset)))];

  /// <summary>A function of <paramref name="count"/> numbers that puts number <c>k</c> at byte <c>slot(k)</c> of its result.</summary>
  private static IrFunction Pack(int count, Func<int, int> slot, IrType? result = null, Func<IrExpr, IrExpr>? body = null) {
    var type = result ?? (count == 8 ? IrType.U64 : IrType.U32);
    var parameters = Enumerable.Range(0, count).Select(index => L("p" + index, type)).ToArray();
    var value = parameters.Select((parameter, index) => {
      IrExpr read = Bin(IrBinaryOp.And, R(parameter), C(type, 255));
      return slot(index) == 0 ? read : Bin(IrBinaryOp.ShiftLeft, read, I(8 * slot(index)));
    }).Aggregate((left, right) => Bin(IrBinaryOp.Or, left, right));
    return Function("pack", false, type, parameters, new IrReturn(body?.Invoke(value) ?? value));
  }

  private static IrFunction Little(int count = 4, IrType? type = null) => Pack(count, index => index, type);

  private static IrFunction Big(int count = 4, IrType? type = null) => Pack(count, index => count - 1 - index, type);

  /// <summary>A module whose <c>f</c> has nine bytes from 1 on in an array, a list and a view, and gives what a call of <c>pack</c> does.</summary>
  private static IrModule Module(IrFunction pack, IrExpr[] arguments, params IrStmt[] first) {
    IrExpr[] bytes = [.. Enumerable.Range(1, 9).Select(value => C(IrType.U8, value))];
    return new("M", [Function("f", pack.ReturnType, [_n, _w], [
      new IrDeclare(_a, new IrIntrinsic(IrIntrinsicOp.ArrayOf, _bytes, bytes)),
      new IrDeclare(_b, new IrIntrinsic(IrIntrinsicOp.ArrayOf, _bytes, bytes)),
      new IrDeclare(_s, new IrNewArray(_s.Type, I(9))),
      new IrDeclare(_l, new IrCollection(IrCollectionOp.ListOf, _list, bytes)),
      new IrDeclare(_v, new IrIntrinsic(IrIntrinsicOp.ViewOf, _view, [R(_b)])),
      .. first,
      new IrReturn(new IrCall("pack", pack.ReturnType, [.. arguments.Zip(pack.Parameters, (argument, parameter) => argument.Type == parameter.Type ? argument : As(parameter.Type, argument))]))
    ]), pack]);
  }

  private static string Ran(IrModule module, int n, long w) {
    var ran = IrInterpreter.Run(module, "f", [IrValue.Of(IrType.I32, n), IrValue.Of(IrType.I64, w)]);
    return $"{ran.Outcome} {ran.Value} {(ran.Trap == IrTrap.ArgumentOutOfRange ? IrTrap.IndexOutOfRange : ran.Trap)}";
  }

  /// <summary>What the call became, with the results of both modules compared.</summary>
  private static string Of(IrFunction pack, IrExpr[] arguments, params IrStmt[] first) {
    var module = Module(pack, arguments, first);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var changed = CppWordCalls.Run(module);
    Assert.That(IrVerifier.Verify(changed), Is.Empty);
    foreach (var (n, w) in new[] { int.MinValue, int.MinValue + 3, -4, -1, 0, 1, 2, 5, 6, 7, 8, 9, int.MaxValue - 2, int.MaxValue }.SelectMany(n => new[] { (n, (long)n), (n, n + (1L << 32)) }))
      Assert.That(Ran(changed, n, w), Is.EqualTo(Ran(module, n, w)), $"f({n}, {w})");
    return changed.Functions.Count == module.Functions.Count ? "" : Text(((IrReturn)changed.Functions[0].Body.Statements[^1]).Value!);
  }

  private static string Text(IrExpr value) => value switch {
    IrConvert conversion => $"{conversion.Type}({Text(conversion.Operand)})",
    IrIntrinsic { Op: IrIntrinsicOp.LoadLittle or IrIntrinsicOp.LoadBig, Arguments: [var bytes, var index] } load => $"{(load.Op == IrIntrinsicOp.LoadLittle ? "little" : "big")}.{load.Type} {Text(bytes)}[{Text(index)}]",
    IrCollection { Op: IrCollectionOp.ListCopyToArray, Arguments: [var list] } => $"copy {Text(list)}",
    IrBinary { Op: IrBinaryOp.Add } sum => $"{Text(sum.Left)}+{Text(sum.Right)}",
    IrBinary { Op: IrBinaryOp.Multiply } product => $"{Text(product.Left)}*{Text(product.Right)}",
    IrLocalRef read => read.Local.Name,
    IrConst constant => $"{constant.Value}",
    _ => value.GetType().Name
  };

  private static void Stays(IrFunction pack, IrExpr[] arguments, string why, params IrStmt[] first) => Assert.That(Of(pack, arguments, first), Is.Empty, why);

  [TestCase(2, "u16")]
  [TestCase(4, "u32")]
  [TestCase(8, "u64")]
  public void ConsecutiveBytes_AreOneLoad(int count, string type) => Assert.Multiple(() => {
    var whole = count == 2 ? "u32(" : "";
    var end = count == 2 ? ")" : "";
    Assert.That(Of(Little(count), From(R(_a), R(_n), count)), Is.EqualTo($"{whole}little.{type} a[n]{end}"));
    Assert.That(Of(Big(count), From(R(_a), R(_n), count)), Is.EqualTo($"{whole}big.{type} a[n]{end}"));
    Assert.That(Of(Little(count), From(R(_v), R(_n), count)), Is.EqualTo($"{whole}little.{type} v[n]{end}"));
    Assert.That(Of(Big(count), From(R(_l), R(_n), count)), Is.EqualTo($"{whole}big.{type} copy l[n]{end}"));
  });

  [Test]
  public void AnIndex_MayBeAnySumWithAConstant() => Assert.Multiple(() => {
    Assert.That(Of(Little(), At(R(_a), 0, 1, 2, 3)), Is.EqualTo("little.u32 a[0]"));
    Assert.That(Of(Big(), At(R(_a), 5, 6, 7, 8)), Is.EqualTo("big.u32 a[5]"));
    Assert.That(Of(Big(), At(R(_a), 6, 7, 8, 9)), Is.EqualTo("big.u32 a[6]"), "one byte too far");
    Assert.That(Of(Little(), At(R(_a), 3, 2, 1, 0)), Is.EqualTo("big.u32 a[0]"), "the last byte first");
    Assert.That(Of(Little(), From(R(_a), Bin(IrBinaryOp.Multiply, R(_n), I(4)))), Is.EqualTo("little.u32 a[n*4]"));
    Assert.That(Of(Little(), From(R(_a), Plus(R(_n), 2))), Is.EqualTo("little.u32 a[n+2]"));
    Assert.That(Of(Little(), [Byte(R(_a), Plus(R(_n), 0)), Byte(R(_a), Bin(IrBinaryOp.Add, I(1), R(_n))), Byte(R(_a), Plus(R(_n), 2)), Byte(R(_a), Bin(IrBinaryOp.Subtract, R(_n), I(-3)))]), Is.EqualTo("little.u32 a[n]"));
    // Sums in a number without a sign wrap as those with one.
    IrExpr Unsigned(long amount) => As(IrType.I32, Bin(IrBinaryOp.Add, As(IrType.U32, R(_n)), C(IrType.U32, amount)));
    Assert.That(Of(Little(), [Byte(R(_a), R(_n)), .. new[] { 1, 2, 3 }.Select(amount => Byte(R(_a), Unsigned(amount)))]), Is.EqualTo("little.u32 a[n]"));
    Assert.That(Of(Little(), [Byte(R(_a), Unsigned(uint.MaxValue)), Byte(R(_a), R(_n)), Byte(R(_a), Unsigned(1)), Byte(R(_a), Unsigned(2))]), Does.StartWith("little.u32 a[i32("));
  });

  [Test]
  public void BytesThatAreNoWord_StayArguments() => Assert.Multiple(() => {
    Stays(Little(), At(R(_a), 0, 1, 2, 4), "a gap");
    Stays(Little(), At(R(_a), 1, 0, 2, 3), "a wrong order");
    Stays(Little(), At(R(_a), 0, 0, 2, 3), "a byte twice");
    Stays(Little(), [.. At(R(_a), 0, 1), .. At(R(_b), 2, 3)], "two arrays");
    Stays(Little(), [.. At(R(_s), 0, 1, 2, 3)], "signed bytes");
    Stays(Little(), [.. At(R(_a), 0, 1, 2), U(4)], "a number");
    Stays(Little(), [U(4), .. At(R(_a), 1, 2, 3)], "a number first");
    Stays(Little(), [.. At(R(_a), 0, 1, 2), Byte(R(_a), R(_n))], "a constant and a variable");
    Stays(Little(), [Byte(R(_a), R(_n)), .. At(R(_a), 1, 2, 3)], "a variable and constants");
    Stays(Little(), [.. From(R(_a), R(_n), 3), Byte(R(_a), Plus(As(IrType.I32, R(_w)), 3))], "two variables");
    var i = L("i", IrType.I32);
    Stays(Little(), [.. Enumerable.Range(0, 4).Select(offset => Byte(R(_a), Plus(new IrStep(R(i), true, true, false), offset)))], "an index that writes", new IrDeclare(i, I(0)));
    Stays(Little(), [.. Enumerable.Range(0, 4).Select(offset => Byte(new IrIntrinsic(IrIntrinsicOp.ArrayOf, _bytes, [.. At(R(_a), 0, 1, 2, 3)]), I(offset)))], "an array made for every byte");
  });

  /// <summary>Where the bytes stand may take a read of its own, which a call among it may change.</summary>
  [Test]
  public void BytesBehindAnotherRead_AreOneLoad() => Assert.Multiple(() => {
    const string row = "static byte[] Row(List<byte[]> rows, int n) => rows[n]; ";
    Assert.That(Written("public static uint F(List<byte[]> rows, int n) => Little(rows[n][0], rows[n][1], rows[n][2], rows[n][3]);"), Does.Contain("ply_load_endian<std::uint32_t, true>(").And.Not.Contain("little("));
    Assert.That(Written("public static uint F(List<byte> a) => Little(a[a.Count - 4], a[a.Count - 4 + 1], a[a.Count - 4 + 2], a[a.Count - 4 + 3]);"), Does.Contain("ply_load_endian<std::uint32_t, true>(a, ").And.Not.Contain("little("));
    Assert.That(Written("static readonly byte[] _b = new byte[4]; public static void S(int n) => _b[n] = 1; public static uint F(int n) => Little(_b[n], _b[n + 1], _b[n + 2], _b[n + 3]);"), Does.Contain("ply_load_endian<std::uint32_t, true>(").And.Not.Contain("little("));
    Assert.That(Written("static int _c; " + row + "static int Next() => ++_c; public static uint F(List<byte[]> rows) => Little(Row(rows, Next())[0], Row(rows, Next())[1], Row(rows, Next())[2], Row(rows, Next())[3]);"), Does.Contain("little(").And.Not.Contain("ply_load_endian"));
  });

  /// <summary>A word of a table is a read of it: the table stays a constant.</summary>
  [TestCase("static byte[] _t = { 1, 2, 3, 4, 5 }; public static uint F(int n) => Little(_t[n], _t[n + 1], _t[n + 2], _t[n + 3]);", "_t", true)]
  [TestCase("public static uint F(int n) { var t = new List<byte>(new byte[] { 1, 2, 3, 4, 5 }); return Little(t[n], t[n + 1], t[n + 2], t[n + 3]); }", "t", true)]
  [TestCase("public static uint F(int n) { var t = new byte[] { 1, 2, 3, 4, 5 }; return Little(t[n], t[n + 1], t[n + 2], t[n + 3]); }", "t", true)]
  [TestCase("static byte[] _t = { 1, 2, 3, 4, 5 }; public static void S(int n) => _t[n] = 1; public static uint F(int n) => Little(_t[n], _t[n + 1], _t[n + 2], _t[n + 3]);", "_t", false)]
  public void AWordOfATable_LeavesItAConstant(string members, string name, bool isConstant) {
    var written = Written(members);
    Assert.Multiple(() => {
      Assert.That(written, Does.Contain("ply_load_endian<std::uint32_t, true>(").And.Not.Contain("little("));
      Assert.That(Regex.IsMatch(written, $@"constexpr std::array<std::uint8_t, 5> \w*{name}\b"), Is.EqualTo(isConstant), written);
    });
  }

  /// <summary>A parameter given only tables is a view of them, also where it reads words.</summary>
  [TestCase("byte[]", "new byte[] { 1, 2, 3, 4, 5 }")]
  [TestCase("List<byte>", "new List<byte>(new byte[] { 1, 2, 3, 4, 5 })")]
  public void AParameterGivenATable_ReadsWordsOfAView(string type, string table)
    => Assert.That(Written($"static uint R({type} a, int n) => Little(a[n], a[n + 1], a[n + 2], a[n + 3]); public static uint F(int n) {{ var t = {table}; return R(t, n) + R(t, n + 1); }}"),
      Does.Contain("r(std::span<const std::uint8_t> a, std::int32_t n)").And.Contain("return ply_load_endian<std::uint32_t, true>(a, n);").And.Contain("constexpr std::array<std::uint8_t, 5> t"));

  /// <summary>A slice that is only read is a view (#4592), also where words are read from it, but in a module that tells the exceptions apart.</summary>
  [TestCase("Exception", "std::span<const std::uint8_t> p = ")]
  [TestCase("IndexOutOfRangeException", "std::vector<std::uint8_t> p = ")]
  [TestCase("ArgumentOutOfRangeException", "std::vector<std::uint8_t> p = ")]
  public void AWordOfASlice_IsReadInAView(string exception, string declared)
    => Assert.That(Written($"public static uint F(byte[] d, int i) {{ try {{ var p = d.AsSpan(i, 4).ToArray(); return Little(p[0], p[1], p[2], p[3]); }} catch ({exception}) {{ return 7; }} }}"),
      Does.Contain(declared).And.Contain("return ply_load_endian<std::uint32_t, true>(p, 0);"));

  [Test]
  public void AWordOfASliceOfAList_IsReadInAView() {
    const string source = """
      function pack(a, b, c, d) { return (((d & 255) << 24) | ((c & 255) << 16) | ((b & 255) << 8) | (a & 255)) >>> 0; }
      export class K {
        constructor() { /** @type {uint8[]} */ this.b = []; }
        /** @param {uint8} v */
        add(v) { this.b.push(v); }
        /** @param {int32} i
         * @returns {uint32} */
        h(i) { const p = this.b.slice(i, i + 8); return pack(p[0], p[1], p[2], p[3]); }
      }
      """;
    var module = CppEmitter.Legalize(JavaScriptFrontend.Import("k.js", source).Module!, () => PrecomputedImplementations.Module, CppProfile.Cpp20, passes: TargetPassOptions.Default);
    Assert.That(string.Concat(CppEmitter.Emit(module, CppProfile.Cpp20).Select(file => file.Content)), Does.Contain("std::span<const std::uint8_t> p = ").And.Contain("return ply_load_endian<std::uint32_t, true>(p, 0);"));
  }

  [Test]
  public void BytesThatFillAPartOfTheResult_AreOneLoadConverted() => Assert.Multiple(() => {
    Assert.That(Of(Little(2, IrType.I32), From(R(_a), R(_n), 2)), Is.EqualTo("i32(little.u16 a[n])"));
    Assert.That(Of(Big(4, IrType.U64), From(R(_a), R(_n))), Is.EqualTo("u64(big.u32 a[n])"));
    Assert.That(Of(Big(4, IrType.I32), From(R(_a), R(_n))), Is.EqualTo("big.i32 a[n]"));
    static IrExpr Masked(IrExpr value) => Bin(IrBinaryOp.And, value, C(value.Type, 65535));
    Assert.That(Of(Pack(2, index => index, null, Masked), From(R(_a), R(_n), 2)), Is.EqualTo("u32(little.u16 a[n])"));
    Assert.That(Of(Pack(2, index => index, null, value => As(IrType.U32, value)), From(R(_a), R(_n), 2)), Is.EqualTo("u32(little.u16 a[n])"));
    Stays(Pack(2, index => 2 * index), From(R(_a), R(_n), 2), "bytes 16 bits apart");
    Stays(Pack(2, index => index, null, value => Bin(IrBinaryOp.Add, value, C(value.Type, 1))), From(R(_a), R(_n), 2), "one more");
    Stays(Pack(2, index => index, null, value => Bin(IrBinaryOp.Add, value, C(value.Type, 1L << 20))), From(R(_a), R(_n), 2), "a bit above them");
    Stays(Pack(2, index => index, null, value => Bin(IrBinaryOp.Multiply, value, C(value.Type, 2))), From(R(_a), R(_n), 2), "a product");
    Stays(Pack(2, index => index, IrType.I32, value => Bin(IrBinaryOp.Or, value, I(-65536))), From(R(_a), R(_n), 2), "a number below zero");
  });

  [Test]
  public void OnlyOneExpressionOfNumbers_IsAWord() => Assert.Multiple(() => {
    var pack = Little();
    Stays(pack with { Body = Block([new IrIf(new IrConst(IrType.Bool, 0), Block(new IrReturn(U(0))), null), .. pack.Body.Statements]) }, From(R(_a), R(_n)), "two statements");
    Stays(Pack(3, index => index), From(R(_a), R(_n), 3), "three bytes");
    Stays(Pack(4, index => index, null, value => Bin(IrBinaryOp.Xor, value, U(1))), From(R(_a), R(_n)), "a constant");
  });

  /// <summary>An index of 64 bits throws an exception of its own where it is no index: the lowest byte has to be asked for first.</summary>
  [Test]
  public void AnIndexOf64Bits_IsReadWhereTheFirstByteTrapsFirst() => Assert.Multiple(() => {
    static IrExpr[] Wide(IrConversion contract, params int[] offsets) => [.. offsets.Select(offset => Byte(R(_a), As(IrType.I32, offset == 0 ? R(_w) : Plus(R(_w), offset), contract)))];
    Assert.That(Of(Little(), Wide(IrConversion.Trap, 0, 1, 2, 3)), Is.EqualTo("little.u32 a[i32(w)]"));
    Stays(Little(), Wide(IrConversion.Trap, 3, 2, 1, 0), "the last byte first");
    Stays(Little(), [.. Wide(IrConversion.Trap, 0, 1), .. Wide(IrConversion.Wrap, 2, 3)], "a part of them cut");
    Assert.That(Of(Little(), Wide(IrConversion.Wrap, 0, 1, 2, 3)), Is.EqualTo("little.u32 a[i32(w)]"));
    IrExpr Narrow(int offset) => As(IrType.I32, Plus(As(IrType.I64, R(_n)), offset), IrConversion.Trap);
    Assert.That(Of(Little(), [.. new[] { 0, 1, 2, 3 }.Select(offset => Byte(R(_a), Narrow(offset)))]), Is.EqualTo("little.u32 a[i32(i64(n))]"));
  });

  [Test]
  public void AWordConvertedAgain_IsConvertedOnce() {
    static IrExpr Converted(IrFunction pack, IrType type) {
      var call = new IrCall("pack", pack.ReturnType, [.. From(R(_a), R(_n), pack.Parameters.Count).Select(value => As(pack.Parameters[0].Type, value))]);
      return ((IrReturn)CppWordCalls.Run(new("M", [Function("f", type, [_a, _n], new IrReturn(As(type, call))), pack])).Functions[0].Body.Statements[0]).Value!;
    }

    Assert.Multiple(() => {
      Assert.That(Text(Converted(Little(2, IrType.I32), IrType.I64)), Is.EqualTo("i64(little.u16 a[n])"));
      Assert.That(Text(Converted(Little(2, IrType.I32), IrType.F64)), Is.EqualTo("f64(little.u16 a[n])"));
      Assert.That(Text(Converted(Pack(4, index => index, IrType.U64, value => As(IrType.U64, As(IrType.I32, value))), IrType.I64)), Does.Not.StartWith("i64(little"), "the sign the first conversion makes");
    });
  }

  [Test]
  public void AFunctionSomethingElseCalls_StaysBesideTheLoad() {
    var module = Module(Little(), From(R(_a), R(_n)), new IrExprStmt(new IrCall("pack", IrType.U32, [U(1), U(2), U(3), U(4)])));
    var changed = CppWordCalls.Run(module);
    Assert.Multiple(() => {
      Assert.That(changed.Functions.Select(function => function.Name), Is.EqualTo(new[] { "f", "pack" }));
      Assert.That(Text(((IrReturn)changed.Functions[0].Body.Statements[^1]).Value!), Is.EqualTo("little.u32 a[n]"));
    });
  }

  [Test]
  public void AModuleWithoutAWord_StaysAsItIs() => Assert.Multiple(() => {
    var other = Module(Little(), At(R(_a), 0, 1, 2, 4));
    Assert.That(CppWordCalls.Run(other), Is.SameAs(other));
    IrModule none = new("M", [Function("f", IrType.I32, [_n], new IrReturn(R(_n)))]);
    Assert.That(CppWordCalls.Run(none), Is.SameAs(none));
  });

  /// <summary>The code of a library stays called: the notices of a package name what is in it.</summary>
  [Test]
  public void AFunctionOfALibrary_StaysCalled() {
    var module = Module(Little(), From(R(_a), R(_n)));
    Assert.That(CppWordCalls.Run(module), Is.Not.SameAs(module));
    var library = module with { Implementations = [("pack", "Pack32")] };
    Assert.That(CppWordCalls.Run(library), Is.SameAs(library));
  }

  private const string Words = "static uint Little(uint a, uint b, uint c, uint d) => (d & 255) << 24 | (c & 255) << 16 | (b & 255) << 8 | (a & 255); ";

  private static string Written(string body, OptimizationLevel level = OptimizationLevel.Default, params string[] disabled) {
    var passes = TargetPassOptions.Default with { Level = level, Disabled = new HashSet<string>(disabled) };
    var module = CppEmitter.Legalize(ImportCSharp($"using System; using System.Collections.Generic; public static class M {{ {Words}{body} }}"), () => PrecomputedImplementations.Module, CppProfile.Cpp20, passes: passes);
    return string.Concat(CppEmitter.Emit(module, CppProfile.Cpp20).Select(file => file.Content)).ReplaceLineEndings("\n");
  }

  [Test]
  public void O0140_SwitchesItOff() => Assert.Multiple(() => {
    const string body = "public static uint F(byte[] a, int n) => Little(a[n], a[n + 1], a[n + 2], a[n + 3]);";
    Assert.That(Written(body), Does.Contain("return ply_load_endian<std::uint32_t, true>(a, n);").And.Not.Contain("little("));
    Assert.That(Written(body, OptimizationLevel.Default, "O0140"), Does.Contain("return little(").And.Not.Contain("ply_load_endian"));
    Assert.That(Written(body, OptimizationLevel.None), Does.Contain("return little(").And.Not.Contain("ply_load_endian"));
  });

  /// <summary>A byte outside of a list or a view is one of two exceptions, a word outside of it the other: a module that tells them apart keeps the bytes.</summary>
  [Test]
  public void AModuleThatTellsTheExceptionsApart_KeepsTheBytesOfAListAndAView() => Assert.Multiple(() => {
    static string Asked(string type, string exception) => Written($"static uint R({type} a, int n) => Little(a[n], a[n + 1], a[n + 2], a[n + 3]); public static uint F(int n) {{ var b = new {(type == "List<byte>" ? type : "byte[]")} {{ 1, 2, 3, 4 }}; try {{ return R(b, n); }} catch ({exception}) {{ return 0; }} }}");
    foreach (var exception in new[] { "IndexOutOfRangeException", "ArgumentOutOfRangeException" }) {
      // The array is a table, and its parameter no view of it.
      Assert.That(Asked("byte[]", exception), Does.Contain("ply_load_endian<std::uint32_t, true>(a, n)").And.Not.Contain("ply_load_view"));
      Assert.That(Asked("List<byte>", exception), Does.Contain("little(").And.Not.Contain("ply_load"));
      Assert.That(Asked("ReadOnlySpan<byte>", exception), Does.Contain("little(").And.Not.Contain("ply_load"));
    }

    foreach (var type in new[] { "List<byte>", "ReadOnlySpan<byte>" })
      Assert.That(Asked(type, "Exception"), Does.Contain("ply_load_endian<std::uint32_t, true>(a, n)"));
    Assert.That(Asked("byte[]", "Exception"), Does.Contain("ply_load_endian<std::uint32_t, true>(a, n)").And.Contain("constexpr std::array<std::uint8_t, 4> b"));
  });

  /// <summary>The IR reads the elements of a constant table and has no value for the whole of it.</summary>
  [Test]
  public void BytesOfAConstantTable_StayArguments()
    => Assert.That(Written("static readonly byte[] T = { 1, 2, 3, 4, 5 }; public static uint F(int n) => Little(T[n], T[n + 1], T[n + 2], T[n + 3]);"), Does.Contain("return little(").And.Not.Contain("ply_load_endian"));

  /// <summary>What the check of a word tells of its bytes, and of no other.</summary>
  [Test]
  public void TheBytesOfAWord_NeedNoCheckOfTheirOwn() => Assert.Multiple(() => {
    static string Then(string index, string from = "n", string type = "byte[]") => Written($"public static uint F({type} a, int n) {{ var w = Little(a[{from}], a[{from} + 1], a[{from} + 2], a[{from} + 3]); return w + a[{index}]; }}");
    static string Sum(int by) => $"static_cast<std::int32_t>(static_cast<std::uint32_t>(n) + {by}u)";
    Assert.That(Then("n"), Does.Contain("(a[n])").And.Not.Contain("ply_at("));
    Assert.That(Then("n + 3"), Does.Contain($"a[{Sum(3)}]").And.Not.Contain("ply_at("));
    Assert.That(Then("n + 4"), Does.Contain($"ply_at(a, {Sum(4)})"), "the byte behind it");
    Assert.That(Then("n - 1"), Does.Contain("ply_at(a, "), "the byte in front of it");
    Assert.That(Then("n + 5", "(n + 2)"), Does.Contain($"a[{Sum(5)}]").And.Not.Contain("ply_at("));
    Assert.That(Then("n + 1", "(n + 2)"), Does.Contain($"ply_at(a, {Sum(1)})"));
    Assert.That(Then("7", "4"), Does.Contain("(a[7])").And.Not.Contain("ply_at("));
    Assert.That(Then("0", "4"), Does.Contain("(a[0])").And.Not.Contain("ply_at("), "a smaller constant");
    Assert.That(Then("8", "4"), Does.Contain("ply_at(a, 8)"));
    Assert.That(Then("n + 3", "n", "List<byte>"), Does.Contain($"a[{Sum(3)}]").And.Not.Contain("ply_at("));
    Assert.That(Written("static byte[] G() => new byte[8]; public static uint F(int n) => System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(G()) + G()[n];"), Does.Contain("ply_at(g(), n)"), "bytes without a name");
  });

  /// <summary>An index of 64 bits is not brought to 32 before the check, which tests it as it is.</summary>
  [Test]
  public void AnIndexOf64Bits_IsTestedAsItIs() {
    var text = Written("public static uint F(byte[] a, long n) => Little(a[checked((int)n)], a[checked((int)unchecked(n + 1))], a[checked((int)unchecked(n + 2))], a[checked((int)unchecked(n + 3))]);");
    Assert.That(text, Does.Contain("ply_load_endian<std::uint32_t, true>(a, n)").And.Contain("std::int64_t offset").And.Not.Contain("std::int32_t offset"));
  }

  /// <summary>Test design of #4714: every width and order over arrays and lists, up to the last word inside and beyond.</summary>
  private const string Program = """
    using System;
    using System.Collections.Generic;
    public static class Words {
      static uint L4(uint a, uint b, uint c, uint d) => (d & 255) << 24 | (c & 255) << 16 | (b & 255) << 8 | (a & 255);
      static uint B4(uint a, uint b, uint c, uint d) => (a & 255) << 24 | (b & 255) << 16 | (c & 255) << 8 | (d & 255);
      static int L2(uint a, uint b) => (int)((b & 255) << 8 | (a & 255));
      static int B2(uint a, uint b) => (int)((a & 255) << 8 | (b & 255));
      static byte[] Bytes() { var a = new byte[9]; for (var i = 0; i < a.Length; ++i) a[i] = (byte)(i * 37 + 129); return a; }
      static List<byte> Items() { var l = new List<byte>(); foreach (var b in Bytes()) l.Add(b); return l; }
      public static int Array(int n) { var a = Bytes(); try { return (int)(L4(a[n], a[n + 1], a[n + 2], a[n + 3]) ^ B4(a[n + 1], a[n + 2], a[n + 3], a[n + 4])); } catch (Exception) { return -1; } }
      public static int Pairs(int n) { var a = Bytes(); try { return L2(a[n], a[n + 1]) * 3 + B2(a[2 * n], a[2 * n + 1]); } catch (Exception) { return -1; } }
      public static int List(int n) { var a = Items(); try { return (int)L4(a[n], a[n + 1], a[n + 2], a[n + 3]) + B2(a[n], a[n + 1]); } catch (Exception) { return -1; } }
      public static int Below(int n) { var a = Bytes(); try { return (int)B4(a[-n], a[1 - n], a[2 - n], a[3 - n]); } catch (Exception) { return -1; } }
      public static int After(int n) { var a = Bytes(); try { var w = L4(a[n], a[n + 1], a[n + 2], a[n + 3]); a[n + 3] = 1; a[n] ^= 2; return (int)w + a[n + 3] + a[n] * 256; } catch (Exception) { return -1; } }
    }
    """;

  private const string DotNet = """
    Array: 1442862740 -570368356 -1107247428 -1 -1 -1
    Pairs: 161065 208610 -1 -1 -1 -1
    List: -255055833 368145009 -2074128561 -1450927719 -1 -1
    Below: -2119775248 -1 -1 -1 -1 -1
    After: -255055486 368144295 -2074128106 -1450928325 -1 -1
    """;

  [Test, Category("Slow")]
  public void Words_AreThoseOfDotNet([Values] CppStandard standard) => GivesTheValuesOfDotNet(Program, "words", DotNet, [0, 1, 4, 5, 6, 9], standard);

}
