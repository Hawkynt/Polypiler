using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Polypiler.Core.Frontends.Kotlin.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.Kotlin.Lowering;

/// <summary>
/// <c>"…".format(args)</c>, <c>String.format(format, args)</c> and <c>String.format(Locale.ROOT, format, args)</c> of a
/// constant format (#2920), as <c>java.util.Formatter</c> writes it: <c>%s</c> of any value, <c>%c</c> of a
/// <c>Char</c>, <c>%x</c> and <c>%X</c> of a signed integer in the two's complement of its width, <c>%d</c> of one
/// with the flags <c>+</c> and <c>0</c>, each with a width and the flag <c>-</c>, and <c>%%</c>. <c>%d</c> writes
/// the digits of the locale, so it is in the subset only with <c>Locale.ROOT</c>, <c>Locale.US</c> or
/// <c>Locale.ENGLISH</c>; any other conversion, flag, precision or argument index, a format the program computes, an
/// argument of another type and a count of arguments other than the format's are refused.
/// </summary>
internal sealed partial class KotlinLowerer {

  #region Format

  /// <summary>A format specifier of the subset: its flags, its width, its conversion.</summary>
  private static readonly Regex _specifier = new(@"%(?<flags>[-0+]*)(?<width>[1-9][0-9]*)?(?<conversion>[sScdxX%])|%", RegexOptions.CultureInvariant);

  /// <summary>Whether a call is <c>String.format(…)</c> of the library, not of a class of the module.</summary>
  private bool IsStringFormat(KMember member)
    => member is { Name: "format", Safe: false, Receiver: KName { Name: "String" } } && this.Scope.Find("String") is null && this.TypeNamed("String") is null;

  /// <summary>Whether an argument names a locale whose digits and minus sign are ASCII's.</summary>
  private bool IsAsciiLocale(KExpression argument)
    => argument is KMember { Name: "ROOT" or "US" or "ENGLISH", Receiver: KName { Name: "Locale" } or KMember { Name: "Locale" } } member
      && (member.Receiver is not KName { Name: var owner } || this.Scope.Find(owner) is null && this.TypeNamed(owner) is null);

  /// <summary><c>String.format(…)</c>: a locale first or none, then the format and its arguments.</summary>
  private IrExpr StringFormat(KCall call) {
    var arguments = call.Arguments;
    var located = arguments.Count > 0 && arguments[0] is KMember { Name: var name } && name is "ROOT" or "US" or "ENGLISH" or "GERMAN" or "FRANCE" or "getDefault";
    if (located && !this.IsAsciiLocale(arguments[0]))
      throw Refuse(KotlinFrontend.Function, arguments[0], "String.format with a locale other than Locale.ROOT, Locale.US and Locale.ENGLISH is outside the imported subset");

    var start = located ? 1 : 0;
    if (arguments.Count <= start)
      throw Refuse(KotlinFrontend.Function, call, "String.format without a format is outside the imported subset");

    return this.Formatted(this.Value(this.Expression(arguments[start], IrType.String)), [.. arguments.Skip(start + 1)], located, call);
  }

  /// <summary>The text of a constant format with its arguments, the arguments evaluated once, in their order.</summary>
  private IrExpr Formatted(IrExpr format, IReadOnlyList<KExpression> arguments, bool ascii, KCall call) {
    if (format is not IrStrConst { Value: var pattern })
      throw Refuse(KotlinFrontend.Function, call, "format of a string the program computes is outside the imported subset: the format must be a constant");

    foreach (var argument in arguments)
      if (argument is KNamedArgument or KSpread)
        throw Refuse(KotlinFrontend.Function, argument, "format with a named or spread argument is outside the imported subset");

    var values = new List<IrExpr>();
    foreach (var argument in arguments) {
      var value = this.Expression(argument, null);
      values.Add(this.Held(this.Once(value, "argument"), this.IsChar(value)));
    }

    IrExpr? text = null;
    void Add(IrExpr part) => text = text is null ? part : Concat(text, part);
    var (position, next) = (0, 0);
    foreach (Match match in _specifier.Matches(pattern)) {
      if (match.Index > position)
        Add(new IrStrConst(pattern[position..match.Index]));

      position = match.Index + match.Length;
      var conversion = match.Groups["conversion"];
      if (!conversion.Success)
        throw Refuse(KotlinFrontend.Function, call, $"the format specifier at {match.Index} of \"{pattern}\" is outside the imported subset: %s, %c, %d, %x and %X with the flags -, 0 and + and a width are in it");

      var (flags, width) = (match.Groups["flags"].Value, match.Groups["width"].Success ? int.Parse(match.Groups["width"].Value, System.Globalization.CultureInfo.InvariantCulture) : 0);
      if (conversion.Value == "%") {
        if (flags.Length > 0 || width > 0)
          throw Refuse(KotlinFrontend.Function, call, $"%% with flags or a width in \"{pattern}\" is outside the imported subset");

        Add(new IrStrConst("%"));
        continue;
      }

      if (next >= values.Count)
        throw Refuse(KotlinFrontend.Function, call, $"\"{pattern}\" has more specifiers than format has arguments, which throws MissingFormatArgumentException");

      Add(this.Specified(values[next], arguments[next], conversion.Value[0], flags, width, ascii, pattern));
      next++;
    }

    if (next < values.Count)
      throw Refuse(KotlinFrontend.Function, call, $"format has more arguments than \"{pattern}\" has specifiers, which Java ignores and the imported subset refuses");

    if (position < pattern.Length)
      Add(new IrStrConst(pattern[position..]));

    return text ?? new IrStrConst("");
  }

  /// <summary>The text of one argument by its specifier, padded to its width.</summary>
  private IrExpr Specified(IrExpr value, KExpression at, char conversion, string flags, int width, bool ascii, string pattern) {
    var (left, zero, plus) = (flags.Contains('-'), flags.Contains('0'), flags.Contains('+'));
    var numeric = conversion is 'd' or 'x' or 'X';
    if (left && width == 0 || zero && (width == 0 || left || !numeric) || plus && conversion != 'd' || flags.Length != new HashSet<char>(flags).Count)
      throw Refuse(KotlinFrontend.Function, at, $"the flags '{flags}' of %{conversion} in \"{pattern}\" are outside the imported subset: Java throws for them or they are not in it");

    IrExpr text;
    switch (conversion) {
      case 's' or 'S':
        text = this.Text(value, at);
        if (conversion == 'S')
          throw Refuse(KotlinFrontend.Function, at, $"%S in \"{pattern}\" is outside the imported subset: Java's upper case is the locale's");

        break;
      case 'c' when this.IsChar(value):
        text = new IrIntrinsic(IrIntrinsicOp.StrFromCodeUnit, IrType.String, [value]);
        break;
      case 'd' or 'x' or 'X' when value.Type.IsSigned:
        if (conversion == 'd' && !ascii)
          throw Refuse(KotlinFrontend.Function, at, $"%d in \"{pattern}\" without Locale.ROOT is outside the imported subset: Java writes the default locale's digits - String.format(Locale.ROOT, …) has ASCII's");

        if (conversion == 'd')
          return new IrCall(this.DecimalFormat(), IrType.String, [Widen(value, IrType.I64), Integer(width), Truth(left), Truth(zero), Truth(plus)]);

        // The two's complement of the argument's own width, as Java's Formatter writes a Byte, a Short, an Int and a Long.
        IrExpr bits = Widen(value, IrType.I64);
        if (value.Type.Bits < 64)
          bits = Binary(IrBinaryOp.And, bits, new IrConst(IrType.I64, (1L << value.Type.Bits) - 1));

        text = new IrCall(this.HexText(conversion == 'X'), IrType.String, [bits]);
        if (zero)
          return new IrCall(this.Padded(true), IrType.String, [text, Integer(width), new IrStrConst("0")]);

        break;
      default:
        throw Refuse(KotlinFrontend.Function, at, $"%{conversion} of a {Spelled(value.Type)} in \"{pattern}\" is outside the imported subset: Java throws IllegalFormatConversionException or the subset has no such conversion");
    }

    return width == 0 ? text : new IrCall(this.Padded(!left), IrType.String, [text, Integer(width), new IrStrConst(" ")]);
  }

  private static IrExpr Truth(bool value) => new IrConst(IrType.Bool, value ? 1 : 0);

  /// <summary>
  /// The function of <c>%d</c>: the decimal digits, <c>+</c> before a value not negative where asked, padded to the
  /// width with spaces before it, spaces after it (<c>-</c>) or zeros between the sign and the digits (<c>0</c>).
  /// </summary>
  private string DecimalFormat() => this.Helper("format decimal", IrType.String,
    [new IrLocal("value", IrType.I64), new IrLocal("width", IrType.I32), new IrLocal("left", IrType.Bool), new IrLocal("zero", IrType.Bool), new IrLocal("plus", IrType.Bool)], parameters => {
      var (value, width, left, zero, plus) = (Local(parameters[0]), Local(parameters[1]), Local(parameters[2]), Local(parameters[3]), Local(parameters[4]));
      var (sign, digits) = (new IrLocal("sign", IrType.String), new IrLocal("digits", IrType.String));
      var negative = Binary(IrBinaryOp.Less, value, new IrConst(IrType.I64, 0));
      var whole = Concat(Local(sign), Local(digits));
      IrExpr Length(IrExpr text) => new IrIntrinsic(IrIntrinsicOp.StrLength, IrType.I32, [text]);
      return [
        new IrDeclare(digits, Decimal(value)),
        new IrDeclare(sign, new IrConditional(negative, new IrStrConst("-"), new IrConditional(plus, new IrStrConst("+"), new IrStrConst("")))),
        // The digits of a negative value without its minus sign, which goes before the zeros.
        new IrIf(negative, new IrBlock([new IrAssign(digits, new IrIntrinsic(IrIntrinsicOp.StrSubstring, IrType.String, [Local(digits), Integer(1), Binary(IrBinaryOp.Subtract, Length(Local(digits)), Integer(1))]))]), null),
        new IrIf(zero, new IrBlock([
          new IrReturn(Concat(Local(sign), new IrCall(this.Padded(true), IrType.String, [Local(digits), Binary(IrBinaryOp.Subtract, width, Length(Local(sign))), new IrStrConst("0")])))
        ]), null),
        new IrReturn(new IrCall(this.Padded(true), IrType.String, [new IrConditional(left, new IrCall(this.Padded(false), IrType.String, [whole, width, new IrStrConst(" ")]), whole), width, new IrStrConst(" ")]))
      ];
    });

  /// <summary>The function of the hexadecimal digits of the 64 bits of a value read as unsigned, lower or upper case.</summary>
  private string HexText(bool upper) => this.Helper($"format hex {(upper ? "upper" : "lower")}", IrType.String, [new IrLocal("value", IrType.I64)], parameters => {
    var (digits, at, rest, digit) = (new IrLocal("digits", IrType.Array(IrType.U16)), new IrLocal("at", IrType.I32), new IrLocal("rest", IrType.I64), new IrLocal("digit", IrType.I32));
    return [
      new IrIf(Binary(IrBinaryOp.Equal, Local(parameters[0]), new IrConst(IrType.I64, 0)), new IrBlock([new IrReturn(new IrStrConst("0"))]), null),
      new IrDeclare(digits, new IrNewArray(IrType.Array(IrType.U16), Integer(16))),
      new IrDeclare(at, Integer(16)),
      new IrDeclare(rest, Local(parameters[0])),
      new IrDeclare(digit, Integer(0)),
      new IrWhile(Binary(IrBinaryOp.NotEqual, Local(rest), new IrConst(IrType.I64, 0)), new IrBlock([
        new IrAssign(digit, new IrConvert(IrType.I32, Binary(IrBinaryOp.And, Local(rest), new IrConst(IrType.I64, 15)))),
        new IrAssign(at, Binary(IrBinaryOp.Subtract, Local(at), Integer(1))),
        new IrStore(Local(digits), Local(at), new IrConvert(IrType.U16, new IrConditional(Binary(IrBinaryOp.Less, Local(digit), Integer(10)),
          Binary(IrBinaryOp.Add, Integer('0'), Local(digit)), Binary(IrBinaryOp.Add, Integer((upper ? 'A' : 'a') - 10), Local(digit))))),
        new IrAssign(rest, Binary(IrBinaryOp.ShiftRightLogical, Local(rest), Integer(4)))
      ])),
      new IrReturn(new IrIntrinsic(IrIntrinsicOp.StrFromCodeUnits, IrType.String, [Local(digits), Local(at), Binary(IrBinaryOp.Subtract, Integer(16), Local(at))]))
    ];
  });

  #endregion

}
