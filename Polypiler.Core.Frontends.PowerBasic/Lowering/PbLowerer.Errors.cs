using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.PowerBasic.Parsing;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.PowerBasic.Lowering;

/// <summary>
/// The errors: <c>ON ERROR</c>, <c>RESUME</c>, <c>ERROR</c>, <c>ERRCLEAR</c>, <c>ERR</c> and <c>ERL</c>. In a
/// program that handles errors, an error of the runtime sets <c>ERR</c> and throws; a body with
/// <c>ON ERROR</c> or <c>RESUME</c> is a state machine whose every statement starts a section and records
/// it, and the section after it, before it runs, and its loop catches what a statement throws: without a
/// handler armed it throws it on, with one it remembers where the error happened and goes on at the
/// handler, or at the statement after it for <c>ON ERROR RESUME NEXT</c>. The main program of such a
/// program catches what is left: the error is written and the program ends, as one that handles none
/// ends. An error of the IR - a division by zero, an index outside an array, an overflow - is
/// PowerBASIC's error 11, 9 and 6. The behaviour is that of PB-Compiler
/// (Hawkynt/PB-Compiler@8e2e306416a9cc53b55e049126cdb5bb4563e66e, Ir/IrLowering.cs: LowerOnError,
/// LowerResume, LowerErrClear, LowerLabel; LGPL-3.0-or-later): arming a handler and disarming it clear
/// <c>ERR</c>, <c>RESUME</c> clears it, <c>ON ERROR RESUME NEXT</c> leaves it set, a handler stays armed
/// while it runs, and a numeric label sets <c>ERL</c> as it is passed.
/// </summary>
internal sealed partial class PbLowerer {

  /// <summary>Whether the program handles errors: it has an <c>ON ERROR</c>.</summary>
  private bool _traps;

  /// <summary>The variables of the state machine of a body that handles errors.</summary>
  private sealed record PbTrapState(IrLocal Handler, IrLocal At, IrLocal Next, IrLocal FaultAt, IrLocal FaultNext, IrLocal Far);

  /// <summary>The <c>ERR</c> an <c>EXIT FAR</c> throws with, which no error of PowerBASIC has.</summary>
  private static IrConst FarCode => new(IrType.I16, -32768);

  /// <summary>The trap state of the body being lowered, <see langword="null"/> for one without <c>ON ERROR</c> or <c>RESUME</c>.</summary>
  private PbTrapState? _trap;

  /// <summary><c>ERR</c>: the number of the last error, 0 for none.</summary>
  private PbSlot ErrorCode => this._errorCode ??= this.NewGlobal("PlyErr", PbType.Integer, new IrConst(IrType.I16, 0));

  private PbSlot? _errorCode;

  /// <summary><c>ERL</c>: the last numeric label passed.</summary>
  private PbSlot ErrorLine => this._errorLine ??= this.NewGlobal("PlyErl", PbType.Long, Int32(0));

  private PbSlot? _errorLine;

  /// <summary>Whether a statement is one of error handling, which needs a state machine.</summary>
  private static bool IsTrapStatement(PbStatement statement) => statement is PbOnError or PbResume or PbExitFar { Label: not null };

  /// <summary>Whether a program handles errors.</summary>
  private static bool HandlesErrors(IReadOnlyList<PbStatement> statements)
    => statements.SelectMany(statement => statement is PbProcedure procedure ? Walk(procedure.Body) : Walk([statement])).Any(statement => statement is PbOnError);

  /// <summary>The trap state of a body that needs one, made with its locals.</summary>
  private PbTrapState? TrapState(IReadOnlyList<PbStatement> statements) {
    if (!Walk(statements).Any(IsTrapStatement))
      return null;
    IrLocal Local(string name) => this._scope.NewLocal(name, IrType.I32, Int32(0));
    return new(Local("PlyHandler"), Local("PlyAt"), Local("PlyNext"), Local("PlyFaultAt"), Local("PlyFaultNext"), Local("PlyFar"));
  }

  /// <summary>The loop of a state machine that handles errors: the switch in a try whose catch goes on at the handler.</summary>
  private IrStmt TrapLoop(PbTrapState trap, IrLocal state, IrStmt sections) {
    // EXIT FAR goes on where this body's EXIT FAR AT set, else it passes every handler by
    List<IrStmt> Handle() => [
      new IrIf(new IrBinary(IrBinaryOp.Equal, new IrConvert(IrType.I32, this.ErrorCode.Load()), Int32(FarCode.Value)), new IrBlock([
        new IrIf(new IrBinary(IrBinaryOp.Equal, new IrLocalRef(trap.Far), Int32(0)), new IrBlock([new IrRethrow()]), null),
        this.ErrorCode.Store(new IrConst(IrType.I16, 0)),
        new IrAssign(state, new IrLocalRef(trap.Far))
      ]), new IrBlock([
        new IrIf(new IrBinary(IrBinaryOp.Equal, new IrLocalRef(trap.Handler), Int32(0)), new IrBlock([new IrRethrow()]), null),
        new IrAssign(trap.FaultAt, new IrLocalRef(trap.At)),
        new IrAssign(trap.FaultNext, new IrLocalRef(trap.Next)),
        new IrAssign(state, new IrConditional(new IrBinary(IrBinaryOp.Equal, new IrLocalRef(trap.Handler), Int32(-1)), new IrLocalRef(trap.Next), new IrLocalRef(trap.Handler)))
      ]))
    ];
    return new IrWhile(Truth(true), new IrBlock([new IrTry(new IrBlock([sections]), this.ErrorClauses(Handle), null)]));
  }

  /// <summary>The catch clauses that set <c>ERR</c> for what was thrown - an error of the IR is one of PowerBASIC - and then run the statements given.</summary>
  private List<IrCatch> ErrorClauses(Func<List<IrStmt>> then) {
    IrCatch Clause(IrClassType type, int? code)
      => new(type, null, null, new IrBlock([.. code is { } number ? [this.ErrorCode.Store(new IrConst(IrType.I16, number))] : (IrStmt[])[], .. then()]));
    return [
      Clause(IrExceptionClass.DivideByZeroException, 11),
      Clause(IrExceptionClass.IndexOutOfRangeException, 9),
      Clause(IrExceptionClass.OverflowException, 6),
      Clause(IrExceptionClass.Exception, null)
    ];
  }

  /// <summary>The main program of a program that handles errors, in a try: an error no handler took is written, and the program ends.</summary>
  private List<IrStmt> Unhandled(List<IrStmt> body)
    => this._traps ? [new IrTry(new IrBlock(body), this.ErrorClauses(() => [new IrExprStmt(this.CallHelper("PlyFatal", new PbValue(this.ErrorCode.Load(), PbType.Integer)).Expr)]), null)] : body;

  /// <summary>A statement of a body that handles errors: it starts a section, which it records with the section after it, unless it is no code.</summary>
  private bool TrapStatement(PbStatement statement) {
    if (this._trap is not { } trap || statement is PbLabel or PbData or PbMeta or PbOptionBase or PbProcedure or PbTypeDeclaration or PbDeclare or PbDefType or PbEquate or PbTypeAlias or PbEnum)
      return false;
    var machine = this._machine!;
    // a section placed and still empty - a label's, or the one after the statement before - is where this one starts
    var start = machine.Current is { Count: 0 } && machine.CurrentId != 0 ? machine.CurrentId : machine.NewId();
    if (start != machine.CurrentId)
      machine.Place(start);
    var after = machine.NewId();
    machine.Here.Add(new IrAssign(trap.At, Int32(start)));
    machine.Here.Add(new IrAssign(trap.Next, Int32(after)));
    this.FlatStatement(statement);
    machine.Place(after);
    return true;
  }

  /// <summary>A statement of error handling in a state machine.</summary>
  private void FlatTrap(PbStatement statement) {
    var machine = this._machine!;
    var trap = this._trap!;
    switch (statement) {
      case PbOnError onError:
        machine.Here.Add(new IrAssign(trap.Handler, Int32(onError.ResumeNext ? -1 : onError.Label is { } label ? this.LabelId(label, onError.At) : 0)));
        machine.Here.Add(this.ErrorCode.Store(new IrConst(IrType.I16, 0)));
        break;
      case PbExitFar far:
        machine.Here.Add(new IrAssign(trap.Far, Int32(this.LabelId(far.Label!, far.At))));
        break;
      default: {
        var resume = (PbResume)statement;
        var here = machine.Here;
        if (resume.Kind == PbResumeKind.Label) {
          here.Add(this.ErrorCode.Store(new IrConst(IrType.I16, 0)));
          here.Add(new IrAssign(trap.FaultAt, Int32(0)));
          machine.Jump(this.LabelId(resume.Label!, resume.At));
          break;
        }

        // RESUME outside a handler is error 20
        here.Add(new IrIf(new IrBinary(IrBinaryOp.Equal, new IrLocalRef(trap.FaultAt), Int32(0)),
          new IrBlock([new IrExprStmt(this.CallHelper("PlyError", new PbValue(Int32(20), PbType.Long)).Expr)]), null));
        here.Add(this.ErrorCode.Store(new IrConst(IrType.I16, 0)));
        here.Add(new IrAssign(machine.State, new IrLocalRef(resume.Kind == PbResumeKind.Next ? trap.FaultNext : trap.FaultAt)));
        machine.End([new IrAssign(trap.FaultAt, Int32(0)), new IrContinue()]);
        break;
      }
    }
  }

  /// <summary><c>ERROR n</c>, <c>ERRCLEAR</c> and <c>EXIT FAR</c>, which need no state machine.</summary>
  private void ErrorStatement(PbStatement statement, List<IrStmt> into) {
    if (statement is PbExitFar) {
      into.Add(this.ErrorCode.Store(FarCode));
      into.Add(new IrThrow(new IrNew(IrExceptionClass.Reference, IrExceptionClass.Constructor(IrExceptionClass.Exception, 0), [])));
      return;
    }

    if (statement is PbRaise raise) {
      var code = this.Converted(this.Expression(raise.Code), PbType.Long, raise.At);
      into.AddRange(this.TakePending());
      into.Add(new IrExprStmt(this.CallHelper("PlyError", new PbValue(code, PbType.Long)).Expr));
      return;
    }

    into.Add(this.ErrorCode.Store(new IrConst(IrType.I16, 0)));
  }

  /// <summary>The functions of the errors: <c>ERR</c>, <c>ERL</c> and <c>ERRCLEAR</c>, or <see langword="null"/>.</summary>
  private PbValue? ErrorFunction(string name, IReadOnlyList<PbExpr> arguments, PbAt at) {
    if (!_errorFunctions.Contains(name))
      return null;
    if (arguments.Count != 0)
      throw this.Unresolved(at, $"{name} takes no arguments");
    return name switch {
      "ERR" => new(this.ErrorCode.Load(), PbType.Integer),
      "ERL" => new(this.ErrorLine.Load(), PbType.Long),
      _ => this.CallHelper("PlyErrClear")
    };
  }

  private static readonly HashSet<string> _errorFunctions = new(StringComparer.OrdinalIgnoreCase) { "ERR", "ERL", "ERRCLEAR" };

  /// <summary><c>PLYRAISE n</c> of the helpers: in a program that handles errors, <c>ERR</c> set and an exception thrown; in another, nothing.</summary>
  private void Raise(PbCallStatement call, List<IrStmt> into) {
    if (!this._traps)
      return;
    var code = this.Converted(this.Expression(call.Arguments[0]), PbType.Integer, call.At);
    into.Add(this.ErrorCode.Store(code));
    into.Add(new IrThrow(new IrNew(IrExceptionClass.Reference, IrExceptionClass.Constructor(IrExceptionClass.Exception, 0), [])));
  }

  /// <summary>The statements a numeric label sets <c>ERL</c> with, in a program that handles errors.</summary>
  private IEnumerable<IrStmt> LineLabel(string name)
    => this._traps && name.All(char.IsAsciiDigit) && int.TryParse(name, out var line) ? [this.ErrorLine.Store(Int32(line))] : [];

}
