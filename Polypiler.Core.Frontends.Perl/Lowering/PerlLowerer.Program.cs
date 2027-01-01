using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.Perl.Ast;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.Perl.Lowering;

/// <summary>
/// A Perl script (#1900): the statements at the top level of the file that run when perl runs it
/// become, in their order, the module's public function <c>main</c> (<c>main_</c> where a sub of the
/// file is named <c>main</c>), and <c>print</c> and <c>say</c> write to the standard streams through
/// the IR's line write and the host's writes (ADR 0010).
/// </summary>
internal sealed partial class PerlLowerer {

  /// <summary>
  /// The program's statements, without those that compile to no code or that the frontend reads as
  /// declarations; <see langword="null"/> where none of them does anything at run time, so that a module
  /// of subs and declarations has no <c>main</c>.
  /// </summary>
  private List<PerlStatement>? ProgramBody() {
    var body = this.TopLevel().Where(statement => !IsOpless(statement) && !this.IsDirective(statement)).ToList();
    return body.Any(statement => statement is not PerlExpressionStatement { Modifier: null, Expression: PerlDeclaration }) ? body : null;
  }

  /// <summary>The name of the program's function: <c>main</c>, or <c>main_</c> where a sub of the file has that name.</summary>
  private string ProgramName()
    => this._subs.Values.Any(entry => this.IrFunctionName(entry.Package, entry.Name) == "main") ? "main_" : "main";

  /// <summary>The program's function: its statements lowered in order as a sub's are, with no <c>@_</c> and no result.</summary>
  private IrFunction LowerProgram(List<PerlStatement> body) {
    var name = this.ProgramName();
    this.ResetSubState("main", name, null, IrType.Void);
    var statements = new List<IrStmt>();
    this.LowerStatements(body, statements, null, PerlWant.Void, allowImplicitReturn: false);
    statements.Add(new IrReturn(null));
    return new IrFunction(name, true, IrType.Void, [], [.. this._locals], new(statements));
  }

  /// <summary>
  /// <c>print LIST</c> or <c>say LIST</c> as a statement: the items' text, each item as <c>.</c> converts
  /// it and an array's elements one after another, with no separator (<c>$,</c> and <c>$\</c> unset) and
  /// <c>\n</c> after it for <c>say</c>; no item writes <c>$_</c>. To standard output a text whose last item
  /// is a literal that ends a line is the IR's line write, which every target has; any other text is the
  /// host's write. <c>printf FORMAT, LIST</c> writes <c>sprintf</c>'s text the same way (#1904). As the
  /// last statement of a sub that returns a value, it returns 1, as perl's does.
  /// </summary>
  private void LowerPrint(PerlCall call, List<IrStmt> statements, bool implicitReturn) {
    var error = call.Handle switch {
      null or PerlString { Bareword: true, Value: "STDOUT" } => false,
      PerlString { Bareword: true, Value: "STDERR" } => true,
      _ => throw this.Fail(PerlFrontend.ScalarUnsupported, $"{call.Name} to a file handle")
    };
    IrExpr text;
    var line = call.Name == "say";
    if (call.Name == "printf") {
      var pieces = this.Formatted(call.Name, Items(call.Arguments ?? []));
      if (!error && pieces is [.., IrStrConst { Value: [.., '\n'] last }]) {
        pieces[^1] = new IrStrConst(last[..^1]);
        line = true;
      }
      text = Joined(pieces);
    } else {
      var items = Items(call.Arguments is { Count: > 0 } arguments ? arguments : [new PerlVariable('$', "_", null) { Line = call.Line }]);
      if (!error && !line && WithoutLineEnd(items[^1]) is { } shortened) {
        items[^1] = shortened;
        line = true;
      }
      text = this.Text(items);
    }

    if (error)
      statements.Add(new IrExprStmt(IrHost.Of(IrHostOp.WriteError, line ? Concat(text, new IrStrConst("\n")) : text)));
    else if (line)
      statements.Add(new IrWriteLine(text));
    else
      statements.Add(new IrExprStmt(IrHost.Of(IrHostOp.WriteOutput, text)));

    if (implicitReturn && this._currentReturnType != IrType.Void)
      statements.Add(new IrReturn(this.Returned(new IrConst(IrType.I32, 1))));
  }

  /// <summary>A literal, or an interpolation whose literal end, ends with <c>\n</c>: the same without it; <see langword="null"/> otherwise.</summary>
  private static PerlExpr? WithoutLineEnd(PerlExpr item) => item switch {
    PerlString { Bareword: false, Value: [.., '\n'] text } literal => literal with { Value = text[..^1] },
    PerlInterpolation { Parts: [.., PerlString { Value: [.., '\n'] } last] } interpolation
      => interpolation with { Parts = [.. interpolation.Parts.Take(interpolation.Parts.Count - 1), WithoutLineEnd(last)!] },
    _ => null
  };

}
