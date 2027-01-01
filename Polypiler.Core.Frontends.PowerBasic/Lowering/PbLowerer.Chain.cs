using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.PowerBasic.Parsing;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.PowerBasic.Lowering;

/// <summary>
/// <c>CHAIN</c> and <c>COMMON</c>. PowerBASIC's <c>CHAIN "PROG.EXE"</c> ends the program and runs the other
/// one, which finds the <c>COMMON</c> variables as the first left them and everything else as a program
/// that starts does; PB-Compiler hands the <c>COMMON</c> block over in declaration order through a file
/// (Hawkynt/PB-Compiler@8e2e306416a9cc53b55e049126cdb5bb4563e66e, docs/IR.md and
/// Runtime/Portable/PortableRuntime.Process.cs; LGPL-3.0-or-later). The translated program holds the
/// <c>COMMON</c> variables in globals and runs <c>Main</c> again for a <c>CHAIN</c> to itself - the target
/// that names the running program, without directories and extensions - after every other global is
/// back at its first value. A target that names another program is error 53, as for a file that is not there.
/// </summary>
internal sealed partial class PbLowerer {

  /// <summary>Whether the program has a <c>CHAIN</c>, whose <c>Main</c> runs the program's passes.</summary>
  private bool _chains;

  /// <summary>The variables <c>COMMON</c> declares, which a <c>CHAIN</c> keeps.</summary>
  private readonly List<PbVariable> _common = [];

  private static bool Chains(IReadOnlyList<PbStatement> statements)
    => Walk(statements).OfType<PbCallStatement>().Any(call => call.Name.Equals("CHAIN", StringComparison.OrdinalIgnoreCase));

  /// <summary><c>CHAIN target$</c>: error 53 for another program, else the files closed and <c>Main</c> left for its next pass.</summary>
  private void Chain(PbCallStatement call, List<IrStmt> into) {
    if (!this._scope.IsMain)
      throw this.Unsupported(call.At, "CHAIN in a SUB or FUNCTION");
    if (call.Arguments.Count != 1)
      throw this.Unresolved(call.At, "CHAIN takes the program to run");
    var target = this.Text(call.Arguments[0]);
    into.AddRange(this.TakePending());
    into.Add(new IrExprStmt(this.CallHelper("PlyChain", target).Expr));
    into.AddRange(this.CloseAll());
    into.Add(new IrReturn(null));
  }

  /// <summary>
  /// The <c>Main</c> of a program with a <c>CHAIN</c>: a pass of the program, and another one for each
  /// <c>CHAIN</c> to itself, with every global but the <c>COMMON</c> variables and the print column back at
  /// its first value.
  /// </summary>
  private IrFunction Passes(string name, string pass) {
    var chained = this.HelperGlobal("PLYGCHAIN", "%");
    var kept = new HashSet<IrGlobal>(this.CommonGlobals());
    if (this._column is { } column)
      kept.Add(column.Global!);
    var run = new IrExprStmt(new IrCall(pass, IrType.Void, []));
    var again = new List<IrStmt>();
    foreach (var global in this._globals) {
      if (kept.Contains(global) || global.Initializer is not { } initial)
        continue;
      // an array global keeps its array: the numbers in it go back to zero, the strings of the files' tables stay
      if (global.Type.Kind != IrTypeKind.Array)
        again.Add(new IrGlobalAssign(global, initial));
      else if (!global.Type.Element!.IsString)
        again.Add(new IrExprStmt(Intrinsic(IrIntrinsicOp.ArrayFill, IrType.Void, new IrGlobalRef(global), Zero(global.Type.Element))));
    }

    // the strings with a handle start empty again, but a COMMON one
    var common = this._common.Select(variable => this.MainKey(variable.Name, variable.Suffix, variable.Type, variable.At)).ToHashSet(StringComparer.Ordinal);
    foreach (var (key, handle) in this._mainHandles)
      if (!common.Contains(key))
        again.Add(this.HandledString(handle).Store(new IrStrConst("")));
    again.Add(run);
    var body = new IrBlock([run, new IrWhile(new IrBinary(IrBinaryOp.NotEqual, Widen(new PbValue(chained.Load(), PbType.Integer), IrType.I32), Int32(0)), new IrBlock(again))]);
    return new IrFunction(name, true, IrType.Void, [], [], body);
  }

  /// <summary>The globals of the <c>COMMON</c> variables: of a scalar, of the fields of a record, of the elements and bounds of an array.</summary>
  private IEnumerable<IrGlobal> CommonGlobals() {
    static IEnumerable<IrGlobal> Of(PbSlot slot) => slot.Fields is { } fields ? fields.Values.SelectMany(Of) : slot.Memory is null ? [slot.Global!] : [];
    foreach (var variable in this._common) {
      var key = this.MainKey(variable.Name, variable.Suffix, variable.Type, variable.At);
      if (!variable.IsArray) {
        foreach (var global in Of(this._main.Variables[key]))
          yield return global;
        continue;
      }

      // COMMON declares the array, which a DIM after it gives its bounds
      var array = this._main.Arrays[key];
      var bounds = array.Variables!.SelectMany(pair => new[] { pair.Lower, pair.Upper });
      foreach (var global in array.Leaves.Select(leaf => leaf.Storage).Concat(bounds).SelectMany(Of))
        yield return global;
    }
  }

}
