using System.Linq;
using Polypiler.Core.Backends.Go.Passes;
using Polypiler.Core.Backends.Go.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Go;

public static partial class GoEmitter {

  private sealed partial class Writer {

    /// <summary>
    /// Whether a type is a Go slice: an array, or a view or memory of one (#2950), which is a slice of the
    /// same elements. A volatile view is none: Go has no volatile access.
    /// </summary>
    private static bool IsSlice(IrType type) => type.IsArray || (type is { IsView: true, IsVolatile: false } or { IsMemory: true });

    /// <summary>Whether an operation writes elements of an array or through a view: a statement of its own, and what an earlier read must come before.</summary>
    private static bool ChangesElements(IrIntrinsic operation)
      => operation.Op is IrIntrinsicOp.ViewCopy or IrIntrinsicOp.ViewTryCopy or IrIntrinsicOp.ViewFill or IrIntrinsicOp.StoreLittle or IrIntrinsicOp.StoreBig
        or IrIntrinsicOp.ArrayCopy or IrIntrinsicOp.ArrayFill or IrIntrinsicOp.ArrayClear;

    /// <summary>Whether an operation traps where it leaves its view.</summary>
    private static bool MayLeaveView(IrIntrinsic operation)
      => (operation.Op is IrIntrinsicOp.ViewOf or IrIntrinsicOp.Slice && operation.Arguments.Count > 1)
        || operation.Op == IrIntrinsicOp.StackAlloc || IrViews.IsEndianOnView(operation);

    /// <summary>Whether an operation reads elements of an array or of a view.</summary>
    private static bool ReadsElements(IrIntrinsic operation)
      => operation.Op is IrIntrinsicOp.ViewToArray or IrIntrinsicOp.ViewEqual or IrIntrinsicOp.Reinterpret || IsEndian(operation.Op);

    /// <summary>Whether an operation loads a number from bytes or stores one into them.</summary>
    private static bool IsEndian(IrIntrinsicOp op) => op is IrIntrinsicOp.LoadLittle or IrIntrinsicOp.LoadBig or IrIntrinsicOp.StoreLittle or IrIntrinsicOp.StoreBig;

    /// <summary>
    /// An operation on views (#2950, <c>docs/reference/views.md</c>), or <see langword="null"/> for any
    /// other: the array itself for its whole, a helper that tests the range for a part, since Go slices up
    /// to the capacity, and Go's <c>copy</c>, <c>append</c> and <c>encoding/binary</c>.
    /// </summary>
    private GoExpr? ViewOperation(IrIntrinsic operation) {
      if (IsEndian(operation.Op))
        return this.EndianAccess(operation);

      if (!IrViews.IsViewOperation(operation.Op))
        return null;

      if (this._parts.TryGetValue(operation, out var part))
        return this.PartInside(operation, part);

      var operands = this.Operands(operation.Arguments);
      var result = operation.Type;
      if (operation.Op == IrIntrinsicOp.ViewOf && this.MayBeNull(operation.Arguments[0]))
        operands[0] = this.Measured(operation.Arguments[0], this.InFront(operation.Arguments, operands)[0]);

      if (operation.Op == IrIntrinsicOp.StackAlloc)
        return new GoCall(Name("make"), [this.TypeOf(result), operands[0]]) { Type = result };

      var element = operation.Arguments[0].Type.Element!;
      switch (operation.Op) {
        case IrIntrinsicOp.ViewOf or IrIntrinsicOp.Slice:
          return operands.Length == 1
            ? operands[0] with { Type = result }
            : this.CallHelper(GoHelpers.Slice(element, operands.Length == 2), result, [operands[0], .. operands.Skip(1).Select(Position)]);
        case IrIntrinsicOp.ViewLength:
          return this.Conversion(IrType.I32, Call(Name("len"), operands[0]));
        case IrIntrinsicOp.ViewCopy or IrIntrinsicOp.ViewTryCopy:
          return this.CallHelper(GoHelpers.Copy(element, operation.Op == IrIntrinsicOp.ViewTryCopy), result, operands);
        case IrIntrinsicOp.ViewFill:
          // The bits of -0.0 are not zero, so clear is not its fill.
          return operation.Arguments[1] is IrConst { Value: 0 } && this.Has(GoCapabilities.Clear)
            ? Call(Name("clear"), operands[0]) with { Type = result }
            : this.CallHelper(GoHelpers.Fill(element), result, operands);
        case IrIntrinsicOp.ViewEqual:
          return !element.IsFloat && element != IrType.U8 && this.Has(GoCapabilities.Slices)
            ? Call(Member("slices", "Equal"), operands) with { Type = result }
            : this.CallHelper(GoHelpers.SlicesEqual(element), result, operands);
        case IrIntrinsicOp.ViewToArray:
          // Never nil, which is the array that is absent: slices.Clone keeps the nil of an empty memory.
          return Append(this.EmptyArray(result), operands[0], true) with { Type = result };
        default:
          // Go reads memory as another type through unsafe alone; a copy is the same for a view nothing writes through.
          var to = result.Element!;
          if (to == element)
            return operands[0];

          return result.Kind == IrTypeKind.ReadOnlySpan
            ? this.CallHelper(GoHelpers.Reinterpret(element, to), result, operands[0])
            : this.Inexpressible($"{operation.Op} of {operation.Arguments[0].Type}");
      }
    }

    /// <summary>A part that lies in its array as Go's slice expression, <c>data[:min(6, len(data))]</c> (#4066).</summary>
    private GoExpr PartInside(IrIntrinsic operation, GoPart part) {
      var operands = this.Operands([operation.Arguments[0], .. new[] { part.Low, part.High }.OfType<IrExpr>()]);
      var whole = operation.Op == IrIntrinsicOp.ViewOf ? this.Measured(operation.Arguments[0], operands[0]) : operands[0];
      var low = part.Low is null ? null : Native(operands[1]) ?? operands[1];
      var end = operands[^1];
      if (part.MayCross)
        end = this.Has(GoCapabilities.MinMax) ? new GoCall(Name("max"), [end, operands[1]]) : this.CallHelper(GoHelpers.Bound(false, part.High!.Type), part.High.Type, end, operands[1]);
      var high = part.High is null ? null : Native(end) ?? end;
      return low is null && high is null ? whole with { Type = operation.Type } : new GoSliceExpr(whole, low, high) { Type = operation.Type };
    }

    /// <summary>A position in a slice as the <c>int</c> the helpers take, which holds every one of the IR.</summary>
    private static GoExpr Position(GoExpr position) => IsUntyped(position) ? position : Native(position) ?? new GoCall(Name("int"), [position]);

    /// <summary>
    /// A length, one less a literal, a literal, or the lower or higher of such as the <c>int</c> of the same value:
    /// <c>min(6, len(data))</c> for <c>min(int32(6), int32(len(data)))</c>; <see langword="null"/> for any other expression.
    /// </summary>
    private static GoExpr? Native(GoExpr position) => position switch {
      GoCall { Callee: GoIdent { Name: "int32" }, Arguments: [var value] } when value is GoCall { Callee: GoIdent { Name: "len" } } || Literal(value) is not null => value,
      GoCall { Callee: GoIdent { Name: "min" or "max" }, Arguments: var bounds } call when bounds.Select(Native).ToList() is var native && native.All(bound => bound is not null) => new GoCall(call.Callee, [.. native.OfType<GoExpr>()]),
      // It never leaves the int32: a length is not negative.
      GoBinary { Op: "+", Left: var left, Right: GoUnary { Op: "-", Operand: GoInt less } } when Native(left) is GoCall { Callee: GoIdent { Name: "len" } } length => new GoBinary(length, "-", less),
      GoBinary { Op: "-", Left: var left, Right: GoInt less } when Native(left) is GoCall { Callee: GoIdent { Name: "len" } } length => new GoBinary(length, "-", less),
      _ when Literal(position) is not null => position,
      _ => null
    };

    /// <summary>
    /// An access to a part of a view as one to the view (#3857): <c>h.Slice(5)</c> read at 0 is <c>h</c> read at 5. The
    /// part runs to the end of the view, or ends where the number does, so that both checks have one answer;
    /// <see langword="null"/> for any other access, and for a store whose value could be told to run behind the check.
    /// </summary>
    private IrIntrinsic? WithoutPart(IrIntrinsic access) {
      if (access.Arguments[0] is not IrIntrinsic { Op: IrIntrinsicOp.Slice or IrIntrinsicOp.ViewOf, Arguments: [var source, var start, ..] } part || access.Arguments[1] is not IrConst { Value: >= 0 and var at })
        return null;

      var stored = access.Arguments.Skip(2).FirstOrDefault();
      if (part.Arguments.Count > 2 && !(part.Arguments[2] is IrConst { Value: var length } && length == at + (stored?.Type ?? access.Type).Size))
        return null;

      if (stored is not null && (this.Calls(stored) || this.DoingOf(stored).Ends))
        return null;

      IrExpr position;
      if (at == 0)
        position = start;
      else if (start is IrConst { Value: >= 0 and var first } && first + at <= int.MaxValue)
        position = new IrConst(IrType.I32, first + at);
      else
        return null;

      var whole = part.Op == IrIntrinsicOp.Slice ? source : new IrIntrinsic(IrIntrinsicOp.ViewOf, part.Type, [source]);
      return access with { Arguments = [whole, position, .. access.Arguments.Skip(2)] };
    }

    /// <summary>
    /// A number loaded from or stored into an array or a view of bytes, as the unsigned integer of its width:
    /// <c>binary.LittleEndian.Uint32(b[i:])</c> of an array, whose range Go itself tests before it writes a
    /// byte (#3081), or of a list, <c>(*l)[i:]</c> (#3360); of a view a helper, since leaving one is another trap.
    /// </summary>
    private GoExpr EndianAccess(IrIntrinsic access) {
      while (this.WithoutPart(access) is { } whole)
        access = whole;

      var operands = this.Operands([.. access.Arguments.Select((argument, index) => index == 1 ? this.Unclamped(argument) : argument)]);
      if (this.MayBeNull(access.Arguments[0]))
        operands = this.InFront(access.Arguments, operands);

      var little = access.Op is IrIntrinsicOp.LoadLittle or IrIntrinsicOp.StoreLittle;
      var load = access.Op is IrIntrinsicOp.LoadLittle or IrIntrinsicOp.LoadBig;
      var type = load ? access.Type : access.Arguments[2].Type;
      var pattern = type.Size switch { 2 => IrType.U16, 4 => IrType.U32, _ => IrType.U64 };
      var name = "Float" + (8 * type.Size);
      var isList = access.Arguments[0].Type.IsList;
      var isArray = isList || access.Arguments[0].Type.IsArray;
      GoExpr Order(string method, params GoExpr[] value) {
        // Go refuses a negative constant as an index.
        var start = access.Arguments[1] is IrConst { Value: < 0 } ? this.Hoist(operands[1], access.Arguments[1].Type) : operands[1];
        if (isList && this._tellsLists)
          return Call(new GoSelector(Member("binary", little ? "LittleEndian" : "BigEndian"), method), this.CallHelper(GoHelpers.Part, IrType.Array(IrType.U8), operands[0], Position(operands[1]), new GoInt(type.Size)));

        var array = isList ? Items(operands[0]) : this.Measured(access.Arguments[0], operands[0]);
        return Call(new GoSelector(Member("binary", little ? "LittleEndian" : "BigEndian"), method), [start is GoInt { Value.IsZero: true } ? array : new GoSliceExpr(array, start, null), .. value]);
      }

      if (load) {
        var bits = isArray ? Order(GoHelpers.Title(pattern)) : this.CallHelper(GoHelpers.Load(pattern, little), pattern, operands[0], Position(operands[1]));
        return type.IsFloat ? Call(Member("math", name + "frombits"), bits) with { Type = type } : type.IsSigned ? this.Conversion(type, bits) : bits with { Type = type };
      }

      // Go converts no negative constant to an unsigned type: its bits are written instead.
      var value = type.IsFloat ? Call(Member("math", name + "bits"), this.Typed(operands[2], type))
        : access.Arguments[2] is IrConst constant ? this.Literal(pattern, constant.Value)
        : type.IsSigned ? this.Conversion(pattern, operands[2])
        : operands[2];
      return isArray
        ? Order("Put" + GoHelpers.Title(pattern), value) with { Type = access.Type }
        : this.CallHelper(GoHelpers.Store(pattern, little), access.Type, operands[0], Position(operands[1]), value);
    }

  }

}
