using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Backends.Go.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Go;

public static partial class GoEmitter {

  // Type tests and casts to a derived class (#2914). A pointer to an embedded struct does not say of
  // which object it is a part; the root of the hierarchy gives that object (DynamicObject), and a type
  // switch on it names its class.
  private sealed partial class Writer {

    /// <summary>The text of the panic of the IR's <c>InvalidCast</c> trap.</summary>
    private const string InvalidCast = "invalid cast";

    /// <summary>Type tests and casts between two classes the package has; <see langword="null"/> for any other expression.</summary>
    private GoExpr? Casts(IrExpr expression) {
      var (value, type) = expression switch {
        IrTypeTest test => (test.Value, test.Target),
        IrAsCast converted => (converted.Value, converted.Type),
        IrCast cast => (cast.Value, cast.Type),
        _ => default
      };
      if (value?.Type.ClassType is not { } from || type?.ClassType is not { } to || !(this.IsWritten(from) || IsLibraryException(from)) || !(this.IsWritten(to) || (IsLibraryException(to) && from.DerivesFrom(to))))
        return null;

      if (from.DerivesFrom(to))
        return expression is IrTypeTest ? IsSome(this.Expression(value)) : IsLibraryException(to) ? this.AsError(value) with { Type = expression.Type } : this.Upcast(value, to);

      if (IsLibraryException(from))
        from = IrExceptionClass.Exception;

      var written = this.Expression(value);
      return expression switch {
        IrTypeTest => IsSome(this.Downcast(from, to, written)),
        IrAsCast => this.Downcast(from, to, written),
        _ => this.CheckedDowncast(from, to, written)
      };
    }

    private bool IsWritten(IrClassType type) => IsClass(type) && this._types.ContainsKey(type);

    /// <summary>What a class is called in the name of a helper: every exception of the library is an error.</summary>
    private string CastName(IrClassType type) => IsLibraryException(type) ? "Error" : this._types[type];

    private static GoBinary IsSome(GoExpr reference) => new(reference, "!=", Name("nil")) { Type = IrType.Bool };

    /// <summary>
    /// A reference as one to a derived class, <c>nil</c> where it names no object of it: a function that
    /// switches on the class of the object, with a case for every class with objects that is the target
    /// or derives from it, whose embedded struct is the target.
    /// </summary>
    private GoCall Downcast(IrClassType from, IrClassType to, GoExpr reference) => this.ReferenceHelper($"ply{this.CastName(from)}As{this._types[to]}", from, to, o => {
      var cases = this._classes.Where(type => !type.IsAbstract && type.DerivesFrom(to) && type.DerivesFrom(from)).ToList();
      if (cases.Count == 0)
        return [new GoReturn([Name("nil")])];

      // An error is an interface, which knows the class of its object and has a case for nil in no list.
      var found = Name("d");
      var isError = IsLibraryException(from);
      return [
        .. isError ? Array.Empty<GoStmt>() : [new GoIf(null, new GoBinary(o, "==", Name("nil")), new GoBlock([new GoReturn([Name("nil")])]), null)],
        new GoSwitch(null, new GoTypeAssert(isError ? o : Call(new GoSelector(o, this._dynamicObjects[RootOf(from)])), Name("type")), [
          .. cases.Select(type => new GoCaseClause([new GoStar(Name(this._types[type]))],
            [new GoReturn([ReferenceEquals(type, to) ? found : new GoUnary("&", new GoSelector(found, this._types[to]))])]))
        ]) { Bound = found.Name },
        new GoReturn([Name("nil")])
      ];
    }, reference);

    /// <summary>A reference as one to a derived class, by a function that panics where it names an object of no such class.</summary>
    private GoCall CheckedDowncast(IrClassType from, IrClassType to, GoExpr reference) => this.ReferenceHelper($"ply{this.CastName(from)}To{this._types[to]}", from, to, o => {
      var cast = Name("d");
      return [
        new GoAssign([cast], ":=", [this.Downcast(from, to, o)]),
        new GoIf(null, new GoBinary(new GoBinary(cast, "==", Name("nil")), "&&", new GoBinary(o, "!=", Name("nil"))),
          new GoBlock([new GoExprStmt(Call(Name("panic"), new GoString(InvalidCast)))]), null),
        new GoReturn([cast])
      ];
    }, reference);

  }

}
