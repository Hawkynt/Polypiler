using Polypiler.Core.Backends.JavaScript.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.JavaScript;

public static partial class JavaScriptEmitter {

  private sealed partial class Writer {

    /// <summary>
    /// A string operation. A JavaScript string is a sequence of UTF-16 code units, searched, compared
    /// and cut by code unit, so most operations are the method of the same meaning; a code unit is a
    /// number and becomes a string with <c>String.fromCharCode</c> where a method takes a string. Where
    /// the IR traps and JavaScript would clamp or return a NaN or <c>undefined</c> - an index or range
    /// outside the string, a negative count, an empty needle to replace - a helper checks first; what
    /// a level lacks is a helper written with what ECMAScript 5 has.
    /// </summary>
    private (JsExpression Node, bool Atomic) StringOperation(IrIntrinsic intrinsic) {
      var arguments = intrinsic.Arguments;
      JsExpression Arg(int index) => this.Text(arguments[index]);
      JsExpression Target() => this.Operand(arguments[0]);
      JsCall Method(string name, params JsExpression[] values) {
        this.Native("." + name);
        return new JsCall(new JsMember(Target(), name), values);
      }

      switch (intrinsic.Op) {
        case IrIntrinsicOp.StrLength:
          return (new JsMember(Target(), "length"), true);
        case IrIntrinsicOp.StrConcat:
          var sum = this.Operand(arguments[0]);
          for (var index = 1; index < arguments.Count; ++index)
            sum = Infix(sum, "+", this.Operand(arguments[index]));

          return (sum, false);
        case IrIntrinsicOp.StrFromCodeUnit:
          return (this.Unit(arguments[0]), true);
        case IrIntrinsicOp.StrEquals:
          return (Infix(Target(), "===", this.Operand(arguments[1])), false);
        case IrIntrinsicOp.StrCompareOrdinal:
          // Relational comparison of two strings is ordinal by code unit (ECMA-262 §7.2.13); the library compares operands that are not read once.
          return (new JsConditional(Infix(Target(), "<", this.Operand(arguments[1])), Number("-1"),
            new JsConditional(Infix(Target(), ">", this.Operand(arguments[1])), Number("1"), Number("0"))), false);
        case IrIntrinsicOp.StrIndexOf:
          return (Method("indexOf", this.Needle(arguments[1])), true);
        case IrIntrinsicOp.StrLastIndexOf:
          return (Method("lastIndexOf", this.Needle(arguments[1])), true);
        case IrIntrinsicOp.StrStartsWith:
          return (Method("startsWith", this.Needle(arguments[1])), true);
        case IrIntrinsicOp.StrEndsWith:
          return (Method("endsWith", this.Needle(arguments[1])), true);
        case IrIntrinsicOp.StrContains:
          if (this.Native(".includes"))
            return (Method("includes", this.Needle(arguments[1])), true);

          return (Infix(Method("indexOf", this.Needle(arguments[1])), "!==", Number("-1")), false);
        case IrIntrinsicOp.StrReplaceAll:
          return this.ReplaceAll(intrinsic);
        case IrIntrinsicOp.StrReplaceFirst:
          // A replacement given as a string still has its patterns ($&, $1, …): every $ is written as $$, which stands for one.
          return (Method("replace", Arg(1), new JsString(((IrStrConst)arguments[2]).Value.Replace("$", "$$", System.StringComparison.Ordinal))), true);
        case IrIntrinsicOp.StrSplit:
          // split takes its limit through ToUint32, which makes a negative one larger than any number of parts.
          return arguments[2] is IrConst { Value: < 0 } ? (Method("split", this.Needle(arguments[1])), true) : (Method("split", this.Needle(arguments[1]), Arg(2)), true);
        case IrIntrinsicOp.StrJoin:
          this.Native(".join");
          return (new JsCall(new JsMember(this.Operand(arguments[1]), "join"), [Arg(0)]), true);
        case IrIntrinsicOp.StrTrim or IrIntrinsicOp.StrTrimStart or IrIntrinsicOp.StrTrimEnd:
          return (Method(intrinsic.Op switch { IrIntrinsicOp.StrTrim => "trim", IrIntrinsicOp.StrTrimStart => "trimStart", _ => "trimEnd" }), true);
        case IrIntrinsicOp.StrPadStart or IrIntrinsicOp.StrPadEnd:
          return (Method(intrinsic.Op == IrIntrinsicOp.StrPadStart ? "padStart" : "padEnd", Arg(1), Arg(2)), true);
        default:
          throw new System.InvalidOperationException($"'{intrinsic.Op}' is written by the helpers of the library; legalization replaces it.");
      }
    }

    /// <summary>
    /// An unchecked string operation (#1358), which only a helper of the library holds, right after its
    /// check: the method of ECMAScript as it is. A range is cut by its start and its end, which reads the
    /// start twice; a start that is no variable or constant is cut with <c>substr</c> instead.
    /// </summary>
    private (JsExpression Node, bool Atomic) UncheckedStringOperation(IrIntrinsic intrinsic) {
      var arguments = intrinsic.Arguments;
      JsExpression Target() => this.Operand(arguments[0]);
      JsCall Method(string name, params JsExpression[] values) {
        this.Native("." + name);
        return new JsCall(new JsMember(Target(), name), values);
      }

      switch (intrinsic.Op) {
        case IrIntrinsicOp.UnitAtUnchecked:
          return (Method("charCodeAt", this.Text(arguments[1])), true);
        case IrIntrinsicOp.SubstringUnchecked when Once(arguments[1]):
          return (Method("substring", this.Text(arguments[1]), Infix(this.Operand(arguments[1]), "+", this.Operand(arguments[2]))), true);
        case IrIntrinsicOp.SubstringUnchecked:
          return (Method("substr", this.Text(arguments[1]), this.Text(arguments[2])), true);
        default:
          return (Method("indexOf", this.Text(arguments[1]), this.Text(arguments[2])), true);
      }
    }

    /// <summary>A code unit as the string of it.</summary>
    private JsCall Unit(IrExpr unit) {
      this.Native("String.fromCharCode");
      return Invoke("String.fromCharCode", this.Text(unit));
    }

    /// <summary>A needle, separator or repeated value: a string as it is, a code unit as the string of it.</summary>
    private JsExpression Needle(IrExpr value) => value.Type.IsString ? this.Text(value) : this.Unit(value);

    /// <summary>Whether an operand can be read twice without being evaluated twice: a variable or a constant.</summary>
    private static bool Once(IrExpr value) => value is IrLocalRef or IrStrConst or IrConstRef;

    /// <summary>
    /// Every occurrence replaced. The parts between the occurrences joined by the replacement are the
    /// replacement of every occurrence, without the patterns <c>replace</c> gives <c>$</c>; ECMAScript
    /// 2021's <c>replaceAll</c> stands where needle and replacement are constants, its <c>$</c> written
    /// as <c>$$</c>. A needle that may be empty, on which the IR traps, goes through the helper.
    /// </summary>
    private (JsExpression Node, bool Atomic) ReplaceAll(IrIntrinsic intrinsic) {
      var (text, needle, replacement) = (intrinsic.Arguments[0], intrinsic.Arguments[1], intrinsic.Arguments[2]);
      if (needle is IrStrConst && replacement is IrStrConst constant && this._capabilities.Has(".replaceAll", this._profile))
        return (new JsCall(new JsMember(this.Operand(text), "replaceAll"), [this.Text(needle), new JsString(constant.Value.Replace("$", "$$", System.StringComparison.Ordinal))]), true);

      this.Native(".split");
      this.Native(".join");
      var parts = new JsCall(new JsMember(this.Operand(text), "split"), [this.Needle(needle)]);
      return (new JsCall(new JsMember(parts, "join"), [this.Needle(replacement)]), true);
    }

  }

}
