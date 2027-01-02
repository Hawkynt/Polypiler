using System.Collections.Generic;
using Polypiler.Core.Backends.Go.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Go;

public static partial class GoEmitter {

  private sealed partial class Writer {

    /// <summary>The text of the panic of the IR's <c>MissingValue</c> trap.</summary>
    private const string MissingValue = "missing value";

    /// <summary>
    /// Whether a type is an optional Go writes as a value that may be <c>nil</c>: an optional reference
    /// (#1756) - a slice, a function value and an object are <c>nil</c> for none and themselves for
    /// some, and so are a number of any size (#4228), a <c>*big.Int</c> as it is, and a memory (#4821), the slice
    /// of its elements - or an optional string, number,
    /// truth value or struct (#4209), which have no <c>nil</c>, so that their optional is a pointer,
    /// <c>*string</c>, <c>*int32</c> or <c>*P</c>.
    /// </summary>
    private static bool IsOptionalReference(IrType type) => type.Underlying is { } held && (held.IsOptionalReference || held.IsBigInt || held.IsMemory || IsHeldByPointer(held));

    /// <summary>Whether an optional of a type holds it through a pointer: a string, a number, a truth value or a struct. Nothing writes through it, so copies of the optional share it.</summary>
    private static bool IsHeldByPointer(IrType held) => held.IsString || held.IsStruct || IsScalar(held);

    /// <summary>The Go type of an optional: a pointer to a string, number, truth value or struct, or the type of the reference it holds.</summary>
    private GoExpr OptionalTypeOf(IrType held) => IsHeldByPointer(held) ? new GoStar(this.TypeOf(held)) : this.TypeOf(held);

    /// <summary>The operations of optional references; <see langword="null"/> for any other expression.</summary>
    private GoExpr? Optional(IrExpr expression) => expression switch {
      IrNone none when IsOptionalReference(none.Type) => Name("nil") with { Type = none.Type },
      IrSome some when IsOptionalReference(some.Type) => this.Some(some),
      IrIsNone test when IsOptionalReference(test.Value.Type) => new GoBinary(this.Expression(test.Value), "==", Name("nil")) { Type = IrType.Bool },
      IrUnwrap unwrap when IsOptionalReference(unwrap.Value.Type) => this.Unwrap(unwrap),
      IrCoalesce coalesce when IsOptionalReference(coalesce.Value.Type) => this.Coalesce(coalesce),
      _ => null
    };

    /// <summary>Some of a reference is the reference; of a string, number, truth value or struct a pointer to a copy of it, <c>&amp;[]string{x}[0]</c>, which cannot be told apart (<see cref="Passes.GoNewValues"/> makes it <c>new(x)</c>), or <c>&amp;P{X: 1}</c> of a struct made there.</summary>
    private GoExpr Some(IrSome some) {
      var value = this.Expression(this.As(some.Value, some.Type.Underlying!));
      if (some.Value.Type.IsMemory && !IsMadeSlice(some.Value))
        return new GoCall(Name(this.SomeMemory(some.Value.Type.Element!)), [value]) { Type = some.Type };

      if (!IsHeldByPointer(some.Value.Type))
        return value with { Type = some.Type };

      if (value is GoComposite)
        return new GoUnary("&", value) { Type = some.Type };

      var array = new GoComposite(new GoArrayType(null, this.TypeOf(some.Value.Type)), [value]);
      return new GoUnary("&", new GoIndex(array, new GoInt(0))) { Type = some.Type };
    }

    /// <summary>Whether a memory is a slice of an array, which is never <c>nil</c>: one nothing was stored into is.</summary>
    private static bool IsMadeSlice(IrExpr memory) => memory switch {
      IrUnwrap => true,
      IrIntrinsic { Op: IrIntrinsicOp.ViewOf or IrIntrinsicOp.Slice, Arguments: [var source, ..] } => source.Type.IsArray || IsMadeSlice(source),
      _ => false
    };

    /// <summary>The function that gives a memory as one that is there (#4821), by the type of its elements: the <c>nil</c> slice, which is an empty memory, as an empty slice.</summary>
    private readonly Dictionary<IrType, string> _someMemories = [];

    private string SomeMemory(IrType element) {
      if (this._someMemories.TryGetValue(element, out var known))
        return known;

      var type = this.TypeOf(IrType.Array(element));
      var name = this._someMemories[element] = this.TakeHelper($"plySome{ReadableName(element)}");
      this._generated.Add(new GoFuncDecl(name, new GoFuncType([new GoField(["v"], type)], [new GoField([], type)]), new GoBlock([
        new GoIf(null, new GoBinary(Name("v"), "==", Name("nil")), new GoBlock([new GoReturn([new GoComposite(type, [])])]), null),
        new GoReturn([Name("v")])
      ])) { IsHelper = true });
      return name;
    }

    /// <summary>The reference an optional holds; an unwrap neither the frontend nor what runs before it (<see cref="GoProvenNull"/>) has tested panics with "missing value" for none.</summary>
    private GoExpr Unwrap(IrUnwrap unwrap) {
      if (unwrap.IsTested || this._nulls.IsProven(unwrap.Value))
        return Held(this.Expression(unwrap.Value), unwrap.Value.Type, unwrap.Type);

      var value = this.Once(unwrap.Value);
      this._prelude.Add(new GoIf(null, new GoBinary(value, "==", Name("nil")),
        new GoBlock([new GoExprStmt(Call(Name("panic"), new GoString(MissingValue)))]), null));
      return Held(value, unwrap.Value.Type, unwrap.Type);
    }

    /// <summary>An optional read more than once: a variable as it is, any other expression in a temporary of the prelude.</summary>
    private GoExpr Once(IrExpr optional) {
      var value = this.Expression(optional);
      if (optional is IrLocalRef or IrCast { Value: IrLocalRef })
        return value;

      var name = this.Temporary();
      this._prelude.Add(new GoVarStmt(new GoValueSpec([name], this.TypeOf(optional.Type), [value])));
      return Name(name);
    }

    /// <summary>The value of an optional known to hold one: <c>*x</c> of a string, number, truth value or struct, the reference itself otherwise.</summary>
    private static GoExpr Held(GoExpr value, IrType optional, IrType type)
      => IsHeldByPointer(optional.Underlying!) ? new GoStar(value) { Type = type } : value with { Type = type };

    /// <summary>
    /// <c>x ?? fallback</c>: the optional once in a temporary, then the fallback, written in its own
    /// prelude, only where the temporary holds none.
    /// </summary>
    private GoExpr Coalesce(IrCoalesce coalesce) {
      var held = this.Once(coalesce.Value);
      var (fallback, prelude) = this.Capture(this.As(coalesce.Fallback, coalesce.Type));
      var result = Name(this.Temporary());
      var some = coalesce.Fallback.Type.IsOptional ? held : Held(held, coalesce.Value.Type, coalesce.Type);
      this._prelude.Add(new GoVarStmt(new GoValueSpec([result.Name], this.TypeOf(coalesce.Type), [])));
      this._prelude.Add(new GoIf(null, new GoBinary(held, "!=", Name("nil")),
        new GoBlock([new GoAssign([result], "=", [some])]),
        new GoBlockStmt(new GoBlock([.. prelude, new GoAssign([result], "=", [fallback])]))));
      return result with { Type = coalesce.Type };
    }

  }

}
