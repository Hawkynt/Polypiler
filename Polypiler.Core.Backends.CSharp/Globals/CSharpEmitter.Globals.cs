using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Backends.CSharp.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.CSharp;

public static partial class CSharpEmitter {

  private sealed partial class Writer {

    /// <summary>
    /// A global of the module as a private static field of the class, in the same form in every
    /// profile: initialised in its declaration, so that the class has no static constructor and the
    /// runtime initialises it as it initialises a constant table (<c>beforefieldinit</c>). The
    /// initializer is static, so the order cannot be observed. An array global is <c>readonly</c>
    /// unless a statement replaces it (#3938): its elements change, the array does not. A global without an initializer is given its zero
    /// all the same: the compiler warns about a field nothing assigns (CS0649); for a delegate, an
    /// object and a collection that is <c>null</c> (#3863).
    /// </summary>
    private CsField Global(IrGlobal global) {
      var name = this._members[global.Name];
      // A global nothing writes after its initializer is read-only, or a constant (#2601).
      // One that nothing reads is internal, which C# does not warn of (CS0414).
      IReadOnlyList<string> modifiers = [this.Unread(global) ? "internal" : "private", .. Storage(global)];
      var initializer = global.Initializer ?? (global.Type.IsFunction || global.Type.IsObject || global.Type.IsCollection ? new IrNull(global.Type) : new IrConst(global.Type, 0));
      var value = this.Stored(initializer);
      // As in an expression-bodied method, whatever wraps around stands in an unchecked context of its own.
      if (Expressions(initializer).Any(this.Wraps) && !Traps(Promoted(initializer)))
        value = new CsCheckedExpression(false, value) { Type = value.Type };

      return new CsField(modifiers, new CsType(this.TypeName(global.Type)), name, value);
    }

    /// <summary>
    /// A global of the module as it is declared: one the source exports is public (#3783). Callers outside read it and never write it, as an
    /// importer of a JavaScript binding cannot: one the module writes after its initializer is a property with a private setter where the
    /// language initialises one (C# 6), and a public field before.
    /// </summary>
    private CsMember Exported(IrGlobal global) {
      var field = this.Global(global);
      if (!global.IsPublic)
        return field;

      if (global.Mutability == IrGlobalMutability.Mutable && (!global.Type.IsArray || this.IsReplaced(global)) && this.Has(CSharpFeature.GetOnlyAutoProperty))
        return new CsProperty(["public", "static"], field.FieldType, field.Name, [new CsAccessor("get", null, null), new CsAccessor("private set", null, null)], null) {
          Initializer = field.Initializer
        };

      return field with { Modifiers = ["public", .. field.Modifiers.Skip(1)] };
    }

    /// <summary>A global of the module as an expression of its type.</summary>
    private CsExpression GlobalName(IrGlobal global) {
      // A static field of a class is a member of that class, as is the instance of a class with one.
      if (this.OwnerOf(global) is { } owner)
        return new CsMemberAccess(new CsName(this._typeNames[owner.Name]), this.MemberNames(owner)[global]) { Type = global.Type };

      return this.Qualified(this._members[global.Name]) with { Type = global.Type };
    }

  }

}
