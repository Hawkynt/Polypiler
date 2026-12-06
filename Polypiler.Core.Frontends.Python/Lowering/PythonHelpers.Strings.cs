using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;
using static Polypiler.Core.Frontends.Python.Lowering.Ir;

namespace Polypiler.Core.Frontends.Python.Lowering;

/// <summary>
/// The methods of <c>str</c> (#1743): <c>join</c>, <c>split</c>, <c>rsplit</c>, <c>startswith</c>,
/// <c>endswith</c>, <c>replace</c> and the <c>strip</c> family, as CPython 3.14 computes them. The IR's
/// strings are UTF-16 code units; positions Python counts in code points are counted so here, and the
/// white space of <c>split()</c> and <c>strip()</c> is Python's, not .NET's or ECMA-262's.
/// </summary>
internal sealed partial class PythonHelpers {

  /// <summary>
  /// Whether a code unit is white space as <c>str.isspace</c> decides it: CPython 3.14's
  /// <c>_PyUnicode_IsWhitespace</c> table, which holds no code point beyond U+FFFF and no surrogate, so
  /// a code unit decides it alone. These are .NET's white space and U+001C to U+001F.
  /// </summary>
  private static IrExpr Space(IrExpr unit) {
    var u = Convert(IrType.I32, unit);
    IrExpr Is(int point) => Binary(IrBinaryOp.Equal, u, Int32(point));
    IrExpr Within(int low, int high) => And(Binary(IrBinaryOp.GreaterOrEqual, u, Int32(low)), Binary(IrBinaryOp.LessOrEqual, u, Int32(high)));
    return new[] { Within(0x09, 0x0D), Within(0x1C, 0x20), Is(0x85), Is(0xA0), Is(0x1680), Within(0x2000, 0x200A), Is(0x2028), Is(0x2029), Is(0x202F), Is(0x205F), Is(0x3000) }
      .Aggregate(Or);
  }

  private static IrExpr Unit(IrExpr text, IrExpr at) => Intrinsic(IrIntrinsicOp.StrCodeUnitAt, IrType.U16, text, at);

  private static IrExpr Units(IrExpr text) => Intrinsic(IrIntrinsicOp.StrLength, IrType.I32, text);

  private static IrExpr Sub(IrExpr text, IrExpr start, IrExpr length) => Intrinsic(IrIntrinsicOp.StrSubstring, IrType.String, text, start, length);

  private static IrExpr Rest(IrExpr text, IrExpr start) => Intrinsic(IrIntrinsicOp.StrSubstring, IrType.String, text, start);

  private static IrExpr Concat(IrExpr left, IrExpr right) => Intrinsic(IrIntrinsicOp.StrConcat, IrType.String, left, right);

  private static IrExpr Minus(IrExpr left, IrExpr right) => Binary(IrBinaryOp.Subtract, left, right);

  private static IrExpr Equal(IrExpr left, IrExpr right) => Binary(IrBinaryOp.Equal, left, right);

  private static IrExpr Width(IrExpr text, IrExpr at) => Intrinsic(IrIntrinsicOp.StrNextCodePoint, IrType.I32, text, at);

  /// <summary>Whether the code units before a position end with a pair of surrogates, so that the code point before it is two units wide.</summary>
  private static IrExpr PairBefore(IrExpr text, IrExpr end)
    => And(Binary(IrBinaryOp.GreaterOrEqual, end, Int32(2)),
      And(UnitWithin(Unit(text, Minus(end, Int32(1))), 0xDC00, 0xDFFF), UnitWithin(Unit(text, Minus(end, Int32(2))), 0xD800, 0xDBFF)));

  private static IrExpr UnitWithin(IrExpr unit, int low, int high) {
    var u = Convert(IrType.I32, unit);
    return And(Binary(IrBinaryOp.GreaterOrEqual, u, Int32(low)), Binary(IrBinaryOp.LessOrEqual, u, Int32(high)));
  }

  private static IrStmt Append(IrLocal result, IrExpr value) => Assign(result, Concat(Ref(result), value));

  /// <summary><c>sep.join(xs)</c> of a <c>list[str]</c>.</summary>
  public IrCall StrJoin(IrExpr separator, IrExpr list)
    => this.Call("PyStrJoin", IrType.String, [separator, list], name => {
      var listType = IrType.List(IrType.String);
      var (sep, xs, result, i) = (Local("sep", IrType.String), Local("xs", listType), Local("result", IrType.String), Local("i", IrType.I32));
      return Function(name, IrType.String, [sep, xs], [result, i],
        new IrDeclare(result, new IrStrConst("")),
        new IrDeclare(i, Int32(0)),
        Counted(i, Count(Ref(xs)),
          If(Binary(IrBinaryOp.Greater, Ref(i), Int32(0)), Append(result, Ref(sep))),
          Append(result, Get(Ref(xs), Ref(i), IrType.String))),
        Return(Ref(result)));
    });

  /// <summary>
  /// <c>sep.join(xs)</c> of a list of variants (#2135): every item that holds no <c>str</c> raises
  /// <c>TypeError</c> naming its position and its type, as CPython's <c>stringlib</c> join does.
  /// </summary>
  public IrCall StrJoinVariants(IrExpr separator, IrExpr list, DeclaredException error)
    => this.Call($"PyStrJoinVariants_{error.Type.Name}", IrType.String, [separator, list], name => {
      var listType = IrType.List(IrType.Variant);
      var (sep, xs, result, i) = (Local("sep", IrType.String), Local("xs", listType), Local("result", IrType.String), Local("i", IrType.I32));
      var item = Get(Ref(xs), Ref(i), IrType.Variant);
      var message = Concat(Concat(Concat(new IrStrConst("sequence item "), new IrIntrinsic(IrIntrinsicOp.FormatEcma, IrType.String, [Ref(i)])), new IrStrConst(": expected str instance, ")),
        Concat(new IrCall(Semantics.PyHelpers.TypeName, IrType.String, [item]), new IrStrConst(" found")));
      return Function(name, IrType.String, [sep, xs], [result, i],
        new IrDeclare(result, new IrStrConst("")),
        new IrDeclare(i, Int32(0)),
        Counted(i, Count(Ref(xs)),
          If(Not(Equal(new IrCall(Semantics.PyHelpers.Kind, IrType.I32, [item]), Int32(Semantics.PyHelpers.KindStr))), error.Raise(message)),
          If(Binary(IrBinaryOp.Greater, Ref(i), Int32(0)), Append(result, Ref(sep))),
          Append(result, new IrVariantValue(item, IrVariantTag.String))),
        Return(Ref(result)));
    });

  /// <summary>
  /// <c>s.split(sep, maxsplit)</c> with a separator: the parts between its occurrences left to right,
  /// at most <c>maxsplit</c> splits where it is not negative; an empty separator raises <c>ValueError</c>.
  /// </summary>
  public IrCall StrSplit(IrExpr text, IrExpr separator, IrExpr limit)
    => this.Call("PyStrSplit", IrType.List(IrType.String), [text, separator, limit], name => {
      var listType = IrType.List(IrType.String);
      var (s, sep, max, parts, start, at, splits) = (Local("text", IrType.String), Local("sep", IrType.String), Local("maxsplit", IrType.I64), Local("parts", listType),
        Local("start", IrType.I32), Local("at", IrType.I32), Local("splits", IrType.I64));
      return Function(name, listType, [s, sep, max], [parts, start, at, splits],
        If(Equal(Units(Ref(sep)), Int32(0)), Raise(IrExceptionClass.ArgumentException, "empty separator")),
        new IrDeclare(parts, NewList(listType)),
        new IrDeclare(start, Int32(0)),
        new IrDeclare(at, Int32(0)),
        new IrDeclare(splits, Int(0)),
        new IrWhile(Or(Less(Ref(max), Int(0)), Less(Ref(splits), Ref(max))), Block(
          Assign(at, Intrinsic(IrIntrinsicOp.StrIndexOf, IrType.I32, Ref(s), Ref(sep), Ref(start))),
          If(Less(Ref(at), Int32(0)), new IrBreak()),
          Add(Ref(parts), Sub(Ref(s), Ref(start), Minus(Ref(at), Ref(start)))),
          Assign(start, Plus(Ref(at), Units(Ref(sep)))),
          Assign(splits, Plus(Ref(splits), Int(1))))),
        Add(Ref(parts), Rest(Ref(s), Ref(start))),
        Return(Ref(parts)));
    });

  /// <summary><c>s.rsplit(sep, maxsplit)</c> with a separator: as <c>split</c>, the splits counted from the right.</summary>
  public IrCall StrRSplit(IrExpr text, IrExpr separator, IrExpr limit)
    => this.Call("PyStrRSplit", IrType.List(IrType.String), [text, separator, limit], name => {
      var listType = IrType.List(IrType.String);
      var (s, sep, max, parts, end, at, splits) = (Local("text", IrType.String), Local("sep", IrType.String), Local("maxsplit", IrType.I64), Local("parts", listType),
        Local("end", IrType.I32), Local("at", IrType.I32), Local("splits", IrType.I64));
      return Function(name, listType, [s, sep, max], [parts, end, at, splits],
        If(Equal(Units(Ref(sep)), Int32(0)), Raise(IrExceptionClass.ArgumentException, "empty separator")),
        new IrDeclare(parts, NewList(listType)),
        new IrDeclare(end, Units(Ref(s))),
        new IrDeclare(at, Int32(0)),
        new IrDeclare(splits, Int(0)),
        new IrWhile(And(Or(Less(Ref(max), Int(0)), Less(Ref(splits), Ref(max))), Binary(IrBinaryOp.GreaterOrEqual, Ref(end), Units(Ref(sep)))), Block(
          Assign(at, Intrinsic(IrIntrinsicOp.StrLastIndexOf, IrType.I32, Ref(s), Ref(sep), Minus(Ref(end), Units(Ref(sep))))),
          If(Less(Ref(at), Int32(0)), new IrBreak()),
          Add(Ref(parts), Sub(Ref(s), Plus(Ref(at), Units(Ref(sep))), Minus(Ref(end), Plus(Ref(at), Units(Ref(sep)))))),
          Assign(end, Ref(at)),
          Assign(splits, Plus(Ref(splits), Int(1))))),
        Add(Ref(parts), Sub(Ref(s), Int32(0), Ref(end))),
        Return(this.Reversed(Ref(parts))));
    });

  /// <summary>
  /// <c>s.split()</c> and <c>s.split(None, maxsplit)</c>: the runs of what is not white space; after
  /// <c>maxsplit</c> splits the rest, its leading white space dropped and its trailing kept.
  /// </summary>
  public IrCall StrSplitSpace(IrExpr text, IrExpr limit)
    => this.Call("PyStrSplitSpace", IrType.List(IrType.String), [text, limit], name => {
      var listType = IrType.List(IrType.String);
      var (s, max, parts, i, j, n, splits) = (Local("text", IrType.String), Local("maxsplit", IrType.I64), Local("parts", listType),
        Local("i", IrType.I32), Local("j", IrType.I32), Local("n", IrType.I32), Local("splits", IrType.I64));
      IrStmt SkipSpace() => new IrWhile(And(Less(Ref(i), Ref(n)), Space(Unit(Ref(s), Ref(i)))), Block(Assign(i, Plus(Ref(i), Int32(1)))));
      return Function(name, listType, [s, max], [parts, i, j, n, splits],
        new IrDeclare(parts, NewList(listType)),
        new IrDeclare(n, Units(Ref(s))),
        new IrDeclare(i, Int32(0)),
        new IrDeclare(j, Int32(0)),
        new IrDeclare(splits, Int(0)),
        SkipSpace(),
        new IrWhile(Less(Ref(i), Ref(n)), Block(
          If(And(Binary(IrBinaryOp.GreaterOrEqual, Ref(max), Int(0)), Equal(Ref(splits), Ref(max))), Block(
            Add(Ref(parts), Rest(Ref(s), Ref(i))),
            new IrBreak())),
          Assign(j, Ref(i)),
          new IrWhile(And(Less(Ref(j), Ref(n)), Not(Space(Unit(Ref(s), Ref(j))))), Block(Assign(j, Plus(Ref(j), Int32(1))))),
          Add(Ref(parts), Sub(Ref(s), Ref(i), Minus(Ref(j), Ref(i)))),
          Assign(splits, Plus(Ref(splits), Int(1))),
          Assign(i, Ref(j)),
          SkipSpace())),
        Return(Ref(parts)));
    });

  /// <summary><c>s.rsplit()</c> and <c>s.rsplit(None, maxsplit)</c>: as <c>split()</c>, the splits counted from the right.</summary>
  public IrCall StrRSplitSpace(IrExpr text, IrExpr limit)
    => this.Call("PyStrRSplitSpace", IrType.List(IrType.String), [text, limit], name => {
      var listType = IrType.List(IrType.String);
      var (s, max, parts, i, j, splits) = (Local("text", IrType.String), Local("maxsplit", IrType.I64), Local("parts", listType),
        Local("i", IrType.I32), Local("j", IrType.I32), Local("splits", IrType.I64));
      IrStmt SkipSpace() => new IrWhile(And(Binary(IrBinaryOp.Greater, Ref(i), Int32(0)), Space(Unit(Ref(s), Minus(Ref(i), Int32(1))))), Block(Assign(i, Minus(Ref(i), Int32(1)))));
      return Function(name, listType, [s, max], [parts, i, j, splits],
        new IrDeclare(parts, NewList(listType)),
        new IrDeclare(i, Units(Ref(s))),
        new IrDeclare(j, Int32(0)),
        new IrDeclare(splits, Int(0)),
        SkipSpace(),
        new IrWhile(Binary(IrBinaryOp.Greater, Ref(i), Int32(0)), Block(
          If(And(Binary(IrBinaryOp.GreaterOrEqual, Ref(max), Int(0)), Equal(Ref(splits), Ref(max))), Block(
            Add(Ref(parts), Sub(Ref(s), Int32(0), Ref(i))),
            new IrBreak())),
          Assign(j, Ref(i)),
          new IrWhile(And(Binary(IrBinaryOp.Greater, Ref(j), Int32(0)), Not(Space(Unit(Ref(s), Minus(Ref(j), Int32(1)))))), Block(Assign(j, Minus(Ref(j), Int32(1))))),
          Add(Ref(parts), Sub(Ref(s), Ref(j), Minus(Ref(i), Ref(j)))),
          Assign(splits, Plus(Ref(splits), Int(1))),
          Assign(i, Ref(j)),
          SkipSpace())),
        Return(this.Reversed(Ref(parts))));
    });

  /// <summary>A new list of the strings of one in the reverse order.</summary>
  private IrCall Reversed(IrExpr list)
    => this.Call("PyStrListReversed", IrType.List(IrType.String), [list], name => {
      var listType = IrType.List(IrType.String);
      var (xs, result, i) = (Local("xs", listType), Local("result", listType), Local("i", IrType.I32));
      return Function(name, listType, [xs], [result, i],
        new IrDeclare(result, NewList(listType)),
        new IrDeclare(i, Minus(Count(Ref(xs)), Int32(1))),
        new IrWhile(Binary(IrBinaryOp.GreaterOrEqual, Ref(i), Int32(0)), Block(
          Add(Ref(result), Get(Ref(xs), Ref(i), IrType.String)),
          Assign(i, Minus(Ref(i), Int32(1))))),
        Return(Ref(result)));
    });

  /// <summary>
  /// <c>s.replace(old, new, count)</c>: the occurrences of <c>old</c> left to right, at most
  /// <c>count</c> of them where it is not negative; an empty <c>old</c> stands before every code point
  /// and at the end.
  /// </summary>
  public IrCall StrReplace(IrExpr text, IrExpr old, IrExpr replacement, IrExpr count)
    => this.Call("PyStrReplace", IrType.String, [text, old, replacement, count], name => {
      var (s, o, r, max, result, start, at, done, width) = (Local("text", IrType.String), Local("old", IrType.String), Local("new", IrType.String), Local("count", IrType.I64),
        Local("result", IrType.String), Local("start", IrType.I32), Local("at", IrType.I32), Local("done", IrType.I64), Local("width", IrType.I32));
      IrExpr More() => Or(Less(Ref(max), Int(0)), Less(Ref(done), Ref(max)));
      return Function(name, IrType.String, [s, o, r, max], [result, start, at, done, width],
        new IrDeclare(result, new IrStrConst("")),
        new IrDeclare(start, Int32(0)),
        new IrDeclare(at, Int32(0)),
        new IrDeclare(done, Int(0)),
        new IrDeclare(width, Int32(0)),
        If(Equal(Units(Ref(o)), Int32(0)), Block(
          If(More(), Block(Append(result, Ref(r)), Assign(done, Plus(Ref(done), Int(1))))),
          new IrWhile(Less(Ref(start), Units(Ref(s))), Block(
            Assign(width, Width(Ref(s), Ref(start))),
            Append(result, Sub(Ref(s), Ref(start), Ref(width))),
            Assign(start, Plus(Ref(start), Ref(width))),
            If(More(), Block(Append(result, Ref(r)), Assign(done, Plus(Ref(done), Int(1))))))),
          Return(Ref(result)))),
        new IrWhile(More(), Block(
          Assign(at, Intrinsic(IrIntrinsicOp.StrIndexOf, IrType.I32, Ref(s), Ref(o), Ref(start))),
          If(Less(Ref(at), Int32(0)), new IrBreak()),
          Append(result, Sub(Ref(s), Ref(start), Minus(Ref(at), Ref(start)))),
          Append(result, Ref(r)),
          Assign(start, Plus(Ref(at), Units(Ref(o)))),
          Assign(done, Plus(Ref(done), Int(1))))),
        Return(Concat(Ref(result), Rest(Ref(s), Ref(start)))));
    });

  /// <summary>
  /// <c>s.strip()</c>, <c>s.lstrip()</c> and <c>s.rstrip()</c>: without the code points at the ends
  /// that are Python's white space, or, with <c>chars</c>, that <c>chars</c> holds.
  /// </summary>
  /// <param name="text">The string.</param>
  /// <param name="chars">The code points to strip, or <see langword="null"/> for white space.</param>
  /// <param name="start">Whether to strip at the start.</param>
  /// <param name="end">Whether to strip at the end.</param>
  public IrCall StrStrip(IrExpr text, IrExpr? chars, bool start, bool end) {
    var key = $"PyStr{(start && end ? "" : start ? "L" : "R")}Strip{(chars is null ? "" : "Chars")}";
    return this.Call(key, IrType.String, chars is null ? [text] : [text, chars], name => {
      var (s, c, i, j, width) = (Local("text", IrType.String), Local("chars", IrType.String), Local("i", IrType.I32), Local("j", IrType.I32), Local("width", IrType.I32));
      // White space is never a surrogate, so one code unit decides it; chars may hold any code point.
      IrExpr StripsAt(IrExpr at, IrExpr wide) => chars is null ? Space(Unit(Ref(s), at)) : this.HasPoint(Ref(c), Sub(Ref(s), at, wide));
      var body = new List<IrStmt> {
        new IrDeclare(i, Int32(0)),
        new IrDeclare(j, Units(Ref(s))),
        new IrDeclare(width, Int32(1))
      };
      if (start)
        body.Add(new IrWhile(Less(Ref(i), Ref(j)), Block(
          Assign(width, chars is null ? Int32(1) : Width(Ref(s), Ref(i))),
          If(Not(StripsAt(Ref(i), Ref(width))), new IrBreak()),
          Assign(i, Plus(Ref(i), Ref(width))))));
      if (end)
        body.Add(new IrWhile(Less(Ref(i), Ref(j)), Block(
          Assign(width, chars is null ? Int32(1) : Choose(PairBefore(Ref(s), Ref(j)), Int32(2), Int32(1))),
          If(Not(StripsAt(Minus(Ref(j), Ref(width)), Ref(width))), new IrBreak()),
          Assign(j, Minus(Ref(j), Ref(width))))));
      body.Add(Return(Sub(Ref(s), Ref(i), Minus(Ref(j), Ref(i)))));
      return Function(name, IrType.String, chars is null ? [s] : [s, c], [i, j, width], body);
    });
  }

  /// <summary>Whether a str holds a code point, given as the str of it, compared code point by code point so that half a pair never matches.</summary>
  private IrCall HasPoint(IrExpr chars, IrExpr point)
    => this.Call("PyStrHasPoint", IrType.Bool, [chars, point], name => {
      var (c, p, at, width) = (Local("chars", IrType.String), Local("point", IrType.String), Local("at", IrType.I32), Local("width", IrType.I32));
      return Function(name, IrType.Bool, [c, p], [at, width],
        new IrDeclare(at, Int32(0)),
        new IrDeclare(width, Int32(0)),
        new IrWhile(Less(Ref(at), Units(Ref(c))), Block(
          Assign(width, Width(Ref(c), Ref(at))),
          If(Intrinsic(IrIntrinsicOp.StrEquals, IrType.Bool, Sub(Ref(c), Ref(at), Ref(width)), Ref(p)), Return(Bool(true))),
          Assign(at, Plus(Ref(at), Ref(width))))),
        Return(Bool(false)));
    });

  /// <summary>The code unit at which a code point starts, the length in code units for one at or past the end.</summary>
  private IrCall Offset(IrExpr text, IrExpr point)
    => this.Call("PyStrOffset", IrType.I32, [text, point], name => {
      var (s, k, at, i) = (Local("text", IrType.String), Local("point", IrType.I64), Local("at", IrType.I32), Local("i", IrType.I64));
      return Function(name, IrType.I32, [s, k], [at, i],
        new IrDeclare(at, Int32(0)),
        new IrDeclare(i, Int(0)),
        new IrWhile(And(Less(Ref(i), Ref(k)), Less(Ref(at), Units(Ref(s)))), Block(
          Assign(at, Plus(Ref(at), Width(Ref(s), Ref(at)))),
          Assign(i, Plus(Ref(i), Int(1))))),
        Return(Ref(at)));
    });

  /// <summary>
  /// <c>s.startswith(p, start, end)</c> and <c>s.endswith(p, start, end)</c>: whether <c>s[start:end]</c>
  /// begins or ends with <c>p</c>, the bounds taken as a slice takes them, in code points. As CPython's
  /// <c>tailmatch</c>, a prefix longer than the slice never matches, so a start past the end refuses
  /// even the empty prefix.
  /// </summary>
  public IrCall StrMatches(IrExpr text, IrExpr affix, IrExpr start, IrExpr end, bool atEnd)
    => this.Call(atEnd ? "PyStrEndsWith" : "PyStrStartsWith", IrType.Bool, [text, affix, start, end], name => {
      var (s, p, from, to, n, m, a, b) = (Local("text", IrType.String), Local("affix", IrType.String), Local("start", IrType.I64), Local("end", IrType.I64),
        Local("n", IrType.I64), Local("m", IrType.I64), Local("a", IrType.I32), Local("b", IrType.I32));
      return Function(name, IrType.Bool, [s, p, from, to], [n, m, a, b],
        new IrDeclare(n, this.CodePointCount(Ref(s))),
        new IrDeclare(m, this.CodePointCount(Ref(p))),
        new IrIf(Binary(IrBinaryOp.Greater, Ref(to), Ref(n)), Block(Assign(to, Ref(n))), Block(If(Less(Ref(to), Int(0)), Assign(to, Plus(Ref(to), Ref(n)))))),
        If(Less(Ref(to), Int(0)), Assign(to, Int(0))),
        If(Less(Ref(from), Int(0)), Assign(from, Plus(Ref(from), Ref(n)))),
        If(Less(Ref(from), Int(0)), Assign(from, Int(0))),
        If(Less(Minus(Ref(to), Ref(from)), Ref(m)), Return(Bool(false))),
        new IrDeclare(a, this.Offset(Ref(s), Ref(from))),
        new IrDeclare(b, this.Offset(Ref(s), Ref(to))),
        Return(Intrinsic(atEnd ? IrIntrinsicOp.StrEndsWith : IrIntrinsicOp.StrStartsWith, IrType.Bool, Sub(Ref(s), Ref(a), Minus(Ref(b), Ref(a))), Ref(p))));
    });

  /// <summary><c>s.startswith((a, b, …), …)</c> and <c>s.endswith(…)</c>: whether any of the affixes, held by a list, matches; none does where there is none.</summary>
  public IrCall StrMatchesAny(IrExpr text, IrExpr affixes, IrExpr start, IrExpr end, bool atEnd)
    => this.Call(atEnd ? "PyStrEndsWithAny" : "PyStrStartsWithAny", IrType.Bool, [text, affixes, start, end], name => {
      var listType = IrType.List(IrType.String);
      var (s, xs, from, to, i) = (Local("text", IrType.String), Local("affixes", listType), Local("start", IrType.I64), Local("end", IrType.I64), Local("i", IrType.I32));
      return Function(name, IrType.Bool, [s, xs, from, to], [i],
        new IrDeclare(i, Int32(0)),
        Counted(i, Count(Ref(xs)), If(this.StrMatches(Ref(s), Get(Ref(xs), Ref(i), IrType.String), Ref(from), Ref(to), atEnd), Return(Bool(true)))),
        Return(Bool(false)));
    });

}
