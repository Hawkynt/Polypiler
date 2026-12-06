using System.Linq;
using Polypiler.Core.IR;
using static Polypiler.Core.Frontends.Python.Lowering.Ir;

namespace Polypiler.Core.Frontends.Python.Lowering;

/// <summary>
/// The methods of <c>str</c> that search, split at a separator and pad (#1824): <c>find</c>,
/// <c>rfind</c>, <c>partition</c>, <c>rpartition</c>, <c>splitlines</c>, <c>removeprefix</c>,
/// <c>removesuffix</c>, <c>ljust</c>, <c>rjust</c>, <c>center</c> and <c>zfill</c>, as CPython 3.14
/// computes them. Positions and widths are counted in code points, as Python counts them.
/// </summary>
internal sealed partial class PythonHelpers {

  /// <summary>The message of the <c>TypeError</c> of a fill character that is not one code point, CPython's.</summary>
  public const string FillMessage = "The fill character must be exactly one character long";

  /// <summary>
  /// Whether a code unit ends a line as <c>str.splitlines</c> decides it: Python's line boundaries
  /// <c>\n</c>, <c>\v</c>, <c>\f</c>, <c>\r</c>, U+001C to U+001E, U+0085, U+2028 and U+2029, none of
  /// them a surrogate.
  /// </summary>
  private static IrExpr LineBoundary(IrExpr unit) {
    var u = Convert(IrType.I32, unit);
    IrExpr Is(int point) => Equal(u, Int32(point));
    IrExpr Within(int low, int high) => And(Binary(IrBinaryOp.GreaterOrEqual, u, Int32(low)), Binary(IrBinaryOp.LessOrEqual, u, Int32(high)));
    return new[] { Within(0x0A, 0x0D), Within(0x1C, 0x1E), Is(0x85), Is(0x2028), Is(0x2029) }.Aggregate(Or);
  }

  /// <summary>
  /// <c>s.find(sub, start, end)</c> and <c>s.rfind(…)</c>: the first or last position, in code points, at
  /// which <c>sub</c> lies wholly within <c>s[start:end]</c>, -1 where it does not. The bounds are taken
  /// as a slice takes them; as CPython's, a slice shorter than <c>sub</c> holds it nowhere, so a start
  /// past the end does not find even the empty string.
  /// </summary>
  public IrCall StrFind(IrExpr text, IrExpr sub, IrExpr start, IrExpr end, bool fromRight)
    => this.Call(fromRight ? "PyStrRFind" : "PyStrFind", IrType.I64, [text, sub, start, end], name => {
      var (s, p, from, to, n, m, a, piece, at) = (Local("text", IrType.String), Local("sub", IrType.String), Local("start", IrType.I64), Local("end", IrType.I64),
        Local("n", IrType.I64), Local("m", IrType.I64), Local("a", IrType.I32), Local("piece", IrType.String), Local("at", IrType.I32));
      var search = fromRight
        ? Intrinsic(IrIntrinsicOp.StrLastIndexOf, IrType.I32, Ref(piece), Ref(p), Minus(Units(Ref(piece)), Units(Ref(p))))
        : Intrinsic(IrIntrinsicOp.StrIndexOf, IrType.I32, Ref(piece), Ref(p), Int32(0));
      return Function(name, IrType.I64, [s, p, from, to], [n, m, a, piece, at],
        new IrDeclare(n, this.CodePointCount(Ref(s))),
        new IrDeclare(m, this.CodePointCount(Ref(p))),
        new IrIf(Binary(IrBinaryOp.Greater, Ref(to), Ref(n)), Block(Assign(to, Ref(n))), Block(If(Less(Ref(to), Int(0)), Assign(to, Plus(Ref(to), Ref(n)))))),
        If(Less(Ref(to), Int(0)), Assign(to, Int(0))),
        If(Less(Ref(from), Int(0)), Assign(from, Plus(Ref(from), Ref(n)))),
        If(Less(Ref(from), Int(0)), Assign(from, Int(0))),
        If(Less(Minus(Ref(to), Ref(from)), Ref(m)), Return(Int(-1))),
        If(Equal(Ref(m), Int(0)), Return(fromRight ? Ref(to) : Ref(from))),
        new IrDeclare(a, this.Offset(Ref(s), Ref(from))),
        new IrDeclare(piece, Sub(Ref(s), Ref(a), Minus(this.Offset(Ref(s), Ref(to)), Ref(a)))),
        If(Less(Units(Ref(piece)), Units(Ref(p))), Return(Int(-1))),
        new IrDeclare(at, search),
        If(Less(Ref(at), Int32(0)), Return(Int(-1))),
        Return(Plus(Ref(from), this.CodePointCount(Sub(Ref(piece), Int32(0), Ref(at))))));
    });

  /// <summary>
  /// <c>s.partition(sep)</c> and <c>s.rpartition(sep)</c>: the part before the first or last <c>sep</c>,
  /// <c>sep</c> and the part after it; without one, <c>s</c> and two empty strings, the empty ones first
  /// for <c>rpartition</c>. An empty separator raises <c>ValueError</c>. The three are a list: a struct
  /// of the IR holds no str, and the import takes the tuple apart where it is made.
  /// </summary>
  public IrCall StrPartition(IrExpr text, IrExpr separator, bool fromRight)
    => this.Call(fromRight ? "PyStrRPartition" : "PyStrPartition", IrType.List(IrType.String), [text, separator], name => {
      var listType = IrType.List(IrType.String);
      var (s, sep, at, parts) = (Local("text", IrType.String), Local("sep", IrType.String), Local("at", IrType.I32), Local("parts", listType));
      var empty = new IrStrConst("");
      IrExpr search = fromRight
        ? Choose(Less(Units(Ref(s)), Units(Ref(sep))), Int32(-1), Intrinsic(IrIntrinsicOp.StrLastIndexOf, IrType.I32, Ref(s), Ref(sep), Minus(Units(Ref(s)), Units(Ref(sep)))))
        : Intrinsic(IrIntrinsicOp.StrIndexOf, IrType.I32, Ref(s), Ref(sep), Int32(0));
      return Function(name, listType, [s, sep], [at, parts],
        If(Equal(Units(Ref(sep)), Int32(0)), Raise(IrExceptionClass.ArgumentException, "empty separator")),
        new IrDeclare(at, search),
        new IrDeclare(parts, NewList(listType)),
        new IrIf(Less(Ref(at), Int32(0)), Block(
          Add(Ref(parts), fromRight ? empty : Ref(s)),
          Add(Ref(parts), empty),
          Add(Ref(parts), fromRight ? Ref(s) : empty)), Block(
          Add(Ref(parts), Sub(Ref(s), Int32(0), Ref(at))),
          Add(Ref(parts), Ref(sep)),
          Add(Ref(parts), Rest(Ref(s), Plus(Ref(at), Units(Ref(sep))))))),
        Return(Ref(parts)));
    });

  /// <summary>
  /// <c>s.splitlines(keepends)</c>: the lines of <c>s</c>, each ended by one of Python's line boundaries,
  /// <c>\r\n</c> one boundary; with <c>keepends</c> each keeps its boundary. A boundary at the end starts
  /// no empty line.
  /// </summary>
  public IrCall StrSplitLines(IrExpr text, IrExpr keepEnds)
    => this.Call("PyStrSplitLines", IrType.List(IrType.String), [text, keepEnds], name => {
      var listType = IrType.List(IrType.String);
      var (s, keep, lines, start, i, eol, n) = (Local("text", IrType.String), Local("keepends", IrType.Bool), Local("lines", listType),
        Local("start", IrType.I32), Local("i", IrType.I32), Local("eol", IrType.I32), Local("n", IrType.I32));
      return Function(name, listType, [s, keep], [lines, start, i, eol, n],
        new IrDeclare(lines, NewList(listType)),
        new IrDeclare(n, Units(Ref(s))),
        new IrDeclare(start, Int32(0)),
        new IrDeclare(i, Int32(0)),
        new IrDeclare(eol, Int32(0)),
        new IrWhile(Less(Ref(i), Ref(n)), Block(
          new IrIf(LineBoundary(Unit(Ref(s), Ref(i))), Block(
            Assign(eol, Plus(Ref(i), Int32(1))),
            If(And(Equal(Convert(IrType.I32, Unit(Ref(s), Ref(i))), Int32('\r')), And(Less(Ref(eol), Ref(n)), Equal(Convert(IrType.I32, Unit(Ref(s), Ref(eol))), Int32('\n')))),
              Assign(eol, Plus(Ref(eol), Int32(1)))),
            Add(Ref(lines), Sub(Ref(s), Ref(start), Minus(Choose(Ref(keep), Ref(eol), Ref(i)), Ref(start)))),
            Assign(start, Ref(eol)),
            Assign(i, Ref(eol))), Block(
            Assign(i, Plus(Ref(i), Int32(1))))))),
        If(Less(Ref(start), Ref(n)), Add(Ref(lines), Rest(Ref(s), Ref(start)))),
        Return(Ref(lines)));
    });

  /// <summary><c>s.removeprefix(p)</c> and <c>s.removesuffix(p)</c>: <c>s</c> without <c>p</c> where it begins or ends with it, else <c>s</c> itself.</summary>
  public IrCall StrRemoveAffix(IrExpr text, IrExpr affix, bool atEnd)
    => this.Call(atEnd ? "PyStrRemoveSuffix" : "PyStrRemovePrefix", IrType.String, [text, affix], name => {
      var (s, p) = (Local("text", IrType.String), Local("affix", IrType.String));
      return Function(name, IrType.String, [s, p], [],
        If(Not(Intrinsic(atEnd ? IrIntrinsicOp.StrEndsWith : IrIntrinsicOp.StrStartsWith, IrType.Bool, Ref(s), Ref(p))), Return(Ref(s))),
        Return(atEnd ? Sub(Ref(s), Int32(0), Minus(Units(Ref(s)), Units(Ref(p)))) : Rest(Ref(s), Units(Ref(p)))));
    });

  /// <summary>The kinds of padding of <see cref="StrPad"/>.</summary>
  public enum Padding {

    /// <summary><c>ljust</c>: the fill after the string.</summary>
    Left,

    /// <summary><c>rjust</c>: the fill before it.</summary>
    Right,

    /// <summary><c>center</c>: the fill around it, the odd one on the left where the width is odd, as CPython's <c>pad</c>.</summary>
    Center

  }

  /// <summary>
  /// <c>s.ljust(width, fillchar)</c>, <c>s.rjust(…)</c> and <c>s.center(…)</c>: <c>s</c> filled to
  /// <c>width</c> code points, unchanged where it is that long already. A <c>fillchar</c> that is not one
  /// code point raises <c>TypeError</c>, whatever the width.
  /// </summary>
  public IrCall StrPad(IrExpr text, IrExpr width, IrExpr fill, Padding padding)
    => this.Call($"PyStrPad{padding}", IrType.String, [text, width, fill], name => {
      var (s, w, c, n, margin, left) = (Local("text", IrType.String), Local("width", IrType.I64), Local("fillchar", IrType.String),
        Local("n", IrType.I64), Local("margin", IrType.I64), Local("left", IrType.I64));
      IrExpr Fill(IrExpr count) => Intrinsic(IrIntrinsicOp.StrRepeat, IrType.String, Ref(c), Convert(IrType.I32, count));
      var padded = padding switch {
        Padding.Left => Concat(Ref(s), Fill(Ref(margin))),
        Padding.Right => Concat(Fill(Ref(margin)), Ref(s)),
        _ => Concat(Concat(Fill(Ref(left)), Ref(s)), Fill(Minus(Ref(margin), Ref(left))))
      };
      return Function(name, IrType.String, [s, w, c], [n, margin, left],
        If(Not(Equal(this.CodePointCount(Ref(c)), Int(1))), Raise(IrExceptionClass.InvalidCastException, FillMessage)),
        new IrDeclare(n, this.CodePointCount(Ref(s))),
        If(Binary(IrBinaryOp.LessOrEqual, Ref(w), Ref(n)), Return(Ref(s))),
        new IrDeclare(margin, Minus(Ref(w), Ref(n))),
        new IrDeclare(left, Plus(Binary(IrBinaryOp.Divide, Ref(margin), Int(2)), Binary(IrBinaryOp.And, Binary(IrBinaryOp.And, Ref(margin), Ref(w)), Int(1)))),
        Return(padded));
    });

  /// <summary><c>s.zfill(width)</c>: <c>s</c> filled with zeros on the left to <c>width</c> code points, after a leading sign.</summary>
  public IrCall StrZFill(IrExpr text, IrExpr width)
    => this.Call("PyStrZFill", IrType.String, [text, width], name => {
      var (s, w, n, zeros, first) = (Local("text", IrType.String), Local("width", IrType.I64), Local("n", IrType.I64), Local("zeros", IrType.String), Local("first", IrType.I32));
      return Function(name, IrType.String, [s, w], [n, zeros, first],
        new IrDeclare(n, this.CodePointCount(Ref(s))),
        If(Binary(IrBinaryOp.LessOrEqual, Ref(w), Ref(n)), Return(Ref(s))),
        new IrDeclare(zeros, Intrinsic(IrIntrinsicOp.StrRepeat, IrType.String, new IrStrConst("0"), Convert(IrType.I32, Minus(Ref(w), Ref(n))))),
        If(Equal(Ref(n), Int(0)), Return(Ref(zeros))),
        new IrDeclare(first, Convert(IrType.I32, Unit(Ref(s), Int32(0)))),
        If(Or(Equal(Ref(first), Int32('+')), Equal(Ref(first), Int32('-'))), Return(Concat(Concat(Sub(Ref(s), Int32(0), Int32(1)), Ref(zeros)), Rest(Ref(s), Int32(1))))),
        Return(Concat(Ref(zeros), Ref(s))));
    });

}
