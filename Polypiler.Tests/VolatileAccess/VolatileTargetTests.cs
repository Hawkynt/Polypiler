using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Frontends.Cpp;
using Polypiler.Core.IR;

namespace Polypiler.Tests.VolatileAccess;

/// <summary>
/// The volatile accesses of the backends that refused them after #146: Rust through <c>ptr::read_volatile</c> and
/// <c>write_volatile</c> under the unsafe ledger (#2048), the JVM through a <c>VarHandle</c> (#2049), MSIL through
/// <c>ldelema</c> and the <c>volatile.</c> prefix (#2050) and JavaScript through <c>Atomics.load</c> and
/// <c>Atomics.store</c> (#2051). Each access keeps the bounds check of a plain one.
/// </summary>
[TestFixture]
public sealed partial class VolatileTargetTests {

  internal const string Source = """
    int poll(volatile int* status) { int n = 0; while ((*status & 1) == 0) { n++; } return n; }
    void send(volatile unsigned char* reg) { *reg = 4; *reg = 4; }
    int peek(const volatile int* status, int i) { return status[i]; }
    """;

  internal static IrModule Imported() => CppFrontend.Import("regs.cpp", Source).Module!;

  /// <summary>
  /// <c>Peek(a, i)</c> reads element <c>i</c> of a volatile view of the array <c>a</c>, <c>Poke(a, i, x)</c> writes it:
  /// the accesses of every element type, called with arrays every target can pass.
  /// </summary>
  internal static IrModule Accessors(IrType element) {
    var array = IrType.Array(element);
    var view = IrType.Span(element).Volatile();
    IrExpr Viewed(IrLocal a) => new IrIntrinsic(IrIntrinsicOp.ViewOf, IrType.Span(element), [new IrLocalRef(a)]);
    var (a, i, v) = (new IrLocal("a", array), new IrLocal("i", IrType.I32), new IrLocal("v", view));
    var get = new IrFunction("Peek", true, element, [a, i], [v], new IrBlock([new IrDeclare(v, Viewed(a)), new IrReturn(new IrArrayLoad(new IrLocalRef(v), new IrLocalRef(i)))]));
    var (b, j, x, w) = (new IrLocal("a", array), new IrLocal("i", IrType.I32), new IrLocal("x", element), new IrLocal("v", view));
    var set = new IrFunction("Poke", true, IrType.Void, [b, j, x], [w], new IrBlock([new IrDeclare(w, Viewed(b)), new IrStore(new IrLocalRef(w), new IrLocalRef(j), new IrLocalRef(x))]));
    var module = new IrModule("Regs", [get, set]);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    return module;
  }

  private static readonly IrType[] _elements = [IrType.I8, IrType.U8, IrType.I16, IrType.U16, IrType.I32, IrType.U32, IrType.I64, IrType.U64, IrType.F32, IrType.F64];

  private static IEnumerable<TestCaseData> Elements() => _elements.Select(element => new TestCaseData(element).SetArgDisplayNames(element.ToString()));

}
