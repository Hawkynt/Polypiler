using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Polypiler.Core.Analysis;
using Polypiler.Core.Analysis.Dataflow;
using Polypiler.Core.Analysis.FloatDomain;
using Polypiler.Core.Backends.PowerBasic.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.PowerBasic;

public static partial class PowerBasicEmitter {

  private sealed partial class Writer {

    /// <summary>The temporaries of the procedure, whose value nothing changes after it is set.</summary>
    private readonly HashSet<string> _held = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The PowerBASIC name of a function of the module, with its suffix; the verifier has made sure the module defines it.</summary>
    private string FunctionName(string function) => this._functions[function];

    /// <summary>
    /// Whether evaluating an expression can neither trap nor change anything: constants, variables, the
    /// operators that cannot fail and the conversions that wrap. Such an operand may be evaluated where
    /// the IR would skip it, as PowerBASIC's <c>AND</c> and <c>OR</c> do.
    /// </summary>
    private static bool Pure(IrExpr expression) => expression switch {
      IrConst or IrStrConst or IrLocalRef or IrGlobalRef or IrConstRef => true,
      IrUnary { Op: IrUnaryOp.NegateChecked } => false,
      IrUnary { Operand: var operand } => Pure(operand),
      IrBinary { Op: IrBinaryOp.Divide or IrBinaryOp.Remainder, Left.Type.IsFloat: false } => false,
      IrBinary { Op: IrBinaryOp.AddChecked or IrBinaryOp.SubtractChecked or IrBinaryOp.MultiplyChecked } => false,
      IrBinary binary => Pure(binary.Left) && Pure(binary.Right),
      IrConvert { Contract: IrConversion.Wrap, Operand: var operand } => Pure(operand),
      IrConditional conditional => Pure(conditional.Condition) && Pure(conditional.WhenTrue) && Pure(conditional.WhenFalse),
      _ => false
    };

    /// <summary>Whether a written expression is a literal or a temporary, which statements written after it cannot change.</summary>
    private bool IsHeld(PbExpression expression) => expression is PbInteger or PbFloat or PbString || expression is PbName name && this._held.Contains(name.Name);

    /// <summary>
    /// Operands written in the order the IR evaluates them. Where a later operand needs statements of
    /// its own, every earlier operand that those statements could change is held in a temporary first,
    /// so that it is still evaluated first. An array is never copied that way.
    /// </summary>
    private List<PbExpression> Sequence(IReadOnlyList<IrExpr> operands) {
      var values = new List<PbExpression>();
      for (var index = 0; index < operands.Count; ++index) {
        var mark = this._out.Count;
        var value = this.Expression(operands[index]);
        if (this._out.Count > mark && index > 0) {
          var spills = new List<PbStatement>();
          for (var earlier = 0; earlier < values.Count; ++earlier) {
            if (this.IsHeld(values[earlier]) || operands[earlier].Type.IsArray)
              continue;

            var held = this.Hold(operands[earlier].Type);
            spills.Add(new PbAssign(new PbName(held), values[earlier]));
            values[earlier] = new PbName(held);
          }

          this._out.InsertRange(mark, spills);
        }

        values.Add(value);
      }

      return values;
    }

    /// <summary>A temporary whose value is set once.</summary>
    private string Hold(IrType type, string stem = "tmp") {
      var name = this.Temporary(type, stem);
      this._held.Add(name);
      return name;
    }

    /// <summary>A value kept in a new temporary of its type, whose store rounds or wraps it to that type.</summary>
    private PbName Kept(IrType type, PbExpression value) {
      var held = new PbName(this.Hold(type));
      this._out.Add(new PbAssign(held, value));
      return held;
    }

    /// <summary>
    /// The arguments of a call: an array, which PowerBASIC passes by reference, as the variable that
    /// holds it. Every array is a variable: the IR has no arrays of arrays, and the array a function
    /// returns is written into a temporary.
    /// </summary>
    private List<PbExpression> Arguments(IrCall call) => this.Passing(call.Function, call.Arguments, this.Sequence(call.Arguments), 0);

    /// <summary>
    /// A 64-bit value of one type where the other is wanted - a conversion between them, a <c>ulong</c>
    /// whose halves the helpers read from a <c>QUAD</c>, a <c>ulong</c> of a table joined from them - as the
    /// bits of that type: in a dialect with the <c>QWORD</c> through the helper that keeps them, because
    /// an assignment between the two converts the value; otherwise the value itself, both types being a
    /// <c>QUAD</c>.
    /// </summary>
    private PbExpression Reinterpreted(IrType from, IrType to, PbExpression value) {
      if (!profile.CarriesQword || !from.IsLong || !to.IsLong || from.IsEnum || to.IsEnum || from.IsSigned == to.IsSigned)
        return value;

      return this.CallHelper(to.IsSigned ? PowerBasicHelpers.AsQuad : PowerBasicHelpers.AsQword, value);
    }

    /// <summary>
    /// The string <c>null</c> is: a NUL, "null" and a NUL. A PowerBASIC string is a value that cannot be missing,
    /// so a string that may be <c>null</c> holds this one in its place. A text equals it only when it spells the same six
    /// bytes, which no text of the Cipher corpus does.
    /// </summary>
    private static PbCall NullText { get; } = Call("CHR$", new PbInteger(0), new PbInteger(110), new PbInteger(117), new PbInteger(108), new PbInteger(108), new PbInteger(0));

    /// <summary>
    /// Whether a string of the module may be <c>null</c>: some function makes one or tests for one. Only then
    /// do its strings start as <see cref="NullText"/> and do the operations check what they take.
    /// </summary>
    private bool _nullStrings;

    /// <summary>Whether a string may be <c>null</c>: any but a literal and the result of an operation, in a module that knows such strings.</summary>
    private bool MayBeNullText(IrExpr value) => this._nullStrings && value.Type.IsString && value is not (IrStrConst or IrIntrinsic);

    /// <summary>The text output writes of a string: nothing of <c>null</c>.</summary>
    private PbExpression Printed(IrExpr value) {
      var written = this.Expression(value);
      if (!this.MayBeNullText(value))
        return written;

      var held = this.Kept(IrType.String, written);
      this._out.Add(new PbIf([new(new PbBinary(held, "=", NullText), [new PbAssign(held, new PbString(""))])], null));
      return held;
    }

    private PbExpression Expression(IrExpr expression) {
      if (this.ArrayExpression(expression) is { } arrayValue)
        return arrayValue;
      if (this.ObjectExpression(expression) is { } objectValue)
        return objectValue;
      if (this.ListExpression(expression) is { } listValue)
        return listValue;
      if (this.FunctionExpression(expression) is { } functionValue)
        return functionValue;

      switch (expression) {
        case IrConst constant:
          return this.Literal(constant.Type, constant.Value);
        case IrStrConst text:
          return this.Text(text.Value);
        case IrNull { Type.IsString: true }:
          return NullText;
        case IrIsNull { Value.Type.IsString: true } test:
          return new PbBinary(this.Expression(test.Value), "=", NullText);
        case IrLocalRef reference when this.IsExceptionType(reference.Type):
          // The variable of a caught exception holds its message, which is all of it a reader may take.
          return this.Inexpressible("an exception as a value");
        case IrLocalRef reference:
          return new PbName(this.LocalName(reference.Local));
        case IrFieldLoad { Target: IrLocalRef { Local: var caught } target, Field: var field } when this.IsExceptionType(target.Type) && field == IrExceptionClass.Message:
          return new PbName(this.LocalName(caught));
        case IrFieldLoad { Target: IrNew { Type.ClassType: { } type } created, Field: var field } when this._classIds.ContainsKey(type) && field == IrExceptionClass.Message:
          return this.MessageOf(created.Constructor.Function, created.Arguments) is { } message ? this.Expression(message) : this.Text(IrExceptionClass.DefaultMessage(type));
        case IrGlobalRef global:
          return new PbName(this._globals[global.Global.Name]);
        case IrConstRef { Constant: { Type.IsArray: false } scalar }:
          return scalar.Type.IsString ? this.Text(scalar.Strings[0]) : this.Literal(scalar.Type, scalar.Values[0]);
        case IrConstRef constant:
          return new PbName(this._constants[constant.Constant.Name]);
        case IrUnary unary:
          return this.Unary(unary);
        case IrBinary binary:
          return this.Binary(binary);
        case IrConvert convert:
          return this.Convert(convert);
        case IrConditional conditional:
          return this.Conditional(conditional);
        case IrArrayLoad load:
          var loaded = this.Sequence([load.Array, load.Index]);
          return new PbCall(loaded[0], [loaded[1]]);
        case IrArrayLength { Array: IrConstRef table }:
          return new PbInteger(table.Constant.Type.Element!.IsString ? table.Constant.Strings.Count : table.Constant.Values.Count);
        case IrArrayLength length:
          return new PbBinary(new PbCall(new PbName("UBOUND"), [this.Expression(length.Array)]), "+", new PbInteger(1));
        case IrNewArray created:
          var fresh = new PbName(this.Temporary(created.Type, "made"));
          this.ArrayStore(fresh, created.Type, created);
          return fresh;
        case IrCall call when this.ReturnsArray(call.Function):
          var into = new PbName(this.Temporary(call.Type, "made"));
          this.CallInto(into, call.Type, call);
          return into;
        case IrCall call:
          var arguments = this.Arguments(call);
          var name = this.FunctionName(call.Function);
          return arguments.Count == 0 ? new PbName(name) : new PbCall(new PbName(name), arguments);
        case IrStep step:
          return this.Step(step, true);
        case IrIntrinsic intrinsic:
          return this.Intrinsic(intrinsic);
        case IrBind bind when !bind.Local.Type.IsArray:
          // An assignment as a value - an operand a pass evaluates once and reads twice - is the
          // assignment before the expression and the variable in it.
          this.Assign(bind.Local, bind.Value);
          return new PbName(this.LocalName(bind.Local));
        case IrInvoke { Callee: IrLambda { Parameters.Count: 0 } lambda, Arguments.Count: 0 } when IsInPlace(lambda):
          return this.InPlace(lambda);
        case IrHost { Op: IrHostOp.Random }:
          return new PbName(this.Helper(PowerBasicHelpers.Random));
        case IrHost { Op: IrHostOp.MonotonicClock }:
          return new PbName(this.Helper(PowerBasicHelpers.MonotonicClock));
        case IrHost { Op: IrHostOp.WallClock }:
          return new PbName(this.Helper(PowerBasicHelpers.WallClock));
        case IrThrowExpression thrown when this.StorageOf(thrown.Type) is not null:
          this.Throw(thrown.Exception);
          return thrown.Type.IsString ? new PbString("") : this.Literal(thrown.Type, 0);
        case IrCollection collection:
          return this.Inexpressible("the list operation " + collection.Op + " on " + collection.Type);
        default:
          return this.Inexpressible(expression.GetType().Name[2..]);
      }
    }

    /// <summary>
    /// Whether a lambda can be written where it is called: it takes nothing - what it captures are the
    /// variables of the procedure, which it names as they are - and its body is straight-line
    /// statements ending in the return of a value, as the step of a 64-bit variable whose value is
    /// used becomes (<c>WideIntegerLibrary</c>).
    /// </summary>
    private static bool IsInPlace(IrLambda lambda)
      => lambda.Body.Statements.Count > 0 && lambda.Body.Statements[^1] is IrReturn { Value: not null }
        && lambda.Body.Statements.SkipLast(1).All(statement => statement is IrDeclare or IrAssign or IrGlobalAssign or IrStore);

    /// <summary>A lambda called in place: its variables as temporaries of the procedure, its statements before the expression, the value it returns.</summary>
    private PbExpression InPlace(IrLambda lambda) {
      foreach (var local in lambda.Locals)
        this._locals[local] = this.Temporary(local.Type, PowerBasicNaming.Valid(local.Name, "value"));
      foreach (var statement in lambda.Body.Statements.SkipLast(1))
        this.Statement(statement, false);
      return this.Expression(((IrReturn)lambda.Body.Statements[^1]).Value!);
    }

    #region Literals

    /// <summary>A constant of a type, as the value PowerBASIC carries it in.</summary>
    private PbExpression Literal(IrType type, long value) {
      switch (type.Kind) {
        case IrTypeKind.Bool:
          return new PbInteger(value != 0 ? -1 : 0);
        case IrTypeKind.I8 or IrTypeKind.I16 or IrTypeKind.U8 or IrTypeKind.U16:
          return new PbInteger(value);
        case IrTypeKind.I32:
          // The smallest LONG has no decimal literal: the digits of its magnitude are no LONG.
          return (int)value == int.MinValue ? new PbInteger(int.MinValue) { Hex = true, Suffix = "&" } : new PbInteger((int)value);
        case IrTypeKind.U32:
          return new PbInteger((uint)value) { Suffix = (uint)value > int.MaxValue ? "???" : "" };
        case IrTypeKind.I64 or IrTypeKind.U64:
          // A QUAD takes a LONG as it is and any other QUAD as a decimal QUAD literal. The smallest QUAD
          // has none (its magnitude is no QUAD), and a ulong past it none either: those are joined from
          // their halves, which a QWORD takes with every bit.
          // Where the dialect has the QWORD, a ulong past the largest QUAD is its decimal QWORD literal.
          if (type.Kind == IrTypeKind.U64 && value < 0 && profile.CarriesQword)
            return new PbInteger(value) { Unsigned = true };
          if (value is >= int.MinValue and <= int.MaxValue)
            return this.Literal(IrType.I32, value);
          return value != long.MinValue && (type.Kind == IrTypeKind.I64 || value > 0) ? new PbInteger(value) { Suffix = "&&" }
            : this.CallHelper(PowerBasicHelpers.Join64, this.Literal(IrType.U32, (long)((ulong)value >> 32)), this.Literal(IrType.U32, (uint)value));
        case IrTypeKind.F32 or IrTypeKind.F64:
          var number = type.Kind == IrTypeKind.F32 ? BitConverter.Int32BitsToSingle((int)value) : BitConverter.Int64BitsToDouble(value);
          if (double.IsFinite(number))
            return new PbFloat(number, type.Kind == IrTypeKind.F32);

          // No literal spells an infinity or a NaN: its bytes do, read back by CVS or CVD.
          var bytes = type.Kind == IrTypeKind.F32 ? BitConverter.GetBytes((int)value) : BitConverter.GetBytes(value);
          return Call(type.Kind == IrTypeKind.F32 ? "CVS" : "CVD", Call("CHR$", [.. bytes.Select(octet => (PbExpression)new PbInteger(octet))]));
        default:
          this.TypeName(type);
          return new PbInteger(0);
      }
    }

    /// <summary>
    /// A string as a literal, every character outside printable ASCII and the quotation mark, which a
    /// PowerBASIC literal cannot hold, as <c>CHR$(n)</c> joined with <c>+</c>; a code unit above 255,
    /// which a PowerBASIC string has no character of, is refused.
    /// </summary>
    private PbExpression Text(string value) {
      PbExpression? result = null;
      var run = new StringBuilder();
      void Append(PbExpression part) => result = result is null ? part : new PbBinary(result, "+", part);
      foreach (var c in value) {
        if (c is >= ' ' and <= '~' && c != '"') {
          run.Append(c);
          continue;
        }

        if (c > 255)
          return this.Inexpressible("a string with a character above code 255");

        if (run.Length > 0) {
          Append(new PbString(run.ToString()));
          run.Clear();
        }

        Append(new PbCall(new PbName("CHR$"), [new PbInteger(c)]));
      }

      if (run.Length > 0 || result is null)
        Append(new PbString(run.ToString()));
      return result!;
    }

    #endregion

    #region Operators

    /// <summary>The wrapping helper of an integer type, which reduces an exact value to the type.</summary>
    private static string WrapHelper(IrType type) => type.Kind switch {
      IrTypeKind.I32 => PowerBasicHelpers.Wrap32,
      IrTypeKind.U32 => PowerBasicHelpers.WrapU32,
      IrTypeKind.I16 => PowerBasicHelpers.Wrap16,
      IrTypeKind.U16 => PowerBasicHelpers.WrapU16,
      IrTypeKind.I8 => PowerBasicHelpers.Wrap8,
      _ => PowerBasicHelpers.WrapU8
    };

    /// <summary>The checking helper of an integer type, which raises error 6 for an exact value outside it.</summary>
    private static string CheckHelper(IrType type) => type.Kind switch {
      IrTypeKind.I32 => PowerBasicHelpers.Check32,
      IrTypeKind.U32 => PowerBasicHelpers.CheckU32,
      IrTypeKind.I16 => PowerBasicHelpers.Check16,
      IrTypeKind.U16 => PowerBasicHelpers.CheckU16,
      IrTypeKind.I8 => PowerBasicHelpers.Check8,
      _ => PowerBasicHelpers.CheckU8
    };

    /// <summary>Whether a type is one of the integers the backend computes with: 8 to 32 bits.</summary>
    private static bool IsInteger(IrType type) => type.Kind is IrTypeKind.U8 or IrTypeKind.I8 or IrTypeKind.U16 or IrTypeKind.I16 or IrTypeKind.I32 or IrTypeKind.U32;

    /// <summary>Whether a type is narrower than 32 bits, so that its exact products fit 32 bits once widened to <c>LONG</c>.</summary>
    private static bool IsNarrow(IrType type) => type.Kind is IrTypeKind.U8 or IrTypeKind.I8 or IrTypeKind.U16 or IrTypeKind.I16;

    private PbExpression Unary(IrUnary unary) {
      var type = unary.Operand.Type;
      var operand = this.Expression(unary.Operand);
      switch (unary.Op) {
        case IrUnaryOp.LogicalNot:
          return new PbUnary("NOT", operand);
        case IrUnaryOp.BitNot when type.IsWord || type.IsLong:
          return new PbUnary("NOT", operand);
        case IrUnaryOp.Negate when type.IsFloat:
          return Negative(operand);
        case IrUnaryOp.Negate when type.Kind == IrTypeKind.I32:
          return this.CallHelper(PowerBasicHelpers.Wrap32, new PbUnary("-", operand));
        case IrUnaryOp.NegateChecked when type.Kind == IrTypeKind.I32:
          return this.CallHelper(PowerBasicHelpers.Check32, new PbUnary("-", operand));
        default:
          return this.Inexpressible($"{unary.Op} of {type}");
      }
    }

    /// <summary>The negation of a written expression, folded into a literal.</summary>
    private static PbExpression Negative(PbExpression operand) => operand switch {
      PbFloat number => number with { Value = -number.Value },
      _ => new PbUnary("-", operand)
    };

    private static string? Comparison(IrBinaryOp op) => op switch {
      IrBinaryOp.Equal => "=",
      IrBinaryOp.NotEqual => "<>",
      IrBinaryOp.Less => "<",
      IrBinaryOp.LessOrEqual => "<=",
      IrBinaryOp.Greater => ">",
      IrBinaryOp.GreaterOrEqual => ">=",
      _ => null
    };

    private static string? Arithmetic(IrBinaryOp op) => op switch {
      IrBinaryOp.Add or IrBinaryOp.AddChecked => "+",
      IrBinaryOp.Subtract or IrBinaryOp.SubtractChecked => "-",
      IrBinaryOp.Multiply or IrBinaryOp.MultiplyChecked => "*",
      _ => null
    };

    /// <summary>
    /// The value an assignment can store as it is, because the store itself gives the IR's result: a
    /// floating-point sum, difference, product or quotient (the store rounds the x87's result to the
    /// type, or the <c>DOUBLE</c> helper rounds it once, <see cref="FloatArithmetic"/>), and a wrapping
    /// sum or difference of two 32-bit variables or literals (the store wraps it);
    /// <see langword="null"/> for any other value.
    /// </summary>
    private PbExpression? Direct(IrType type, IrExpr value) {
      if (value is not IrBinary binary || binary.Left.Type.Kind != type.Kind || type.Kind != binary.Type.Kind)
        return null;

      if (type.IsFloat && binary.Op is IrBinaryOp.Add or IrBinaryOp.Subtract or IrBinaryOp.Multiply or IrBinaryOp.Divide) {
        var operands = this.Sequence([binary.Left, binary.Right]);
        return this.FloatArithmetic(binary, operands[0], operands[1]);
      }

      if (type.Kind is IrTypeKind.I32 or IrTypeKind.U32 && binary.Op is IrBinaryOp.Add or IrBinaryOp.Subtract && Plain(binary.Left) && Plain(binary.Right)) {
        var operands = this.Sequence([binary.Left, binary.Right]);
        return new PbBinary(operands[0], Arithmetic(binary.Op)!, operands[1]);
      }

      return null;
    }

    /// <summary>Whether an operand is a variable or a constant, which PowerBASIC reads in its own type.</summary>
    private static bool Plain(IrExpr operand) => operand is IrLocalRef { Local.Type.IsArray: false } or IrGlobalRef or IrConst;

    private PbExpression Binary(IrBinary binary) {
      if (binary.Op is IrBinaryOp.LogicalAnd or IrBinaryOp.LogicalOr)
        return this.ShortCircuit(binary);

      var type = binary.Left.Type;
      if (type.Representation == IrType.Bool) {
        var truths = this.Sequence([binary.Left, binary.Right]);
        return new PbBinary(truths[0], binary.Op == IrBinaryOp.Equal ? "=" : "<>", truths[1]);
      }

      if (type.IsFloat)
        return this.FloatBinary(binary);
      if (type.IsWord)
        return this.IntegerBinary(binary);
      if (type.IsLong && WritesLong(binary, profile))
        return this.LongBinary(binary);

      return this.Inexpressible($"{binary.Op} of {type}");
    }

    /// <summary>A floating-point operation: a comparison as it is, an arithmetic result kept in a temporary of its type, which rounds it.</summary>
    private PbExpression FloatBinary(IrBinary binary) {
      var type = binary.Left.Type;
      var operands = this.Sequence([binary.Left, binary.Right]);
      if (Comparison(binary.Op) is { } comparison)
        return NeverNaN(binary.Left) && NeverNaN(binary.Right)
          ? new PbBinary(operands[0], comparison, operands[1])
          : this.Unordered(binary.Op, operands[0], operands[1]);

      if (binary.Op == IrBinaryOp.Remainder)
        return this.Kept(type, this.CallHelper(PowerBasicHelpers.RemainderFloat, operands[0], operands[1]));

      if (binary.Op != IrBinaryOp.Divide && Arithmetic(binary.Op) is null)
        return this.Inexpressible($"{binary.Op} of {type}");

      var arithmetic = this.FloatArithmetic(binary, operands[0], operands[1]);
      return arithmetic is PbCall ? arithmetic : this.Kept(type, arithmetic);
    }

    /// <summary>
    /// A float sum, difference, product or quotient. The x87 rounds a <c>DOUBLE</c> result to its 64-bit
    /// significand first and to the double on the store, and where the first rounding lands on a tie
    /// between two doubles the second goes to even, one ulp from IEEE 754's result (#2466); so a
    /// <c>DOUBLE</c> operation is a helper that rounds once. A product or quotient of a power of two is
    /// exact in 64 bits and rounded once by the store, as is every <c>SINGLE</c> result: the 64-bit
    /// significand holds more than twice its 24 bits and two more, where rounding twice is innocuous.
    /// </summary>
    private PbExpression FloatArithmetic(IrBinary binary, PbExpression left, PbExpression right) {
      var symbol = binary.Op == IrBinaryOp.Divide ? "/" : Arithmetic(binary.Op)!;
      var scaling = symbol == "/" && PowerOfTwo(binary.Right) || symbol == "*" && (PowerOfTwo(binary.Left) || PowerOfTwo(binary.Right));
      if (binary.Left.Type.Kind != IrTypeKind.F64 || scaling || this.Exact(binary))
        return new PbBinary(left, symbol, right);

      return this.CallHelper(symbol switch {
        "+" => PowerBasicHelpers.AddDouble,
        "-" => PowerBasicHelpers.SubtractDouble,
        "*" => PowerBasicHelpers.MultiplyDouble,
        _ => PowerBasicHelpers.DivideDouble
      }, left, right);
    }

    /// <summary>The floating-point facts of the function being written, or <see langword="null"/> outside one.</summary>
    private FloatDomainAnalysis? _floats;

    /// <summary>The point of the statement being written, or <see langword="null"/> where no point says what holds: a loop's head, the module's initializer.</summary>
    private ProgramPoint? _point;

    /// <summary>The largest integer every smaller one of which a double holds exactly, 2^53.</summary>
    private const double ExactIntegers = 9007199254740992.0;

    /// <summary>
    /// Whether a sum, difference or product of doubles is exact, so that neither the x87's rounding nor
    /// the store's changes it and the operator gives IEEE 754's result: both operands are proven finite
    /// integers, each within 2^52 for a sum or a difference, their magnitudes' product within 2^53 for a
    /// product. A quotient is never proven exact. The facts are those before the statement, so an operand
    /// is taken only where nothing of the statement writes what it reads.
    /// </summary>
    private bool Exact(IrBinary binary) {
      if (this._floats is not { } floats || this._point is not { } point || binary.Op is not (IrBinaryOp.Add or IrBinaryOp.Subtract or IrBinaryOp.Multiply))
        return false;

      var statement = point.Block.Statements[point.Index];
      var written = IrTree.Expressions(statement).SelectMany(TreeDataflow<FloatFact>.Writes).ToHashSet();
      if (IrTree.Nodes(binary).OfType<IrLocalRef>().Any(reference => written.Contains(reference.Local)))
        return false;

      double left, right;
      try {
        if (Magnitude(floats.At(binary.Left, point)) is not { } l || Magnitude(floats.At(binary.Right, point)) is not { } r)
          return false;
        (left, right) = (l, r);
      } catch (ArgumentException) {
        return false;
      } catch (FactUnavailableException) {
        return false;
      }

      return binary.Op == IrBinaryOp.Multiply ? left * right <= ExactIntegers : left <= ExactIntegers / 2 && right <= ExactIntegers / 2;
    }

    /// <summary>The largest magnitude of a value proven a finite integer within a bounded interval; otherwise <see langword="null"/>.</summary>
    private static double? Magnitude(FloatFact fact)
      => fact is { IsFinite: true, Integral: true, Min: { } min, Max: { } max } && fact.HasNumbers ? Math.Max(Math.Abs(min), Math.Abs(max)) : null;

    /// <summary>Whether an operand is a <c>DOUBLE</c> constant that is a normal power of two, positive or negative.</summary>
    private static bool PowerOfTwo(IrExpr value) => value is IrConst { Type.Kind: IrTypeKind.F64 } constant
      && (constant.Value & 0xFFFFFFFFFFFFFL) == 0 && ((constant.Value >> 52) & 0x7FF) is > 0 and < 0x7FF;

    /// <summary>
    /// A comparison of floats that may be NaNs, through the helpers that answer as IEEE 754 does: every
    /// ordered comparison with a NaN false and <c>&lt;&gt;</c> true. PowerBASIC compares a NaN as a
    /// number - genuine PBC 3.50 and PB-Compiler alike, if not with the same answers - so the operators
    /// cannot be written as they are. <c>&gt;</c> and <c>&gt;=</c> are the helpers of the swapped operands.
    /// </summary>
    private PbExpression Unordered(IrBinaryOp op, PbExpression left, PbExpression right) => op switch {
      IrBinaryOp.Less => this.CallHelper(PowerBasicHelpers.LessFloat, left, right),
      IrBinaryOp.LessOrEqual => this.CallHelper(PowerBasicHelpers.LessOrEqualFloat, left, right),
      IrBinaryOp.Greater => this.CallHelper(PowerBasicHelpers.LessFloat, right, left),
      IrBinaryOp.GreaterOrEqual => this.CallHelper(PowerBasicHelpers.LessOrEqualFloat, right, left),
      IrBinaryOp.Equal => this.CallHelper(PowerBasicHelpers.EqualFloat, left, right),
      _ => new PbUnary("NOT", this.CallHelper(PowerBasicHelpers.EqualFloat, left, right))
    };

    /// <summary>Whether a float operand cannot be a NaN: a constant that is a number, or an integer converted.</summary>
    private static bool NeverNaN(IrExpr value) => value switch {
      IrConst { Type.Kind: IrTypeKind.F64 } constant => !double.IsNaN(BitConverter.Int64BitsToDouble(constant.Value)),
      IrConst { Type.Kind: IrTypeKind.F32 } constant => !float.IsNaN(BitConverter.Int32BitsToSingle(unchecked((int)constant.Value))),
      IrConvert { Operand.Type.IsFloat: false } => true,
      _ => false
    };

    /// <summary>
    /// An operation on 64-bit integers that PowerBASIC computes exactly (<see cref="WritesLong"/>): its
    /// comparison and bitwise operators, and the arithmetic of a <c>QWORD</c>, which wraps.
    /// </summary>
    private PbExpression LongBinary(IrBinary binary) {
      var operands = this.Sequence([binary.Left, binary.Right]);
      var (left, right) = (operands[0], operands[1]);
      if (Comparison(binary.Op) is { } comparison)
        return new PbBinary(left, comparison, right);

      return new PbBinary(left, binary.Op switch {
        IrBinaryOp.And => "AND",
        IrBinaryOp.Or => "OR",
        IrBinaryOp.Xor => "XOR",
        IrBinaryOp.Divide => "\\",
        IrBinaryOp.Remainder => "MOD",
        _ => Arithmetic(binary.Op)!
      }, right);
    }

    /// <summary>
    /// An operation on 32-bit integers, the only ones the IR computes with: the narrow ones are widened
    /// first. A comparison and a bitwise operator are PowerBASIC's own; a sum, difference or product is
    /// computed exactly (a product by halves) and reduced to the type by its wrapping helper or checked
    /// by its checking helper; a quotient and a remainder are <c>\</c> and <c>MOD</c>, with the overflow
    /// of the smallest value by -1 a helper; a shift moves the bits of a temporary of the type.
    /// </summary>
    private PbExpression IntegerBinary(IrBinary binary) {
      var type = binary.Left.Type;
      var operands = this.Sequence([binary.Left, binary.Right]);
      var (left, right) = (operands[0], operands[1]);
      if (Comparison(binary.Op) is { } comparison)
        return new PbBinary(left, comparison, right);

      switch (binary.Op) {
        case IrBinaryOp.And:
          return new PbBinary(left, "AND", right);
        case IrBinaryOp.Or:
          return new PbBinary(left, "OR", right);
        case IrBinaryOp.Xor:
          return new PbBinary(left, "XOR", right);
        case IrBinaryOp.Add or IrBinaryOp.Subtract:
          return this.CallHelper(WrapHelper(type), new PbBinary(left, Arithmetic(binary.Op)!, right));
        case IrBinaryOp.AddChecked or IrBinaryOp.SubtractChecked or IrBinaryOp.MultiplyChecked:
          return this.CallHelper(CheckHelper(type), new PbBinary(left, Arithmetic(binary.Op)!, right));
        case IrBinaryOp.Multiply:
          return this.CallHelper(type.Kind == IrTypeKind.I32 ? PowerBasicHelpers.Multiply32 : PowerBasicHelpers.MultiplyU32, left, right);
        case IrBinaryOp.Divide or IrBinaryOp.Remainder when type.Kind == IrTypeKind.I32 && !(right is PbInteger { Value: not -1 }):
          return this.CallHelper(binary.Op == IrBinaryOp.Divide ? PowerBasicHelpers.Divide32 : PowerBasicHelpers.Remainder32, left, right);
        case IrBinaryOp.Divide:
          return new PbBinary(left, "\\", right);
        case IrBinaryOp.Remainder:
          return new PbBinary(left, "MOD", right);
        default:
          return this.Shift(binary.Op, type, left, right);
      }
    }

    /// <summary>
    /// A shift of 32 bits by the low five bits of the count: <c>SHIFT LEFT</c> and <c>SHIFT RIGHT</c>
    /// of a temporary, both of which move zeros in; the logical shift of an <c>i32</c> through a
    /// <c>DWORD</c>, the arithmetic one through its helper.
    /// </summary>
    private PbExpression Shift(IrBinaryOp op, IrType type, PbExpression value, PbExpression count) {
      PbExpression masked = count is PbInteger literal ? literal with { Value = literal.Value & 31 } : new PbBinary(count, "AND", new PbInteger(31));
      if (op == IrBinaryOp.ShiftRight && type.Kind == IrTypeKind.I32)
        return this.CallHelper(PowerBasicHelpers.ShiftRight32, value, masked);

      var logical = op == IrBinaryOp.ShiftRightLogical && type.Kind == IrTypeKind.I32;
      var bits = this.Kept(logical ? IrType.U32 : type, value);
      this._out.Add(new PbShift(op == IrBinaryOp.ShiftLeft, bits, masked));
      return logical ? this.Kept(type, bits) : bits;
    }

    /// <summary>
    /// <c>&amp;&amp;</c> and <c>||</c>: PowerBASIC's <c>AND</c> and <c>OR</c> of the truth values -1 and
    /// 0 where the right operand can neither trap nor change anything; otherwise a temporary the right
    /// operand is evaluated into only when the left one does not decide.
    /// </summary>
    private PbExpression ShortCircuit(IrBinary binary) {
      var and = binary.Op == IrBinaryOp.LogicalAnd;
      var left = this.Expression(binary.Left);
      if (Pure(binary.Right)) {
        var right = this.Expression(binary.Right);
        return new PbBinary(left, and ? "AND" : "OR", right);
      }

      var held = this.Temporary(IrType.Bool, "test");
      this._out.Add(new PbAssign(new PbName(held), left));
      var (statements, value) = this.Isolated(binary.Right);
      statements.Add(new PbAssign(new PbName(held), value));
      var condition = and ? (PbExpression)new PbName(held) : new PbUnary("NOT", new PbName(held));
      this._out.Add(new PbIf([new(condition, statements)], null));
      return new PbName(held);
    }

    /// <summary>A string read twice: a name or a literal as it is, anything else held in a temporary first.</summary>
    private PbExpression Once(PbExpression text) => text is PbName or PbString ? text : this.Kept(IrType.String, text);

    /// <summary><c>c ? a : b</c>: an <c>IF</c> that assigns a temporary.</summary>
    private PbExpression Conditional(IrConditional conditional) {
      var type = conditional.Type;
      var condition = this.Expression(conditional.Condition);
      var held = this.Temporary(type, "choice");
      var whenTrue = new List<PbStatement>();
      this.Into(whenTrue, () => this.Store(new PbName(held), type, conditional.WhenTrue));
      var whenFalse = new List<PbStatement>();
      this.Into(whenFalse, () => this.Store(new PbName(held), type, conditional.WhenFalse));
      this._out.Add(new PbIf([new(condition, whenTrue)], whenFalse));
      return new PbName(held);
    }

    #endregion

    #region Conversions

    private static PbCall Call(string function, params PbExpression[] arguments) => new(new PbName(function), arguments);

    /// <summary>
    /// A conversion between numeric types: a value that fits is the value; between integers one that
    /// does not wraps or traps through the helper of the target; a float to an integer is truncated
    /// and saturated or checked; an integer to a float is kept in a temporary of the float type, which
    /// rounds it.
    /// </summary>
    private PbExpression Convert(IrConvert convert) {
      var from = convert.Operand.Type;
      var to = convert.Type;
      var value = this.Expression(convert.Operand);
      if (from.Kind == to.Kind)
        return value;

      // A DOUBLE holds every value of a narrower type; a SINGLE is a store that rounds.
      if (to.IsFloat && (IsInteger(from) || from.IsFloat))
        return to.Kind == IrTypeKind.F64 ? value : this.Kept(to, value);
      if (from.IsFloat && IsInteger(to))
        return this.FromFloat(to, value, convert.Contract);
      // The two 64-bit types share their bits; the narrower integer of a 64-bit one is its low half, wrapped further down.
      if (from.IsLong && to.IsLong)
        return this.Reinterpreted(from, to, value);
      if (from.IsLong && IsInteger(to)) {
        var low = this.CallHelper(PowerBasicHelpers.Low64, this.Reinterpreted(from, IrType.I64, value));
        return to.Kind == IrTypeKind.U32 ? low : this.CallHelper(WrapHelper(to), low);
      }

      // A narrower integer widened to a QUAD or QWORD that holds it is a variable of that type, so
      // that the operation it goes into works at 64 bits: two DWORD operands would multiply at 32.
      if (IsInteger(from) && to.IsLong && WritesLong(convert, profile))
        return value is PbInteger ? value : this.Kept(to, value);
      if (!IsInteger(from) || !IsInteger(to))
        return this.Inexpressible($"the conversion of {from} to {to}");

      var fits = IrOperators.Minimum(to) <= IrOperators.Minimum(from) && IrOperators.Maximum(from) <= IrOperators.Maximum(to);
      if (fits && IsNarrow(from) && value is not PbInteger) {
        // A narrow value keeps its PowerBASIC type, which NOT and the arithmetic of the wider type would take as
        // their width: a LONG is CLNG of it, a DWORD a variable of that type.
        return to.Kind switch {
          IrTypeKind.I32 => new PbCall(new PbName("CLNG"), [value]),
          IrTypeKind.U32 => this.Kept(to, value),
          _ => value
        };
      }

      if (fits)
        return value;

      return this.CallHelper(convert.Contract == IrConversion.Trap ? CheckHelper(to) : WrapHelper(to), value);
    }

    /// <summary>A float truncated toward zero: saturated to the type's range (a NaN 0), or checked against it.</summary>
    private PbExpression FromFloat(IrType to, PbExpression value, IrConversion contract) {
      var lowest = new PbFloat((double)IrOperators.Minimum(to), false);
      var highest = new PbFloat((double)IrOperators.Maximum(to), false);
      var helper = contract == IrConversion.Trap ? PowerBasicHelpers.CheckFloat : PowerBasicHelpers.Saturate;
      return this.Kept(to, this.CallHelper(helper, value, lowest, highest));
    }

    #endregion

    #region Intrinsics

    private PbExpression Intrinsic(IrIntrinsic intrinsic) {
      var op = intrinsic.Op;
      if (op == IrIntrinsicOp.ArrayOf) {
        var made = new PbName(this.Temporary(intrinsic.Type, "elements"));
        this.ArrayStore(made, intrinsic.Type, intrinsic);
        return made;
      }

      var arguments = this.Sequence(intrinsic.Arguments);
      // Equality takes null; any other operation on a string that is null traps.
      if (op != IrIntrinsicOp.StrEquals)
        arguments = [.. arguments.Select((argument, index) => this.MayBeNullText(intrinsic.Arguments[index]) ? this.CallHelper(PowerBasicHelpers.NotNullText, argument) : argument)];

      var first = intrinsic.Arguments.Count > 0 ? intrinsic.Arguments[0].Type : IrType.Void;
      if (first.IsFloat) {
        PbExpression Rounded(PbExpression result) => this.Kept(first, result);
        switch (op) {
          case IrIntrinsicOp.Sqrt:
            return Rounded(Call("SQR", arguments[0]));
          case IrIntrinsicOp.Abs:
            return Call("ABS", arguments[0]);
          case IrIntrinsicOp.Floor:
            return Rounded(Call("INT", arguments[0]));
          case IrIntrinsicOp.Truncate:
            return Rounded(Call("FIX", arguments[0]));
          case IrIntrinsicOp.Ceiling:
            return Rounded(new PbUnary("-", Call("INT", new PbUnary("-", arguments[0]))));
          case IrIntrinsicOp.Min:
            return Rounded(this.CallHelper(PowerBasicHelpers.MinFloat, arguments[0], arguments[1]));
          case IrIntrinsicOp.Max:
            return Rounded(this.CallHelper(PowerBasicHelpers.MaxFloat, arguments[0], arguments[1]));
          case IrIntrinsicOp.Sign:
            return this.CallHelper(PowerBasicHelpers.SignFloat, arguments[0]);
          case IrIntrinsicOp.RoundEven:
            return Rounded(this.CallHelper(PowerBasicHelpers.RoundEven, arguments[0]));
          case IrIntrinsicOp.RoundAway:
            return Rounded(this.CallHelper(PowerBasicHelpers.RoundAway, arguments[0]));
          case IrIntrinsicOp.FloatBits when first.Kind == IrTypeKind.F32:
            return Call("CVL", Call("MKS$", arguments[0]));
          case IrIntrinsicOp.FloatBits:
            return this.CallHelper(PowerBasicHelpers.DoubleBits, arguments[0]);
          case IrIntrinsicOp.ToInt32:
            return this.CallHelper(PowerBasicHelpers.ToInt32, arguments[0]);
          case IrIntrinsicOp.FormatEcma when first.Kind == IrTypeKind.F64:
            return this.CallHelper(PowerBasicHelpers.FormatDouble, arguments[0]);
          case IrIntrinsicOp.ToUint32:
            return this.CallHelper(PowerBasicHelpers.ToUint32, arguments[0]);
        }
      }

      if (op is IrIntrinsicOp.Min or IrIntrinsicOp.Max && first.IsInteger && !first.IsLong) {
        // The first held, replaced by the second when that one lies beyond it.
        var chosen = this.Kept(first, arguments[0]);
        var other = arguments[1] is PbName or PbInteger ? arguments[1] : this.Kept(first, arguments[1]);
        var beyond = new PbBinary(other, op == IrIntrinsicOp.Min ? "<" : ">", chosen);
        this._out.Add(new PbIf([new(beyond, [new PbAssign(chosen, other)])], null));
        return chosen;
      }

      if (op == IrIntrinsicOp.BitsFloat) {
        if (intrinsic.Type.Kind == IrTypeKind.F64)
          return this.CallHelper(PowerBasicHelpers.BitsDouble, arguments[0]);

        return Call("CVS", Call("MKL$", arguments[0]));
      }

      switch (op) {
        case IrIntrinsicOp.HighWord:
          return this.CallHelper(PowerBasicHelpers.High64, arguments[0]);
        case IrIntrinsicOp.JoinWords:
          return this.CallHelper(PowerBasicHelpers.Join64, arguments[0], arguments[1]);
        case IrIntrinsicOp.StrConcat:
          return arguments.Aggregate((left, right) => new PbBinary(left, "+", right));
        case IrIntrinsicOp.StrLength:
          return Call("LEN", arguments[0]);
        case IrIntrinsicOp.StrEquals:
          return new PbBinary(arguments[0], "=", arguments[1]);
        case IrIntrinsicOp.StrCompareOrdinal:
          // PowerBASIC orders strings by their bytes, a proper prefix first: -1 below, 1 above (#3743).
          // Where the second is held, its store would run before a variable that is the first is read.
          var low = arguments[1] is PbName or PbString || this.IsHeld(arguments[0]) ? this.Once(arguments[0]) : this.Kept(IrType.String, arguments[0]);
          var high = this.Once(arguments[1]);
          return new PbBinary(new PbBinary(low, "<", high), "-", new PbBinary(low, ">", high));
        case IrIntrinsicOp.StrCodeUnitAt:
          return this.CallHelper(PowerBasicHelpers.CodeUnitAt, arguments[0], arguments[1]);
        case IrIntrinsicOp.StrFromCodeUnit:
          return Call("CHR$", arguments[0]);
        case IrIntrinsicOp.StrSubstring when arguments.Count == 3:
          return this.CallHelper(PowerBasicHelpers.Substring, arguments[0], arguments[1], arguments[2]);
        case IrIntrinsicOp.StrSubstring:
          return this.CallHelper(PowerBasicHelpers.Substring, arguments[0], arguments[1], new PbBinary(Call("LEN", arguments[0]), "-", arguments[1]));
        case IrIntrinsicOp.FormatEcma when first.IsInteger && first.Kind != IrTypeKind.U64:
          // STR$ writes every digit of an integer and a space where the sign of one at or above zero would be.
          return Call("LTRIM$", Call("STR$", arguments[0]));
        case IrIntrinsicOp.StrIndexOf:
          var needle = intrinsic.Arguments[1].Type.IsString ? arguments[1] : Call("CHR$", arguments[1]);
          return this.CallHelper(PowerBasicHelpers.IndexOf, arguments[0], needle, arguments.Count == 3 ? arguments[2] : new PbInteger(0));
        case IrIntrinsicOp.RegexTest:
          return this.RegexTest(intrinsic, arguments[0]);
        case IrIntrinsicOp.ParseIntEcma:
          // Only a radix that ParseInt does not read needs the double arithmetic of ParseRadix.
          return intrinsic.Arguments.Count == 1 ? this.CallHelper(PowerBasicHelpers.ParseInt, arguments[0], new PbInteger(0))
            : this.CallHelper(intrinsic.Arguments[1] is IrConst { Value: 2L or 4L or 8L or 10L or 16L or 32L } ? PowerBasicHelpers.ParseInt : PowerBasicHelpers.ParseRadix, arguments[0], arguments[1]);
        default:
          return this.Inexpressible(op.ToString());
      }
    }

    #endregion

  }

}
