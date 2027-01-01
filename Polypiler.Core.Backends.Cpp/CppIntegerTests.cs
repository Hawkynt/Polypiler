using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

/// <summary>
/// The tests for a fraction O0030 left of integers (#4487). Its copy of a function that throws where a number has one,
/// <c>PlyJsInteger$integral(n)</c>, takes and gives an integer below 2^53, which has none: the call is its argument, and a float
/// made of it on the way to an integer is no float.
/// </summary>
internal sealed class CppIntegerTests : CppMapper {

  private readonly HashSet<string> _tests;

  private CppIntegerTests(HashSet<string> tests) => this._tests = tests;

  /// <summary>Writes the calls of such copies as their arguments.</summary>
  /// <param name="module">The module.</param>
  /// <returns>The module without the copies, or itself where it has none.</returns>
  public static IrModule Run(IrModule module) {
    ArgumentNullException.ThrowIfNull(module);
    var tests = module.Functions.Where(IsTestOfInteger).Select(function => function.Name).ToHashSet(StringComparer.Ordinal);
    if (tests.Count == 0)
      return module;

    var mapper = new CppIntegerTests(tests);
    return CppOperatorCalls.WithoutEmptied(module, module with { Functions = [.. module.Functions.Select(function => IrTree.Nodes(function.Body).Any(mapper.IsTest) ? function with { Body = mapper.Block(function.Body) } : function)] });
  }

  private bool IsTest(IrExpr expression) => expression is IrCall { Arguments: [_] } call && this._tests.Contains(call.Function);

  protected override IrExpr Value(IrExpr expression) => expression switch {
    // The number is below 2^53: the float in between is exact.
    IrConvert { Type: { IsInteger: true } or { IsBigInt: true }, Operand: IrConvert { Type.Kind: IrTypeKind.F64, Operand: IrCall call } } conversion when this.IsTest(call) => Of(conversion, this.Value(call.Arguments[0])),
    IrCall { Arguments: [var tested] } when this.IsTest(expression) => this.Value(tested),
    _ => this.Inside(expression)
  };

  /// <summary>A number converted without the float in between; one that saturates has no such conversion of integers.</summary>
  private static IrExpr Of(IrConvert conversion, IrExpr number)
    => conversion.Type == number.Type ? number
      : conversion.Type.IsBigInt ? new IrConvert(conversion.Type, number)
      : conversion.Contract == IrConversion.Saturate ? conversion with { Operand = new IrConvert(IrType.F64, number) }
      : new IrConvert(conversion.Type, number, conversion.Contract);

  /// <summary>Whether a function gives back an integer behind the test whether the float it makes has a fraction.</summary>
  private static bool IsTestOfInteger(IrFunction function) => function is {
    Parameters: [{ Type.IsInteger: true } number],
    Body.Statements: [IrIf {
      Condition: IrBinary {
        Op: IrBinaryOp.NotEqual,
        Left: IrIntrinsic { Op: IrIntrinsicOp.Truncate, Arguments: [IrConvert { Operand: IrLocalRef { Local: var cut } }] },
        Right: IrConvert { Operand: IrLocalRef { Local: var whole } }
      },
      Then.Statements: [IrThrow],
      Else: null
    }, IrReturn { Value: IrLocalRef { Local: var given } }]
  } && cut == number && whole == number && given == number;

}
