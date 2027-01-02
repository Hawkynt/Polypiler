using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.Kotlin.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.Kotlin.Lowering;

/// <summary>
/// The everyday members of <c>String</c> (#2582), as the Kotlin standard library (kotlin.text) defines
/// them on the JVM: the tests of emptiness and blankness, <c>trim</c> over Kotlin's white space, the
/// prefixes, suffixes and substrings around a delimiter, the searches with Java's clamping of the start,
/// padding, repetition, <c>take</c> and <c>drop</c>, the first and last character and <c>replace</c>.
/// </summary>
internal sealed partial class KotlinLowerer {

  /// <summary>
  /// The code units Kotlin's <c>Char.isWhitespace</c> accepts on the JVM: <c>Character.isWhitespace</c>
  /// or <c>Character.isSpaceChar</c>. These are the separators of Unicode (Zs, Zl, Zp) with U+0009 to
  /// U+000D and U+001C to U+001F; U+0085, which .NET counts, is not one. Ranges, both ends included.
  /// </summary>
  private static readonly (int Low, int High)[] _kotlinWhitespace = [
    (0x0009, 0x000D), (0x001C, 0x0020), (0x00A0, 0x00A0), (0x1680, 0x1680), (0x2000, 0x200A),
    (0x2028, 0x2029), (0x202F, 0x202F), (0x205F, 0x205F), (0x3000, 0x3000)
  ];

  /// <summary>The members of a string beyond <see cref="StringMethod"/>'s; <see langword="null"/> for any other.</summary>
  private IrExpr? StringMember(string name, IrExpr receiver, IReadOnlyList<KExpression> arguments, KCall call) {
    IrExpr Int(int index) => this.Coerce(this.Expression(arguments[index], IrType.I32), IrType.I32, arguments[index]);
    IrExpr Length(IrExpr text) => new IrIntrinsic(IrIntrinsicOp.StrLength, IrType.I32, [text]);
    IrExpr Substring(IrExpr text, IrExpr start, IrExpr end) => new IrIntrinsic(IrIntrinsicOp.StrSubstring, IrType.String, [text, start, new IrBinary(IrBinaryOp.Subtract, end, start)]);
    switch (name, arguments.Count) {
      case ("isEmpty" or "isNotEmpty", 0):
        return new IrBinary(name == "isEmpty" ? IrBinaryOp.Equal : IrBinaryOp.NotEqual, Length(receiver), Integer(0));
      case ("isBlank" or "isNotBlank", 0): {
        var blank = new IrBinary(IrBinaryOp.Equal, Length(new IrCall(this.Trimmed(true, true), IrType.String, [receiver])), Integer(0));
        return name == "isBlank" ? blank : Not(blank);
      }
      case ("trim" or "trimStart" or "trimEnd", 0) when call.Trailing is null:
        return new IrCall(this.Trimmed(name != "trimEnd", name != "trimStart"), IrType.String, [receiver]);
      case ("trim" or "trimStart" or "trimEnd", > 0) when call.Trailing is null && arguments.All(argument => argument is not KNamedArgument):
        return new IrCall(this.TrimmedOf(name != "trimEnd", name != "trimStart"), IrType.String, [receiver, this.CharSet(arguments, name)]);
      case ("lowercase" or "uppercase", 0):
        return new IrCall(this.CaseMapped(name == "lowercase"), IrType.String, [receiver]);
      case ("isNullOrEmpty", 0):
        return this.StringMember("isEmpty", receiver, arguments, call);
      case ("isNullOrBlank", 0):
        return this.StringMember("isBlank", receiver, arguments, call);
      case ("ifEmpty" or "ifBlank", 0) when call.Trailing is { } lambda:
        return this.IfEmpty(name, receiver, lambda);
      case ("lines", 0) when call.Trailing is null:
        return this.Lines(receiver);
      case ("split", _) when call.Trailing is null:
        return this.Split(receiver, arguments, call);
      case ("removePrefix" or "removeSuffix", 1): {
        var text = this.Once(receiver, "text");
        var affix = this.Once(this.TextArgument(arguments[0], name), "affix");
        var prefix = name == "removePrefix";
        var rest = prefix ? Substring(text, Length(affix), Length(text)) : Substring(text, Integer(0), new IrBinary(IrBinaryOp.Subtract, Length(text), Length(affix)));
        return new IrConditional(new IrIntrinsic(prefix ? IrIntrinsicOp.StrStartsWith : IrIntrinsicOp.StrEndsWith, IrType.Bool, [text, affix]), rest, text);
      }
      case ("substringBefore" or "substringAfter" or "substringBeforeLast" or "substringAfterLast", 1 or 2): {
        var delimiter = this.Delimiter(arguments[0], name);
        IrExpr? missing = arguments.Count == 2 ? this.TextArgument(arguments[1], name) : null;
        var helper = this.SubstringAround(name, delimiter.Type, missing is not null);
        return new IrCall(helper, IrType.String, missing is null ? [receiver, delimiter] : [receiver, delimiter, missing]);
      }
      case ("indexOf" or "lastIndexOf", 1 or 2): {
        var needle = this.Delimiter(arguments[0], name);
        var last = name == "lastIndexOf";
        var helper = this.Search(last, needle.Type);
        var text = this.Once(receiver, "text");
        IrExpr start = arguments.Count == 2 ? Int(1) : last ? new IrBinary(IrBinaryOp.Subtract, Length(text), Integer(1)) : Integer(0);
        return new IrCall(helper, IrType.I32, [text, needle, start]);
      }
      case ("padStart" or "padEnd", 1 or 2): {
        IrExpr filler = arguments.Count == 2 ? this.CharArgument(arguments[1], name) : new IrConst(IrType.U16, ' ');
        return new IrCall(this.Padded(name == "padStart"), IrType.String, [receiver, Int(0), new IrIntrinsic(IrIntrinsicOp.StrFromCodeUnit, IrType.String, [filler])]);
      }
      case ("repeat", 1): {
        var count = this.Once(Int(0), "count");
        return new IrConditional(new IrBinary(IrBinaryOp.Less, count, Integer(0)),
          new IrThrowExpression(IrType.String, this.NewException(IrExceptionClass.ArgumentException, Concat(new IrStrConst("Count 'n' must be non-negative, but was "), Concat(Decimal(count), new IrStrConst("."))))),
          new IrIntrinsic(IrIntrinsicOp.StrRepeat, IrType.String, [receiver, count]));
      }
      case ("take" or "drop" or "takeLast" or "dropLast", 1):
        return new IrCall(this.Taken(name), IrType.String, [receiver, Int(0)]);
      case ("first" or "last", 0) when call.Trailing is null: {
        var text = this.Once(receiver, "text");
        IrExpr at = name == "first" ? Integer(0) : new IrBinary(IrBinaryOp.Subtract, Length(text), Integer(1));
        return this.Char(new IrConditional(new IrBinary(IrBinaryOp.Equal, Length(text), Integer(0)),
          new IrThrowExpression(IrType.U16, this.NewException(IrExceptionClass.KeyNotFoundException, "Char sequence is empty.")),
          new IrIntrinsic(IrIntrinsicOp.StrCodeUnitAt, IrType.U16, [text, at])));
      }
      case ("getOrNull", 1) or ("firstOrNull" or "lastOrNull", 0) when call.Trailing is null: {
        var text = this.Once(receiver, "text");
        var index = name switch {
          "firstOrNull" => Integer(0),
          "lastOrNull" => new IrBinary(IrBinaryOp.Subtract, Length(text), Integer(1)),
          _ => this.Once(Int(0), "index")
        };
        var outside = new IrBinary(IrBinaryOp.LogicalOr, new IrBinary(IrBinaryOp.Less, index, Integer(0)), new IrBinary(IrBinaryOp.GreaterOrEqual, index, Length(text)));
        var type = IrType.Optional(IrType.U16);
        return this.Char(new IrConditional(outside, new IrNone(type), new IrSome(new IrIntrinsic(IrIntrinsicOp.StrCodeUnitAt, IrType.U16, [text, index]))));
      }
      case ("replace", 2): {
        var old = this.Delimiter(arguments[0], name);
        if (old.Type.IsString) {
          var replacement = this.TextArgument(arguments[1], name);
          return old is IrStrConst { Value.Length: > 0 }
            ? new IrIntrinsic(IrIntrinsicOp.StrReplaceAll, IrType.String, [receiver, old, replacement])
            : new IrCall(this.Replaced(), IrType.String, [receiver, old, replacement]);
        }

        return new IrIntrinsic(IrIntrinsicOp.StrReplaceAll, IrType.String, [receiver, old, this.CharArgument(arguments[1], name)]);
      }
      default:
        return null;
    }
  }

  /// <summary><c>s.orEmpty()</c> of a <c>String?</c>: the empty string where it holds none.</summary>
  private IrExpr OrEmpty(IrExpr nullable) {
    var value = this.Once(nullable, "text");
    return new IrConditional(new IrIsNone(value), new IrStrConst(""), new IrUnwrap(value) { IsTested = true });
  }

  /// <summary>
  /// <c>xs.orEmpty()</c> of a nullable array, list or map (#3569): the value itself where it holds one, not a copy,
  /// else a new empty one of its type.
  /// </summary>
  private IrExpr OrEmptyOf(IrExpr nullable) {
    var value = this.Once(nullable, "collection");
    var type = nullable.Type.Underlying!;
    IrExpr empty = type.Kind switch {
      IrTypeKind.Array => new IrIntrinsic(IrIntrinsicOp.ArrayOf, type, []),
      IrTypeKind.List => new IrCollection(IrCollectionOp.ListNew, type, []),
      // A set is no value an optional holds; one in the JVM's order of hashes is made of the library's initial capacity (#2777).
      _ => new IrCollection(IrCollectionOp.MapNew, type, type.Order == MapOrder.JavaHash ? [Integer(16)] : [])
    };
    return new IrConditional(new IrIsNone(value), empty, new IrUnwrap(value) { IsTested = true });
  }

  /// <summary>The decimal digits of an integer, as a message shows it.</summary>
  private static IrExpr Decimal(IrExpr integer) => new IrIntrinsic(IrIntrinsicOp.FormatDotNet, IrType.String, [integer]);

  /// <summary>
  /// <c>a.compareTo(b)</c> of two strings as the JDK's <c>String.compareTo</c> gives it (#3190): the first
  /// code units that differ subtracted, else the lengths, where one string is a prefix of the other; by
  /// UTF-16 code unit, without a culture. <c>compareValues</c> of two strings gives the same.
  /// </summary>
  private string StringCompared() => this.Helper("java string compare", IrType.I32, [new IrLocal("a", IrType.String), new IrLocal("b", IrType.String)], parameters => {
    var (a, b) = (new IrLocalRef(parameters[0]), new IrLocalRef(parameters[1]));
    var shorter = new IrLocal("shorter", IrType.I32);
    var index = new IrLocal("index", IrType.I32);
    var left = new IrLocal("left", IrType.I32);
    var right = new IrLocal("right", IrType.I32);
    IrExpr Length(IrExpr text) => new IrIntrinsic(IrIntrinsicOp.StrLength, IrType.I32, [text]);
    IrExpr Unit(IrExpr text) => new IrConvert(IrType.I32, new IrIntrinsic(IrIntrinsicOp.StrCodeUnitAt, IrType.U16, [text, new IrLocalRef(index)]));
    return [
      new IrDeclare(shorter, new IrConditional(new IrBinary(IrBinaryOp.Less, Length(a), Length(b)), Length(a), Length(b))),
      new IrDeclare(index, new IrConst(IrType.I32, 0)),
      new IrWhile(new IrBinary(IrBinaryOp.Less, new IrLocalRef(index), new IrLocalRef(shorter)), new IrBlock([
        new IrDeclare(left, Unit(a)),
        new IrDeclare(right, Unit(b)),
        new IrIf(new IrBinary(IrBinaryOp.NotEqual, new IrLocalRef(left), new IrLocalRef(right)),
          new IrBlock([new IrReturn(new IrBinary(IrBinaryOp.Subtract, new IrLocalRef(left), new IrLocalRef(right)))]), null),
        new IrAssign(index, new IrBinary(IrBinaryOp.Add, new IrLocalRef(index), new IrConst(IrType.I32, 1)))
      ])),
      new IrReturn(new IrBinary(IrBinaryOp.Subtract, Length(a), Length(b)))
    ];
  });

  /// <summary>An argument that has to be a string.</summary>
  private IrExpr TextArgument(KExpression argument, string name)
    => this.Expression(argument, IrType.String) is { Type.IsString: true } text ? text
      : throw Refuse(KotlinFrontend.Memory, argument, $"{name} of a string takes a string here");

  /// <summary>An argument that has to be a character.</summary>
  private IrExpr CharArgument(KExpression argument, string name)
    => this.Expression(argument, IrType.U16) is var value && value.Type == IrType.U16 && this.IsChar(value) ? value
      : throw Refuse(KotlinFrontend.Memory, argument, $"{name} of a string takes a Char here");

  /// <summary>A delimiter or a needle: a string or a character.</summary>
  private IrExpr Delimiter(KExpression argument, string name) {
    var value = this.Expression(argument, null);
    return value.Type.IsString || value.Type == IrType.U16 && this.IsChar(value) ? value
      : throw Refuse(KotlinFrontend.Memory, argument, $"{name} of a string takes a String or a Char");
  }

  /// <summary>Whether a code unit is white space as Kotlin's <c>Char.isWhitespace</c> says.</summary>
  private static IrExpr KotlinWhitespace(IrExpr unit) {
    var code = new IrConvert(IrType.I32, unit);
    return _kotlinWhitespace.Select(range => range.Low == range.High
        ? (IrExpr)new IrBinary(IrBinaryOp.Equal, code, Integer(range.Low))
        : new IrBinary(IrBinaryOp.LogicalAnd, new IrBinary(IrBinaryOp.GreaterOrEqual, code, Integer(range.Low)), new IrBinary(IrBinaryOp.LessOrEqual, code, Integer(range.High))))
      .Aggregate((left, right) => new IrBinary(IrBinaryOp.LogicalOr, left, right));
  }

  /// <summary>The function that drops Kotlin's white space at the start, at the end or at both.</summary>
  private string Trimmed(bool start, bool end) {
    var key = start && end ? "trim" : start ? "trimStart" : "trimEnd";
    return this.Helper($"string {key}", IrType.String, [new IrLocal("text", IrType.String)], parameters => {
      var text = Local(parameters[0]);
      var (first, last) = (new IrLocal("first", IrType.I32), new IrLocal("last", IrType.I32));
      IrExpr At(IrExpr index) => new IrIntrinsic(IrIntrinsicOp.StrCodeUnitAt, IrType.U16, [text, index]);
      var body = new List<IrStmt> {
        new IrDeclare(first, Integer(0)),
        new IrDeclare(last, new IrIntrinsic(IrIntrinsicOp.StrLength, IrType.I32, [text]))
      };
      if (start)
        body.Add(new IrWhile(new IrBinary(IrBinaryOp.LogicalAnd, new IrBinary(IrBinaryOp.Less, Local(first), Local(last)), KotlinWhitespace(At(Local(first)))),
          new IrBlock([new IrAssign(first, new IrBinary(IrBinaryOp.Add, Local(first), Integer(1)))])));
      if (end)
        body.Add(new IrWhile(new IrBinary(IrBinaryOp.LogicalAnd, new IrBinary(IrBinaryOp.Greater, Local(last), Local(first)), KotlinWhitespace(At(new IrBinary(IrBinaryOp.Subtract, Local(last), Integer(1))))),
          new IrBlock([new IrAssign(last, new IrBinary(IrBinaryOp.Subtract, Local(last), Integer(1)))])));
      body.Add(new IrReturn(new IrIntrinsic(IrIntrinsicOp.StrSubstring, IrType.String, [text, Local(first), new IrBinary(IrBinaryOp.Subtract, Local(last), Local(first))])));
      return body;
    });
  }

  /// <summary>
  /// The function of <c>indexOf</c> or <c>lastIndexOf</c> with a start, which Java's <c>String</c>
  /// clamps: a start below 0 searches from 0 forward and finds nothing backward, a start past the end
  /// searches from the end.
  /// </summary>
  private string Search(bool last, IrType needle) => this.Helper($"string {(last ? "lastIndexOf" : "indexOf")} {needle}", IrType.I32,
    [new IrLocal("text", IrType.String), new IrLocal("needle", needle), new IrLocal("start", IrType.I32)], parameters => {
      var (text, start) = (Local(parameters[0]), Local(parameters[2]));
      var length = new IrIntrinsic(IrIntrinsicOp.StrLength, IrType.I32, [text]);
      var clamped = new IrLocal("from", IrType.I32);
      List<IrStmt> body = [new IrDeclare(clamped, start)];
      if (last)
        body.Add(new IrIf(new IrBinary(IrBinaryOp.Less, start, Integer(0)), new IrBlock([new IrReturn(Integer(-1))]), null));
      else
        body.Add(new IrIf(new IrBinary(IrBinaryOp.Less, start, Integer(0)), new IrBlock([new IrAssign(clamped, Integer(0))]), null));
      body.Add(new IrIf(new IrBinary(IrBinaryOp.Greater, Local(clamped), length), new IrBlock([new IrAssign(clamped, length)]), null));
      body.Add(new IrReturn(new IrIntrinsic(last ? IrIntrinsicOp.StrLastIndexOf : IrIntrinsicOp.StrIndexOf, IrType.I32, [text, Local(parameters[1]), Local(clamped)])));
      return body;
    });

  /// <summary>
  /// The function of <c>substringBefore</c> and its kin: the part before or after the first or the last
  /// delimiter, and where there is none the string itself or the value given for it. The last delimiter
  /// is searched from the last index, as Kotlin's default start is, so an empty one stands before the
  /// last character.
  /// </summary>
  private string SubstringAround(string name, IrType delimiter, bool missing) {
    IReadOnlyList<IrLocal> parameters = missing
      ? [new IrLocal("text", IrType.String), new IrLocal("delimiter", delimiter), new IrLocal("missing", IrType.String)]
      : [new IrLocal("text", IrType.String), new IrLocal("delimiter", delimiter)];
    return this.Helper($"string {name} {delimiter} {missing}", IrType.String, parameters, locals => {
      var (text, mark) = (Local(locals[0]), Local(locals[1]));
      var last = name.EndsWith("Last", System.StringComparison.Ordinal);
      var length = new IrIntrinsic(IrIntrinsicOp.StrLength, IrType.I32, [text]);
      var index = new IrLocal("index", IrType.I32);
      IrExpr found = last
        ? new IrCall(this.Search(true, delimiter), IrType.I32, [text, mark, new IrBinary(IrBinaryOp.Subtract, length, Integer(1))])
        : new IrIntrinsic(IrIntrinsicOp.StrIndexOf, IrType.I32, [text, mark]);
      IrExpr width = delimiter.IsString ? new IrIntrinsic(IrIntrinsicOp.StrLength, IrType.I32, [mark]) : Integer(1);
      IrExpr part = name.StartsWith("substringBefore", System.StringComparison.Ordinal)
        ? new IrIntrinsic(IrIntrinsicOp.StrSubstring, IrType.String, [text, Integer(0), Local(index)])
        : new IrIntrinsic(IrIntrinsicOp.StrSubstring, IrType.String, [text, new IrBinary(IrBinaryOp.Add, Local(index), width)]);
      return [
        new IrDeclare(index, found),
        new IrIf(new IrBinary(IrBinaryOp.Less, Local(index), Integer(0)), new IrBlock([new IrReturn(missing ? Local(locals[2]) : text)]), null),
        new IrReturn(part)
      ];
    });
  }

  /// <summary>The function of <c>padStart</c> or <c>padEnd</c>: a negative length throws <c>IllegalArgumentException</c>.</summary>
  private string Padded(bool start) => this.Helper($"string {(start ? "padStart" : "padEnd")}", IrType.String,
    [new IrLocal("text", IrType.String), new IrLocal("length", IrType.I32), new IrLocal("filler", IrType.String)], parameters => [
      new IrIf(new IrBinary(IrBinaryOp.Less, Local(parameters[1]), Integer(0)), new IrBlock([new IrThrow(this.NewException(IrExceptionClass.ArgumentException,
        Concat(new IrStrConst("Desired length "), Concat(Decimal(Local(parameters[1])), new IrStrConst(" is less than zero.")))))]), null),
      new IrReturn(new IrIntrinsic(start ? IrIntrinsicOp.StrPadStart : IrIntrinsicOp.StrPadEnd, IrType.String, [Local(parameters[0]), Local(parameters[1]), Local(parameters[2])]))
    ]);

  /// <summary>
  /// The function of <c>take</c>, <c>drop</c>, <c>takeLast</c> or <c>dropLast</c>: a count past the
  /// length takes or drops everything, a negative one throws <c>IllegalArgumentException</c>.
  /// </summary>
  private string Taken(string name) => this.Helper($"string {name}", IrType.String, [new IrLocal("text", IrType.String), new IrLocal("count", IrType.I32)], parameters => {
    var (text, count) = (Local(parameters[0]), Local(parameters[1]));
    var length = new IrIntrinsic(IrIntrinsicOp.StrLength, IrType.I32, [text]);
    var kept = new IrLocal("kept", IrType.I32);
    // How many characters stay, at the start (take, dropLast) or at the end (takeLast, drop).
    IrExpr stays = name is "take" or "takeLast" ? count : new IrBinary(IrBinaryOp.Subtract, length, count);
    var atStart = name is "take" or "dropLast";
    return [
      new IrIf(new IrBinary(IrBinaryOp.Less, count, Integer(0)), new IrBlock([new IrThrow(this.NewException(IrExceptionClass.ArgumentException,
        Concat(new IrStrConst("Requested character count "), Concat(Decimal(count), new IrStrConst(" is less than zero.")))))]), null),
      new IrIf(new IrBinary(IrBinaryOp.Greater, count, length), new IrBlock([new IrReturn(name is "take" or "takeLast" ? text : new IrStrConst(""))]), null),
      new IrDeclare(kept, stays),
      new IrReturn(atStart
        ? new IrIntrinsic(IrIntrinsicOp.StrSubstring, IrType.String, [text, Integer(0), Local(kept)])
        : new IrIntrinsic(IrIntrinsicOp.StrSubstring, IrType.String, [text, new IrBinary(IrBinaryOp.Subtract, length, Local(kept))]))
    ];
  });

  /// <summary>
  /// The function of <c>replace(old, new)</c> where the old string may be empty, which Kotlin replaces
  /// before every character and at the end: <c>"ab".replace("", "-")</c> is <c>"-a-b-"</c>.
  /// </summary>
  private string Replaced() => this.Helper("string replace", IrType.String,
    [new IrLocal("text", IrType.String), new IrLocal("old", IrType.String), new IrLocal("replacement", IrType.String)], parameters => {
      var (text, old, replacement) = (Local(parameters[0]), Local(parameters[1]), Local(parameters[2]));
      var (result, index) = (new IrLocal("result", IrType.String), new IrLocal("index", IrType.I32));
      var length = new IrIntrinsic(IrIntrinsicOp.StrLength, IrType.I32, [text]);
      return [
        new IrIf(new IrBinary(IrBinaryOp.NotEqual, new IrIntrinsic(IrIntrinsicOp.StrLength, IrType.I32, [old]), Integer(0)),
          new IrBlock([new IrReturn(new IrIntrinsic(IrIntrinsicOp.StrReplaceAll, IrType.String, [text, old, replacement]))]), null),
        new IrDeclare(result, replacement),
        new IrDeclare(index, Integer(0)),
        new IrFor(new IrBinary(IrBinaryOp.Less, Local(index), length),
          new IrBlock([new IrAssign(result, Concat(Local(result), Concat(new IrIntrinsic(IrIntrinsicOp.StrSubstring, IrType.String, [text, Local(index), Integer(1)]), replacement)))]),
          new IrBlock([new IrAssign(index, new IrBinary(IrBinaryOp.Add, Local(index), Integer(1)))])),
        new IrReturn(Local(result))
      ];
    });

}
