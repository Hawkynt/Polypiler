using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Backends.Go.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Go;

public static partial class GoEmitter {

  /// <summary>
  /// The functions that bind a reference to an element of a list, or to a field of one: a pointer names the
  /// element of the slice there is now, which a longer list leaves behind.
  /// </summary>
  private static IReadOnlyList<Diagnostic> ReferenceRefusals(IrModule module, GoProfile profile)
    => [.. module.Functions.Where(function => IrTree.Nodes(function.Body).OfType<IrRef>().Any(reference => IsListElement(reference.Place)))
      .Select(function => InexpressibleDescriptor.At($"'reference to an element of a list' cannot be expressed in Go profile '{profile.Name}'") with { Cause = $"function {function.Name}" })];

  private static bool IsListElement(IrExpr place) => place switch {
    IrCollection => true,
    IrFieldLoad { Target.Type.IsObject: false } load => IsListElement(load.Target),
    _ => false
  };

  // Parameters passed by reference (#3186, ADR 0013): pointers, `func read(data []uint8, pos *int32) int32`, called
  // `read(data, &pos)`. `&a[i]` and `&o.F` panic where the reference is bound for an index outside or an object
  // that is nil, as the IR traps, whether or not the function reads it.
  private sealed partial class Writer {

    /// <summary>The values passed <c>in</c>, each with the type of the variable of its own the call reads.</summary>
    private readonly Dictionary<IrRef, IrType> _copied = new(ReferenceEqualityComparer.Instance);

    /// <summary>The type of a parameter: a pointer to the type of the place for one passed by reference.</summary>
    private GoExpr ParameterTypeOf(IrLocal parameter) {
      var type = this.TypeOf(this.PlaceType(parameter));
      return parameter.IsReference ? new GoStar(type) : type;
    }

    /// <summary>
    /// The argument for a parameter passed by reference: the reference to a place Go holds as the function takes it,
    /// or, passed <c>in</c>, a value, which <see cref="Address"/> gives a variable of its own.
    /// </summary>
    private IrRef Reference(IrExpr argument, IrFunction called, IrLocal parameter) {
      var type = this.PlaceType(called.Name, parameter);
      if (argument is not IrRef reference) {
        var copied = new IrRef(this.As(argument, type));
        this._copied[copied] = type;
        return copied;
      }

      var place = reference.Place;
      if ((this.IsPointer(place) ? _nullableString : this.ArrayType(place)) != type)
        this.Inexpressible("a reference to a string that may be null where Go holds a string");

      return reference;
    }

    /// <summary>The address of a place: <c>&amp;x</c>, <c>&amp;a[i]</c>, <c>&amp;o.F</c>; a reference passed on is the pointer it is.</summary>
    private GoExpr Address(IrRef reference) {
      if (this._copied.TryGetValue(reference, out var type)) {
        var value = this.Expression(reference.Place);
        var name = this.Temporary();
        this._prelude.Add(new GoVarStmt(new GoValueSpec([name], this.TypeOf(type), [value])));
        return new GoUnary("&", Name(name));
      }

      // The place itself, also where it holds a string through a pointer.
      return reference.Place is IrRefLoad forwarded ? Name(this.LocalName(forwarded.Reference)) : new GoUnary("&", this.Read(reference.Place));
    }

    /// <summary>What a reference names: <c>*x</c>.</summary>
    private GoStar Through(IrLocal reference) => new(Name(this.LocalName(reference)));

    /// <summary>A struct a field is read or written of: Go follows a pointer to one by itself, <c>p.X</c>.</summary>
    private GoExpr Struct(IrExpr target) {
      if (target is IrRefLoad { Type.IsStruct: true } load)
        return Name(this.LocalName(load.Reference));

      var value = this.Expression(target);
      return target is IrUnwrap && value is GoStar held ? held.Operand : value;
    }

    /// <summary>A write through a reference: <c>*x = v</c>, <c>*x += y</c>, <c>*x++</c>.</summary>
    private IEnumerable<GoStmt> StoreThrough(IrRefStore store) {
      var reference = store.Reference;
      bool Reads(IrExpr value) => value is IrRefLoad load && load.Reference == reference;
      // go vet reports a self-assignment.
      if (Reads(store.Value))
        return [];

      var target = this.Through(reference);
      return this.As(store.Value, this.PlaceType(reference)) switch {
        IrConditional choice => this.AssignChoice(target, choice, this.PlaceType(reference)),
        IrBinary binary when Reads(binary.Left) && Compound(binary) is { } op && this.WritesNothing(binary.Right) => [this.Updated(target, binary, op)],
        var value => [new GoAssign([target], "=", [this.Expression(value)])]
      };
    }

    /// <summary>Whether an operand is the address of a variable, which nothing evaluated behind it changes.</summary>
    private bool IsFixed(IrExpr operand) => operand is IrLocalRef { Local: var list } && this._slices.Contains(list) || operand is IrRef { Place: var place } reference && (this._copied.ContainsKey(reference) || place is IrGlobalRef || IrReferences.Root(place) is not null);

    /// <summary>
    /// Whether an operand reads a variable a later one passes by reference, or passes one a later one reads: Go
    /// leaves open whether a variable is read before or after the calls of its expression.
    /// </summary>
    private static bool IsPassed(IReadOnlyList<IrExpr> operands, int index)
      => operands.Skip(index + 1).Any(later => Shares(operands[index], later) || Shares(later, operands[index]));

    /// <summary>The variables a call may write through its references.</summary>
    private static IEnumerable<IrLocal> PassedBy(IrCall call) => call.Arguments.OfType<IrRef>().Select(reference => IrReferences.Root(reference.Place)).OfType<IrLocal>();

    /// <summary>Whether an expression reads a variable itself that another one passes by reference.</summary>
    private static bool Shares(IrExpr reading, IrExpr passing)
      => IrTree.Nodes(passing).OfType<IrCall>().SelectMany(PassedBy).ToHashSet() is { Count: > 0 } passed && ReadBy(reading).Any(passed.Contains);

    /// <summary>The variables an expression reads, not those it only passes by reference.</summary>
    private static IEnumerable<IrLocal> ReadBy(IrExpr expression) => expression switch {
      IrLocalRef read => [read.Local],
      IrRef { Place: IrLocalRef } => [],
      _ => IrTree.Operands(expression).SelectMany(ReadBy)
    };

  }

}
