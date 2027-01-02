using System.Collections.Generic;
using Polypiler.Core.Frontends.Kotlin.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.Kotlin.Lowering;

/// <summary>The functions of a <c>Char</c> of kotlin.text (#4828): <c>isDigit</c> and <c>isWhitespace</c>, as the JVM's <c>Character</c> decides them, and its case mappings of one unit.</summary>
internal sealed partial class KotlinLowerer {

  /// <summary>The first code unit beyond ASCII that is a digit, ARABIC-INDIC DIGIT ZERO.</summary>
  private const int FirstWideDigit = 0x0660;

  /// <summary>
  /// The zeros of the decimal digits of Unicode (general category Nd) beyond ASCII that are one code unit; the nine units after
  /// each are its script's other digits. The JDK's <c>Character.isDigit</c> accepts these and ASCII's.
  /// </summary>
  private const string WideZeros =
    "\u0660\u06F0\u07C0\u0966\u09E6\u0A66\u0AE6\u0B66\u0BE6\u0C66\u0CE6\u0D66\u0DE6\u0E50\u0ED0\u0F20\u1040\u1090"
    + "\u17E0\u1810\u1946\u19D0\u1A80\u1A90\u1B50\u1BB0\u1C40\u1C50\uA620\uA8D0\uA900\uA9D0\uA9F0\uAA50\uABF0\uFF10";

  /// <summary><c>c.isDigit()</c>, <c>c.isWhitespace()</c>, <c>c.lowercaseChar()</c> and <c>c.uppercaseChar()</c>; <see langword="null"/> for any other member.</summary>
  private IrExpr? CharFunction(string name, IrExpr receiver, KCall call) => (name, call.Arguments.Count, call.Trailing) switch {
    ("isDigit", 0, null) => new IrCall(this.DigitTest(), IrType.Bool, [receiver]),
    ("isWhitespace", 0, null) => new IrCall(this.WhitespaceTest(), IrType.Bool, [receiver]),
    ("lowercaseChar" or "uppercaseChar", 0, null) => this.Char(new IrCall(this.CharCased(name == "lowercaseChar"), IrType.U16, [receiver])),
    ("isHighSurrogate" or "isLowSurrogate", 0, null) => this.SurrogateTest(name, receiver),
    _ => null
  };

  /// <summary>
  /// <c>isHighSurrogate</c>, <c>isLowSurrogate</c> and <c>isSurrogate</c> of a unit (#5007): the top six bits of the unit
  /// name the half, the top five that it is one.
  /// </summary>
  private IrBinary SurrogateTest(string name, IrExpr unit) {
    var (mask, half) = name switch { "isHighSurrogate" => (0xFC00, 0xD800), "isLowSurrogate" => (0xFC00, 0xDC00), _ => (0xF800, 0xD800) };
    return new(IrBinaryOp.Equal, new IrBinary(IrBinaryOp.And, new IrConvert(IrType.I32, unit), Integer(mask)), Integer(half));
  }

  /// <summary><c>Char::isDigit</c> and <c>Char::isWhitespace</c> of the library: the lambda that calls it, or <see langword="null"/> for any other reference.</summary>
  private (KLambda Lambda, IrFunctionType Type)? CharPredicateReference(KReference reference) {
    if (reference is not { Receiver: KName { Name: "Char" } owner, Name: "isDigit" or "isWhitespace" or "isHighSurrogate" or "isLowSurrogate" } || this.Scope.Find(owner.Name) is not null || this._functions.ContainsKey(reference.Name))
      return null;

    var at = reference.At;
    var parameter = new KParameter("char", new KTypeRef("Char", [], false) { At = at }, null) { At = at };
    var body = new KCall(new KMember(new KName("char") { At = at }, reference.Name, false) { At = at }, [], null) { At = at };
    return (new KLambda([parameter], [new KExpressionStatement(body) { At = at }]) { At = at }, new IrFunctionType([IrType.U16], IrType.Bool));
  }

  /// <summary>The function of <c>isDigit</c>: ASCII by its bounds, any other unit by the zeros up to it.</summary>
  private string DigitTest() => this.Helper("char isDigit", IrType.Bool, [new IrLocal("unit", IrType.U16)], parameters => {
    var (code, index, zero) = (new IrLocal("code", IrType.I32), new IrLocal("index", IrType.I32), new IrLocal("zero", IrType.I32));
    return [
      new IrDeclare(code, new IrConvert(IrType.I32, Local(parameters[0]))),
      new IrIf(Binary(IrBinaryOp.Less, Local(code), Integer(FirstWideDigit)),
        Returning(Within(Local(code), '0', '9')), null),
      new IrDeclare(index, Integer(0)),
      new IrWhile(Binary(IrBinaryOp.Less, Local(index), Integer(WideZeros.Length)), new IrBlock([
        new IrDeclare(zero, CodeAt(new IrStrConst(WideZeros), Local(index))),
        new IrIf(Binary(IrBinaryOp.LogicalAnd, Binary(IrBinaryOp.GreaterOrEqual, Local(code), Local(zero)), Binary(IrBinaryOp.LessOrEqual, Local(code), Binary(IrBinaryOp.Add, Local(zero), Integer(9)))),
          Returning(new IrConst(IrType.Bool, 1)), null),
        Increment(index)
      ])),
      new IrReturn(new IrConst(IrType.Bool, 0))
    ];
  });

  /// <summary>The function of <c>isWhitespace</c> (<see cref="KotlinWhitespace"/>).</summary>
  private string WhitespaceTest() => this.Helper("char isWhitespace", IrType.Bool, [new IrLocal("unit", IrType.U16)],
    parameters => [new IrReturn(KotlinWhitespace(Local(parameters[0])))]);

  /// <summary>
  /// The function of <c>lowercaseChar</c> or <c>uppercaseChar</c>, the JDK's <c>Character.toLowerCase</c> and <c>toUpperCase</c>: a
  /// letter of ASCII by its distance, any other unit by <see cref="SimpleCase"/> - but a small Greek letter with an iota subscript,
  /// whose full mapping is two letters, is the capital with the iota beside it.
  /// </summary>
  private string CharCased(bool lower) => this.Helper(lower ? "char lowercaseChar" : "char uppercaseChar", IrType.U16, [new IrLocal("unit", IrType.U16)], parameters => {
    var code = new IrLocal("code", IrType.I32);
    IrStmt Returned(IrExpr test, IrExpr value) => new IrIf(test, Returning(new IrConvert(IrType.U16, value)), null);
    IrExpr Is(int value) => Binary(IrBinaryOp.Equal, Local(code), Integer(value));
    var (first, last) = lower ? ('A', 'Z') : ('a', 'z');
    List<IrStmt> body = [
      new IrDeclare(code, new IrConvert(IrType.I32, Local(parameters[0]))),
      Returned(Binary(IrBinaryOp.Less, Local(code), Integer(0x80)), new IrConditional(Within(Local(code), first, last), Binary(lower ? IrBinaryOp.Add : IrBinaryOp.Subtract, Local(code), Integer(32)), Local(code)))
    ];
    if (!lower) {
      body.Add(Returned(Within(Local(code), 0x1F80, 0x1FAF), Binary(IrBinaryOp.Or, Local(code), Integer(8))));
      body.Add(Returned(Binary(IrBinaryOp.LogicalOr, Is(0x1FB3), Binary(IrBinaryOp.LogicalOr, Is(0x1FC3), Is(0x1FF3))), Binary(IrBinaryOp.Add, Local(code), Integer(9))));
    }

    body.Add(new IrReturn(new IrConvert(IrType.U16, new IrCall(this.SimpleCase(lower), IrType.I32, [Local(code)]))));
    return body;
  });

}
