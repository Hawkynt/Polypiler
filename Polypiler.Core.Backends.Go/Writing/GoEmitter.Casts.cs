using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Backends.Go.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Go;

public static partial class GoEmitter {

  // Type tests and casts to a derived class (#2914) or to and from an interface (#3628). A pointer to an embedded struct does not say of
  // which object it is a part; the root of the hierarchy gives that object (DynamicObject), and a type
  // switch on it names its class.
  private sealed partial class Writer {

    /// <summary>The text of the panic of the IR's <c>InvalidCast</c> trap.</summary>
    private const string InvalidCast = "invalid cast";

    /// <summary>Type tests and casts between two classes or interfaces the package has; <see langword="null"/> for any other expression.</summary>
    private GoExpr? Casts(IrExpr expression) {
      var (value, type) = expression switch {
        IrTypeTest test => (test.Value, test.Target),
        IrAsCast converted => (converted.Value, converted.Type),
        IrCast cast => (cast.Value, cast.Type),
        _ => default
      };
      if (value?.Type is not { IsObject: true, Declaration: { } from } source || type?.Declaration is not { } to)
        return null;

      var isAny = source.IsAssignableTo(type);
      if (IsRoot(source))
        return IsRoot(type) ? null : this.CastOfAny(expression, value, to);

      if (!(this.IsWritten(from) || IsError(source)) || !(this.IsWritten(to) || (IsError(type) && isAny)))
        return null;

      if (isAny)
        return expression is IrTypeTest ? IsSome(this.Expression(value)) : IsError(type) ? this.AsError(value) with { Type = expression.Type } : this.Upcast(value, to);

      if (IsError(source))
        from = IrExceptionClass.Exception;

      return this.Narrowed(expression, value, from, to);
    }

    /// <summary>A type test or a cast of a reference to an object of any class (#4392), which holds the pointer to its own class; <see langword="null"/> where the package has no such class.</summary>
    private GoExpr? CastOfAny(IrExpr expression, IrExpr value, IrTypeDeclaration to) => this.IsWritten(to) ? this.Narrowed(expression, value, IrVariants.RootObject, to) : null;

    private GoExpr Narrowed(IrExpr expression, IrExpr value, IrTypeDeclaration from, IrTypeDeclaration to) {
      var written = this.Expression(value);
      return expression switch {
        IrTypeTest => IsSome(this.Downcast(from, to, written)),
        IrAsCast => this.Downcast(from, to, written),
        _ => this.CheckedDowncast(from, to, written)
      };
    }

    private bool IsWritten(IrTypeDeclaration type) => (type is IrInterfaceType || IsClass(type)) && this._types.ContainsKey(type);

    /// <summary>What a type is called in the name of a helper: every exception of the library is an error.</summary>
    private string CastName(IrTypeDeclaration type) => IsRoot(ReferenceTo(type)) ? "Any" : IsError(ReferenceTo(type)) ? "Error" : this._types[type];

    private static GoBinary IsSome(GoExpr reference) => new(reference, "!=", Name("nil")) { Type = IrType.Bool };

    /// <summary>
    /// A reference as one to a derived class or to an interface, <c>nil</c> where it names no object of it: a
    /// function that switches on the class of the object, with a case for every class with objects that is the
    /// target, derives from it or implements it. The result is the embedded struct of a target that is a base
    /// class, the object itself otherwise. Go's own assertion to an interface would ask for the methods alone.
    /// </summary>
    private GoCall Downcast(IrTypeDeclaration from, IrTypeDeclaration to, GoExpr reference) => this.ReferenceHelper($"ply{this.CastName(from)}As{this._types[to]}", from, to, o => {
      var isAny = IsRoot(ReferenceTo(from));
      var cases = (isAny ? this.ObjectClasses() : this._classes).Where(type => !type.IsAbstract && IrType.Object(type).IsAssignableTo(ReferenceTo(to)) && (isAny || IrType.Object(type).IsAssignableTo(ReferenceTo(from)))).ToList();
      if (cases.Count == 0)
        return [new GoReturn([Name("nil")])];

      // An error, an interface and an any know the class of their object and have a case for nil in no list.
      var found = Name("d");
      var knows = isAny || from is IrInterfaceType || IsError(ReferenceTo(from));
      if ((isAny || from is IrInterfaceType) && cases is [var only] && ReferenceEquals(only, to))
        return [new GoAssign([found, Name("_")], ":=", [new GoTypeAssert(o, new GoStar(Name(this._types[to])))]), new GoReturn([found])];

      GoStar Pointer(IrClassType type) => new(Name(this._types[type]));
      IEnumerable<GoCaseClause> clauses = to is IrInterfaceType
        ? [new GoCaseClause([.. cases.Select(Pointer)], [new GoReturn([cases.Count == 1 ? found : new GoTypeAssert(found, Name(this._types[to]))])])]
        : cases.Select(type => new GoCaseClause([Pointer(type)], [new GoReturn([ReferenceEquals(type, to) ? found : new GoUnary("&", new GoSelector(found, this._types[to]))])]));
      return [
        .. knows ? Array.Empty<GoStmt>() : [new GoIf(null, new GoBinary(o, "==", Name("nil")), new GoBlock([new GoReturn([Name("nil")])]), null)],
        new GoSwitch(null, new GoTypeAssert(knows ? o : Call(new GoSelector(o, this._dynamicObjects[RootOf((IrClassType)from)])), Name("type")), [.. clauses]) { Bound = found.Name },
        new GoReturn([Name("nil")])
      ];
    }, reference);

    /// <summary>A reference as one to a derived class or to an interface, by a function that panics where it names another object.</summary>
    private GoCall CheckedDowncast(IrTypeDeclaration from, IrTypeDeclaration to, GoExpr reference) => this.ReferenceHelper($"ply{this.CastName(from)}To{this._types[to]}", from, to, o => {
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
