using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using Polypiler.Core.Backends.Go.Passes;
using Polypiler.Core.Backends.Go.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Go;

public static partial class GoEmitter {

  private sealed partial class Writer {

    /// <summary>The most bits a constant expression is folded to; a longer value is computed where it is used.</summary>
    private const int MostFoldedBits = 1025;

    /// <summary>The variables of the package that hold a constant integer of any size.</summary>
    private readonly Dictionary<BigInteger, string> _bigs = [];

    /// <summary>The declarations of <see cref="_bigs"/>, in the order of their first use.</summary>
    private readonly List<GoDecl> _bigDeclarations = [];

    /// <summary>The Go type of an integer of any size behind the pointer it is held through.</summary>
    private static GoSelector BigType => Member("big", "Int");

    /// <summary>
    /// The method of a new integer: <c>new(big.Int).Add(a, b)</c>. No value is changed once it is made, so
    /// that two variables may share one, as the IR's integers are values.
    /// </summary>
    private static GoCall NewBig(string method, params GoExpr[] operands)
      => new(new GoSelector(Call(Name("new"), BigType), method), operands) { Type = IrType.BigInt };

    /// <summary>
    /// A constant: a variable of the package, made once, when the package is loaded. It is named after its
    /// value where that is short, a power of two or one less.
    /// </summary>
    private GoExpr Big(BigInteger value) {
      if (!this._bigs.TryGetValue(value, out var name)) {
        name = this.TakeHelper("plyBig" + BigName(value));
        var magnitude = BigInteger.Abs(value).ToString("x", CultureInfo.InvariantCulture).TrimStart('0');
        GoExpr made = value >= long.MinValue && value <= long.MaxValue
          ? Call(Member("big", "NewInt"), this.Literal(IrType.I64, (long)value))
          : Call(this.Helper(GoHelpers.BigOf), new GoString((value.Sign < 0 ? "-0x" : "0x") + magnitude));
        this._bigDeclarations.Add(new GoVarDecl(new GoValueSpec([name], null, [made])));
        this._bigs[value] = name;
      }

      return Name(name) with { Type = IrType.BigInt };
    }

    private static string BigName(BigInteger value) {
      if (BigInteger.Abs(value) <= uint.MaxValue)
        return (value.Sign < 0 ? "Minus" : "") + BigInteger.Abs(value).ToString(CultureInfo.InvariantCulture);

      return value.Sign < 0 ? "Value"
        : value.IsPowerOfTwo ? "Bit" + (value.GetBitLength() - 1).ToString(CultureInfo.InvariantCulture)
        : (value + 1).IsPowerOfTwo ? "Mask" + value.GetBitLength().ToString(CultureInfo.InvariantCulture)
        : "Value";
    }

    /// <summary>An operator on integers of any size; a comparison asks <c>Cmp</c>, or the sign beside zero.</summary>
    private GoExpr BigBinary(IrBinary binary) {
      switch (binary.Op) {
        case IrBinaryOp.ShiftLeft or IrBinaryOp.ShiftRight:
          return this.BigShift(binary);
        case >= IrBinaryOp.Equal:
          return this.BigComparison(binary);
        case IrBinaryOp.And when binary.Right is IrUnary { Op: IrUnaryOp.BitNot } complement:
          return NewBig("AndNot", this.Operands(binary.Left, complement.Operand));
      }

      return NewBig(binary.Op switch {
        IrBinaryOp.Add => "Add",
        IrBinaryOp.Subtract => "Sub",
        IrBinaryOp.Multiply => "Mul",
        IrBinaryOp.Divide => "Quo",
        IrBinaryOp.Remainder => "Rem",
        IrBinaryOp.And => "And",
        IrBinaryOp.Or => "Or",
        _ => "Xor"
      }, this.Operands(binary.Left, binary.Right));
    }

    private GoBinary BigComparison(IrBinary binary) {
      static bool IsNought(IrExpr operand) => operand is IrBigConst { Value.IsZero: true };
      GoBinary Beside(GoExpr value, string op) => new(new GoCall(new GoSelector(value, "Sign"), []) { Type = IrType.I32 }, op, new GoInt(0)) { Type = IrType.Bool };
      var op = OperatorOf(binary.Op)!;
      if (IsNought(binary.Right))
        return Beside(this.Expression(binary.Left), op);

      if (IsNought(binary.Left))
        return Beside(this.Expression(binary.Right), op.Replace('<', '\0').Replace('>', '<').Replace('\0', '>'));

      var operands = this.Operands(binary.Left, binary.Right);
      return new GoBinary(new GoCall(new GoSelector(operands[0], "Cmp"), [operands[1]]) { Type = IrType.I32 }, op, new GoInt(0)) { Type = IrType.Bool };
    }

    /// <summary>A shift, whose count the IR does not mask and which goes the other way below zero.</summary>
    private GoExpr BigShift(IrBinary binary) {
      var left = binary.Op == IrBinaryOp.ShiftLeft;
      if (binary.Right is IrConst { Value: var count }) {
        var distance = left ? count : -count;
        return NewBig(distance >= 0 ? "Lsh" : "Rsh", this.Expression(binary.Left), new GoInt(BigInteger.Abs(distance)));
      }

      return this.CallHelper(left ? GoHelpers.BigLeft : GoHelpers.BigRight, IrType.BigInt, this.Operands(binary.Left, binary.Right));
    }

    /// <summary>A conversion from or to an integer of any size, by the contracts of <see cref="IrBigInts"/>.</summary>
    private GoExpr BigConversion(IrConvert conversion) {
      var (from, to) = (conversion.Operand.Type, conversion.Type);
      if (!to.IsBigInt && !to.IsFloat && conversion.Contract == IrConversion.Wrap)
        return this.LowBits(conversion);

      if (from.IsFloat)
        return this.CallHelper(GoHelpers.BigFromFloat, to, this.Double(conversion.Operand));

      var value = this.Expression(conversion.Operand);
      if (to.IsBigInt)
        return from.Representation == IrType.U64 ? NewBig("SetUint64", value)
          : Call(Member("big", "NewInt"), from.Representation == IrType.I64 ? value : this.Conversion(IrType.I64, value)) with { Type = to };

      return to.IsFloat ? this.CallHelper(GoHelpers.BigToFloat, to, value) : this.CallHelper(GoHelpers.BigTo(to), to, value);
    }

    /// <summary>A floating-point number as a <c>float64</c>, which holds every one of the narrower types.</summary>
    private GoExpr Double(IrExpr number) => this.Expression(number) is var value && number.Type.Representation == IrType.F64 ? value : this.Conversion(IrType.F64, value);

    /// <summary>The low bits of an integer of any size, 64 at most.</summary>
    private GoExpr LowBits(IrConvert conversion) {
      var to = conversion.Type;
      var low = conversion.Operand is IrConvert { Operand: { Type.IsFloat: true } number }
        ? this.CallHelper(GoHelpers.FloatLow, IrType.U64, this.Double(number))
        : this.ShiftedWord(conversion.Operand) ?? this.CallHelper(GoHelpers.BigLow, IrType.U64, this.Expression(conversion.Operand));
      return to.Representation == IrType.U64 ? low : this.Conversion(to, low);
    }

    /// <summary>
    /// The low 64 bits of a word shifted by a count in a variable (#4307): Go's shift, which gives 0 from 64 on, where the
    /// count is never negative, otherwise a helper that goes the other way; <see langword="null"/> for any other number.
    /// </summary>
    private GoExpr? ShiftedWord(IrExpr number) {
      if (!GoKnownBounds.IsWordShift(number))
        return null;

      var shift = (IrBinary)number;
      var word = shift.Left is IrConvert { Operand: var integer } ? integer.Type == IrType.U64 ? integer : new IrConvert(IrType.U64, integer) : new IrConst(IrType.U64, unchecked((long)(ulong)((IrBigConst)shift.Left).Value));
      var operands = this.Operands(word, shift.Right);
      var isLeft = shift.Op == IrBinaryOp.ShiftLeft;
      return this._fitting.ContainsKey(shift)
        ? new GoBinary(this.Typed(operands[0], IrType.U64), isLeft ? "<<" : ">>", operands[1]) { Type = IrType.U64 }
        : this.CallHelper(isLeft ? GoHelpers.WordLeft : GoHelpers.WordRight, IrType.U64, operands);
    }

    /// <summary>
    /// The fields of a new object that Go would leave <c>nil</c> where the IR has a zero: those of the class
    /// and of the base class it embeds, the ones a constructor stores into first left out.
    /// </summary>
    private IReadOnlyList<GoExpr> Zeros(IrClassType type, IReadOnlyCollection<IrField>? stored = null) {
      var zeros = new List<GoExpr>();
      if (type.Base is { } @base && this.Zeros(@base) is { Count: > 0 } inherited)
        zeros.Add(new GoKeyValue(Name(this._types[@base]), new GoComposite(Name(this._types[@base]), inherited)));

      zeros.AddRange(type.Fields.Where(field => field.Type.IsBigInt && stored?.Contains(field) != true).Select(field => new GoKeyValue(Name(this.FieldName(field)), this.Big(0))));
      return zeros;
    }

    /// <summary>
    /// The fields the first statements of a constructor store into, before anything could read one: those
    /// need no zero of their own.
    /// </summary>
    private HashSet<IrField> StoredFirst(IrFunction constructor) {
      var self = constructor.Parameters[0];
      bool IsSelf(IrExpr expression) => expression is IrLocalRef reference && reference.Local == self;
      var stored = new HashSet<IrField>(ReferenceEqualityComparer.Instance);
      foreach (var statement in constructor.Body.Statements) {
        if (statement is not IrFieldStore store || !IsSelf(store.Target) || IrTree.Nodes(store.Value).Any(IsSelf))
          break;

        stored.Add(store.Field);
      }

      return stored;
    }

  }

}
