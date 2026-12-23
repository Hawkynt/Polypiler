using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.Perl.Ast;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.Perl.Lowering;

/// <summary>
/// The statements at the top level of a file (#1908): those that compile to no code or that the frontend
/// reads as declarations, and the rest, which are translated or refused but never dropped.
/// </summary>
internal sealed partial class PerlLowerer {

  /// <summary>The calls at the top level that declare rather than run: Moose's class directives and the field hashes of inside-out classes.</summary>
  private static readonly HashSet<string> _directiveCalls = new(StringComparer.Ordinal) {
    "extends", "with", "requires", "has", "fieldhash", "fieldhashes"
  };

  /// <summary>The package variables the frontend reads as declarations of a package.</summary>
  private static readonly HashSet<string> _declarativeVariables = new(StringComparer.Ordinal) {
    "ISA", "EXPORT", "EXPORT_OK", "EXPORT_TAGS", "VERSION"
  };

  /// <summary>The calls of Test::More a test file makes: its assertions, its plan and its messages.</summary>
  private static readonly HashSet<string> _testMoreCalls = new(StringComparer.Ordinal) {
    "is", "ok", "cmp_ok", "is_deeply", "done_testing", "plan", "diag", "note"
  };

  /// <summary>Whether a top-level statement declares something the frontend reads elsewhere, or does nothing.</summary>
  private bool IsDirective(PerlStatement statement) {
    if (statement is not PerlExpressionStatement { Modifier: null, Expression: var expression })
      return false;
    return expression switch {
      // A sub of the file's own by that name is called, as perl calls it.
      PerlCall { Builtin: false } call => _directiveCalls.Contains(ShortName(call.Name)) && !this.DefinesSub(statement.Package, call.Name),
      PerlMethodCall { Name: "make_immutable", Invocant: PerlMethodCall { Name: "meta" } } => true,
      // A declaration whose value is computed runs, so that what computes it is not lost.
      PerlAssign { Operator: "=", Target: var target, Value: var value } when IsConstantValue(value) => Unparen(target) switch {
        PerlDeclaration { Kind: PerlDeclarator.Our, Variables: [var declared] } => _declarativeVariables.Contains(declared.Name),
        PerlVariable { Sigil: '@' or '$' } variable => _declarativeVariables.Contains(ShortName(variable.Name)),
        _ => false
      },
      _ => this.IsUselessConstant(expression)
    };
  }

  /// <summary>Whether a top-level statement runs code: no declaration the frontend reads, and no <c>my</c> or <c>our</c> without a value.</summary>
  private bool IsTopLevelCode(PerlStatement statement)
    => !IsOpless(statement) && !this.IsDirective(statement) && statement is not PerlExpressionStatement { Modifier: null, Expression: PerlDeclaration };

  /// <summary>A number, a string, words, or a list of them, as the declarations of a package give their values.</summary>
  private static bool IsConstantValue(PerlExpr value) => value switch {
    PerlNumber or PerlString or PerlWords => true,
    PerlList list => list.Items.All(IsConstantValue),
    PerlAnonArray array => array.Items.All(IsConstantValue),
    _ => false
  };

  /// <summary>Whether a sub of the file answers a call of the name in the package.</summary>
  private bool DefinesSub(string package, string name) {
    var split = name.LastIndexOf("::", StringComparison.Ordinal);
    var (owner, shortName) = split < 0 ? (package, name) : (name[..split], name[(split + 2)..]);
    return this._packages.TryGetValue(owner, out var info) && info.Functions.ContainsKey(shortName);
  }

  /// <summary>
  /// Test::More's <c>diag</c> (standard error) and <c>note</c> (standard output): the message, every
  /// line of it after <c># </c>, one <c>\n</c> at its end dropped and one line end written.
  /// </summary>
  private void LowerTestMoreMessage(bool error, IReadOnlyList<PerlExpr> arguments, List<IrStmt> statements) {
    var message = this.TempLocal(IrType.String);
    statements.Add(new IrDeclare(message, this.Text(Items(arguments))));
    IrExpr Read() => new IrLocalRef(message);
    var trimmed = new IrConditional(new IrIntrinsic(IrIntrinsicOp.StrEndsWith, IrType.Bool, [Read(), new IrStrConst("\n")]),
      new IrIntrinsic(IrIntrinsicOp.StrSubstring, IrType.String, [Read(), new IrConst(IrType.I32, 0),
        new IrBinary(IrBinaryOp.Subtract, new IrIntrinsic(IrIntrinsicOp.StrLength, IrType.I32, [Read()]), new IrConst(IrType.I32, 1))]),
      Read());
    var text = Concat(Concat(new IrStrConst("# "), new IrIntrinsic(IrIntrinsicOp.StrReplaceAll, IrType.String, [trimmed, new IrStrConst("\n"), new IrStrConst("\n# ")])), new IrStrConst("\n"));
    statements.Add(new IrExprStmt(IrHost.Of(error ? IrHostOp.WriteError : IrHostOp.WriteOutput, text)));
  }

  /// <summary>The items of a list, with those of a list inside it in their place.</summary>
  private static List<PerlExpr> Items(IEnumerable<PerlExpr> arguments)
    => [.. arguments.SelectMany(argument => argument is PerlList list ? Items(list.Items) : [argument])];

  /// <summary>The text of the items, in their order: each as <c>.</c> converts it, an array's elements one after another.</summary>
  private IrExpr Text(IEnumerable<PerlExpr> items) {
    IrExpr? text = null;
    foreach (var item in items) {
      if (item is PerlString { Value: "" })
        continue;
      var value = this.LiftExpr(item, PerlWant.List);
      var piece = value.Type is { IsArray: true } or { IsList: true } ? this.JoinConverted(new IrStrConst(""), value) : this.ToStringExpr(value);
      text = text is null ? piece : Concat(text, piece);
    }
    return text ?? new IrStrConst("");
  }

  private static IrExpr Concat(IrExpr left, IrExpr right) => new IrIntrinsic(IrIntrinsicOp.StrConcat, IrType.String, [left, right]);

}
