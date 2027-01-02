using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Perl;

public static partial class PerlEmitter {

  private sealed partial class Writer {

    private PerlNulls? _nullFacts;

    /// <summary>Which arrays and strings of the module may be null.</summary>
    private PerlNulls _nulls => this._nullFacts ??= new(this._module);

    /// <summary>A value that has to be there: itself, and where it may be null the trap of a null reference in its place (#4339).</summary>
    private string NotNull(IrExpr value, string text, string what) {
      if (!this._nulls.MayBeNull(this._currentFunction, value))
        return text;

      var trap = $"die \"NullReference: null {what}\\n\"";
      return this._profile.HasDefinedOr ? $"({text} // {trap})" : $"(do {{ my $_n = {text}; defined($_n) ? $_n : {trap} }})";
    }

    /// <summary>
    /// Whether two strings are equal: <c>eq</c>, which takes <c>undef</c> for the empty text, and a test of <c>defined</c> beside it
    /// where one of them may be null (#4391).
    /// </summary>
    private string EmitStringEquals(IrExpr first, IrExpr second, string left, string right) {
      var leftNull = this._nulls.IsComparedAsNull(this._currentFunction, first);
      var rightNull = this._nulls.IsComparedAsNull(this._currentFunction, second);
      if (!leftNull && !rightNull)
        return $"(({left} eq {right}) ? 1 : 0)";

      // A variable and a constant are read twice as cheaply as once, and in any order.
      if (leftNull != rightNull && IsNamed(first) && IsNamed(second))
        return $"(defined({(leftNull ? left : right)}) && {left} eq {right} ? 1 : 0)";

      var equal = (leftNull, rightNull) switch {
        (true, true) => "defined($_l) ? defined($_r) && $_l eq $_r : !defined($_r)",
        (true, _) => "defined($_l) && $_l eq $_r",
        _ => "defined($_r) && $_l eq $_r"
      };
      return $"do {{ my ($_l, $_r) = ({left}, {right}); ({equal}) ? 1 : 0 }}";
    }

    private static bool IsNamed(IrExpr value) => value is IrLocalRef or IrStrConst;

  }

}
