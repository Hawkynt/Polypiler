using System.Collections.Generic;
using Polypiler.Core.Frontends.VisualBasic.Parsing;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.VisualBasic.Lowering;

/// <summary>
/// <c>VBScript.RegExp</c> (#1895): the classes of the frontend's own that a script creating a regular
/// expression carries (<see cref="RegExp"/>): the expression, the collection of matches, a match and
/// its groups. Their members are VBScript; the expression's members find a match through the built-in
/// <c>PlyIrRegexExec(subject, pattern, start)</c>, which only a procedure of that class names and which
/// gives <see cref="IrIntrinsicOp.RegexExec"/>'s start and length of the match and of each group as an
/// array of <c>Long</c>s. <c>For Each</c> over a collection of matches or over the groups of a match
/// walks the array their <c>PlyItems</c> gives; <c>TypeName</c> gives the names of cscript's interfaces.
/// </summary>
internal sealed partial class VbaLowerer {

  /// <summary>
  /// The names of the classes of the regular expression a script creates, which the frontend added to
  /// the module: the expression, the collection of matches, a match and its groups; <see langword="null"/>
  /// where it creates none.
  /// </summary>
  public IReadOnlyList<string>? RegExp { get; init; }

  /// <summary>The classes of the regular expression, once the classes are named.</summary>
  private ClassInfo? _regExp, _matches, _match, _subMatches;

  /// <summary>Whether the procedure being lowered is a member of the expression's class, which alone names <c>PlyIrRegexExec</c>.</summary>
  private bool InRegExp => this._regExp is { } regExp && ReferenceEquals(this._class, regExp);

  /// <summary>The classes of the regular expression, by the names the frontend gave them.</summary>
  private void NameRegExp() {
    if (this.RegExp is not [var regExp, var matches, var match, var subMatches])
      return;
    this._regExp = this._classes[regExp];
    this._matches = this._classes[matches];
    this._match = this._classes[match];
    this._subMatches = this._classes[subMatches];
  }

  /// <summary>
  /// <c>Execute</c> of the expression, which VBScript cannot name in a declaration as it is a statement:
  /// the source declares it as <c>PlyExecute</c>, and a call by either name reaches it.
  /// </summary>
  private void ExecuteOf(VbaClassDeclaration type) {
    if (this._classes[type.Name] is { } info && ReferenceEquals(info, this._regExp))
      info.Members["Execute"] = info.Members["PlyExecute"];
  }

  /// <summary>The name <c>TypeName</c> gives an object of a class of the regular expression; <see langword="null"/> for any other class.</summary>
  private string? RegExpTypeName(ClassInfo info)
    => ReferenceEquals(info, this._regExp) ? "IRegExp2"
      : ReferenceEquals(info, this._matches) ? "IMatchCollection2"
      : ReferenceEquals(info, this._match) ? "IMatch2"
      : ReferenceEquals(info, this._subMatches) ? "ISubMatches"
      : null;

  /// <summary>
  /// <c>PlyIrRegexExec(subject, pattern, start)</c>: the first match of a canonical pattern from a start
  /// on, as a new array of <c>Long</c>s from 0 - empty where nothing matches.
  /// </summary>
  private VbaValue RegexExec(IReadOnlyList<VbaExpr> arguments, int line) {
    IrExpr Ref(IrLocal local) => new IrLocalRef(local);
    var subject = this.Coerce(this.Expression(arguments[0]), VbaType.String, line);
    var pattern = this.Coerce(this.Expression(arguments[1]), VbaType.String, line);
    var start = this.Coerce(this.Expression(arguments[2]), VbaType.Long, line);
    var spans = this.Temporary(IrType.Array(IrType.I32), new IrIntrinsic(IrIntrinsicOp.RegexExec, IrType.Array(IrType.I32), [subject, pattern, start]));
    var result = VbaType.ArrayOf(VbaType.Variant, 0);
    var items = this.Temporary(result.Ir, new IrNewArray(result.Ir, new IrArrayLength(Ref(spans))));
    var index = this.Temporary(IrType.I32, I32(0));
    this._pending.Add(new IrWhile(new IrBinary(IrBinaryOp.Less, Ref(index), new IrArrayLength(Ref(spans))), new IrBlock([
      new IrStore(Ref(items), Ref(index), new IrVariantOf(IrVariantTag.I32, new IrArrayLoad(Ref(spans), Ref(index)))),
      new IrAssign(index, new IrBinary(IrBinaryOp.Add, Ref(index), I32(1)))
    ])));
    return new(Ref(items), result);
  }

}
