using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Acornima.Ast;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.JavaScript;

/// <summary>
/// <c>replace</c> and <c>replaceAll</c> with a regular-expression literal every match of which is one code
/// unit of a class or a maximal run of them (#2473; ECMA-262 §22.1.3.19, §22.1.3.20, §22.2.6.11): a walk
/// over the code units of the subject, built as a function of the module per pattern, which replaces each
/// match by the replacement - every match with the flag <c>g</c>, the first one without. Which patterns
/// are of that shape is <see cref="RegexOperations.UnitClass"/>'s to say, and one anchored at one end is a walk from that end
/// (<see cref="RegexOperations.Anchored"/>, #2854); any other pattern, a replacement
/// that is no constant and a <c>$</c> pattern other than <c>$$</c> are refused by name.
/// </summary>
internal sealed partial class Lowering {

  private readonly Dictionary<(string Ranges, bool Run, bool Global), string> _unitReplacements = [];

  private IrExpr ReplaceUnits(CallExpression call, IrExpr text, string method, RegExpLiteral expression) {
    var (pattern, flags) = (expression.RegExp.Pattern, expression.RegExp.Flags);
    var global = flags.Contains('g');
    if (method == "replaceAll" && !global)
      throw this.Unsupported(expression, "replaceAll with a regular expression without the flag g, which throws a TypeError");

    (IReadOnlyList<(char First, char Last)> Ranges, bool Run)? units;
    (bool AtEnd, IReadOnlyList<(IReadOnlyList<(char First, char Last)> Ranges, int Min, int? Max)> Atoms)? anchored;
    try {
      var bare = flags.Replace("g", "", System.StringComparison.Ordinal);
      units = RegexOperations.UnitClass(pattern, bare);
      anchored = units is null ? RegexOperations.Anchored(pattern, bare) : null;
    } catch (ArgumentException refused) {
      throw this.Unsupported(expression, $"a regular expression with {refused.Message}");
    }

    if (units is null && anchored is null)
      throw this.Unsupported(expression, $"{method} with a regular expression that matches more than one class of code units");

    var replacementNode = call.Arguments[1];
    var written = replacementNode switch {
      StringLiteral literal => literal.Value,
      TemplateLiteral { Expressions.Count: 0 } template => template.Quasis[0].Value.Cooked,
      _ => null
    } ?? throw this.Unsupported(replacementNode, $"{method} with a replacement that is no constant, which may hold a $ pattern");

    var replacement = new StringBuilder();
    for (var index = 0; index < written.Length; ++index)
      if (written[index] != '$' || index + 1 == written.Length)
        replacement.Append(written[index]);
      else if (written[index + 1] == '$') {
        replacement.Append('$');
        ++index;
      } else if (written[index + 1] is '&' or '`' or '\'' or >= '0' and <= '9' or '<')
        throw this.Unsupported(replacementNode, $"{method} of a regular expression with the pattern ${written[index + 1]} in its replacement");
      else
        replacement.Append('$');

    if (anchored is { } ends)
      return new IrCall(this.AnchoredReplacement(ends.AtEnd, ends.Atoms, global), _str, [text, new IrStrConst(replacement.ToString())]);

    var shape = units!.Value;
    // A class of no code unit, [^\s\S] or [], matches nothing: the subject stays as it is.
    return shape.Ranges.Count == 0 ? text : new IrCall(this.UnitReplacement(shape.Ranges, shape.Run, global), _str, [text, new IrStrConst(replacement.ToString())]);
  }

  /// <summary>
  /// The function <c>(str s, str r) → str</c> that replaces in <c>s</c> each code unit of the ranges - or each
  /// maximal run of them with <paramref name="run"/> - by <c>r</c>, every one with <paramref name="global"/>, else the first.
  /// </summary>
  private string UnitReplacement(IReadOnlyList<(char First, char Last)> ranges, bool run, bool global) {
    var key = (string.Join(",", ranges.Select(range => $"{(int)range.First:X}-{(int)range.Last:X}")), run, global);
    if (this._unitReplacements.TryGetValue(key, out var known))
      return known;

    var name = this._unitReplacements[key] = $"$replace{this._unitReplacements.Count}";
    var (subject, by) = (new IrLocal("s", _str), new IrLocal("r", _str));
    var (result, at, count, unit, done) = (new IrLocal("o", _str), new IrLocal("i", IrType.I32), new IrLocal("n", IrType.I32), new IrLocal("u", IrType.I32), new IrLocal("d", IrType.Bool));
    IrExpr Ref(IrLocal local) => new IrLocalRef(local);
    IrExpr Binary(IrBinaryOp op, IrExpr left, IrExpr right) => new IrBinary(op, left, right);
    IrExpr Unit(IrExpr index) => new IrConvert(IrType.I32, Str(IrIntrinsicOp.StrCodeUnitAt, IrType.U16, Ref(subject), index));
    IrExpr Matches(IrExpr value) => ranges.Select(range => range.First == range.Last
          ? Binary(IrBinaryOp.Equal, value, I32(range.First))
          : Binary(IrBinaryOp.LogicalAnd, Binary(IrBinaryOp.LessOrEqual, I32(range.First), value), Binary(IrBinaryOp.LessOrEqual, value, I32(range.Last))))
        .Aggregate((left, right) => Binary(IrBinaryOp.LogicalOr, left, right));
    IrStmt Set(IrLocal local, IrExpr to) => new IrAssign(local, to);
    IrStmt Step() => Set(at, Binary(IrBinaryOp.Add, Ref(at), I32(1)));

    var replaced = new List<IrStmt> { Set(result, Str(IrIntrinsicOp.StrConcat, _str, Ref(result), Ref(by))), Step() };
    if (run)
      replaced.Add(new IrWhile(Binary(IrBinaryOp.LogicalAnd, Binary(IrBinaryOp.Less, Ref(at), Ref(count)), Matches(Unit(Ref(at)))), new IrBlock([Step()])));
    if (!global)
      replaced.Add(Set(done, new IrConst(IrType.Bool, 1)));

    IrExpr test = global ? Matches(Ref(unit)) : Binary(IrBinaryOp.LogicalAnd, new IrUnary(IrUnaryOp.LogicalNot, Ref(done)), Matches(Ref(unit)));
    // Only a replacement of the first match keeps track of whether it was made.
    IrStmt[] first = global ? [] : [new IrDeclare(done, new IrConst(IrType.Bool, 0))];
    IrStmt[] body = [
      new IrDeclare(result, new IrStrConst("")),
      new IrDeclare(at, I32(0)),
      new IrDeclare(count, Str(IrIntrinsicOp.StrLength, IrType.I32, Ref(subject))),
      .. first,
      new IrWhile(Binary(IrBinaryOp.Less, Ref(at), Ref(count)), new IrBlock([
        new IrDeclare(unit, Unit(Ref(at))),
        new IrIf(test, new IrBlock(replaced), new IrBlock([
          Set(result, Str(IrIntrinsicOp.StrConcat, _str, Ref(result), Str(IrIntrinsicOp.StrSubstring, _str, Ref(subject), Ref(at), I32(1)))),
          Step()
        ]))
      ])),
      new IrReturn(Ref(result))
    ];
    this.Callbacks.Add(new IrFunction(name, false, _str, [subject, by], [result, at, count, .. global ? new IrLocal[0] : [done], unit], new IrBlock(body)));
    return name;
  }

  private readonly Dictionary<string, string> _anchoredReplacements = [];

  /// <summary>
  /// The function <c>(str s, str r) → str</c> that replaces the match of a pattern anchored at one end (#2854,
  /// <see cref="RegexOperations.Anchored"/>) by <c>r</c>. At the start the atoms take, in order, as many code units as each may, and
  /// one that takes fewer than its count leaves <c>s</c> as it is. At the end the one atom takes the run that ends <c>s</c>, as long as
  /// it may; with <paramref name="global"/> an atom that may match nothing matches once more at the end after a run it took,
  /// as <c>"a==".replace(/=*$/g, "x")</c> is <c>"axx"</c>. With <c>^</c> the flag <c>g</c> changes nothing.
  /// </summary>
  private string AnchoredReplacement(bool atEnd, IReadOnlyList<(IReadOnlyList<(char First, char Last)> Ranges, int Min, int? Max)> atoms, bool global) {
    var key = $"{atEnd}:{global && atEnd}:" + string.Join(";", atoms.Select(atom => string.Join(",", atom.Ranges.Select(range => $"{(int)range.First:X}-{(int)range.Last:X}")) + $"{{{atom.Min},{atom.Max}}}"));
    if (this._anchoredReplacements.TryGetValue(key, out var known))
      return known;

    var name = this._anchoredReplacements[key] = $"$replaceAnchored{this._anchoredReplacements.Count}";
    var (subject, by) = (new IrLocal("s", _str), new IrLocal("r", _str));
    var (at, count, taken) = (new IrLocal("i", IrType.I32), new IrLocal("n", IrType.I32), new IrLocal("c", IrType.I32));
    IrExpr Ref(IrLocal local) => new IrLocalRef(local);
    IrExpr Binary(IrBinaryOp op, IrExpr left, IrExpr right) => new IrBinary(op, left, right);
    IrExpr Unit(IrExpr index) => new IrConvert(IrType.I32, Str(IrIntrinsicOp.StrCodeUnitAt, IrType.U16, Ref(subject), index));
    IrExpr Matches(IReadOnlyList<(char First, char Last)> ranges, IrExpr value) => ranges.Count == 0 ? new IrConst(IrType.Bool, 0) : ranges.Select(range => range.First == range.Last
          ? Binary(IrBinaryOp.Equal, value, I32(range.First))
          : Binary(IrBinaryOp.LogicalAnd, Binary(IrBinaryOp.LessOrEqual, I32(range.First), value), Binary(IrBinaryOp.LessOrEqual, value, I32(range.Last))))
        .Aggregate((left, right) => Binary(IrBinaryOp.LogicalOr, left, right));
    IrStmt Set(IrLocal local, IrExpr to) => new IrAssign(local, to);
    IrStmt Unchanged(IrExpr fewer) => new IrIf(fewer, new IrBlock([new IrReturn(Ref(subject))]), null);
    IrExpr Substring(IrExpr from, IrExpr length) => Str(IrIntrinsicOp.StrSubstring, _str, Ref(subject), from, length);
    IrExpr Concat(IrExpr left, IrExpr right) => Str(IrIntrinsicOp.StrConcat, _str, left, right);

    var body = new List<IrStmt> { new IrDeclare(count, Str(IrIntrinsicOp.StrLength, IrType.I32, Ref(subject))) };
    var locals = new List<IrLocal> { count, at };
    if (atEnd) {
      var (ranges, min, max) = atoms[0];
      // The run that ends the subject, as long as the atom may take; n - i code units of it.
      IrExpr more = Binary(IrBinaryOp.Greater, Ref(at), I32(0));
      if (max is { } most)
        more = Binary(IrBinaryOp.LogicalAnd, more, Binary(IrBinaryOp.Less, Binary(IrBinaryOp.Subtract, Ref(count), Ref(at)), I32(most)));
      body.Add(new IrDeclare(at, Ref(count)));
      body.Add(new IrWhile(Binary(IrBinaryOp.LogicalAnd, more, Matches(ranges, Unit(Binary(IrBinaryOp.Subtract, Ref(at), I32(1))))),
        new IrBlock([Set(at, Binary(IrBinaryOp.Subtract, Ref(at), I32(1)))])));
      if (min > 0)
        body.Add(Unchanged(Binary(IrBinaryOp.Less, Binary(IrBinaryOp.Subtract, Ref(count), Ref(at)), I32(min))));
      IrExpr replaced = Concat(Substring(I32(0), Ref(at)), Ref(by));
      if (global && min == 0)
        body.Add(new IrIf(Binary(IrBinaryOp.Less, Ref(at), Ref(count)), new IrBlock([new IrReturn(Concat(replaced, Ref(by)))]), null));
      body.Add(new IrReturn(replaced));
    } else {
      locals.Add(taken);
      body.Add(new IrDeclare(at, I32(0)));
      body.Add(new IrDeclare(taken, I32(0)));
      foreach (var (ranges, min, max) in atoms) {
        IrExpr more = Binary(IrBinaryOp.Less, Ref(at), Ref(count));
        if (max is { } most)
          more = Binary(IrBinaryOp.LogicalAnd, Binary(IrBinaryOp.Less, Ref(taken), I32(most)), more);
        body.Add(Set(taken, I32(0)));
        body.Add(new IrWhile(Binary(IrBinaryOp.LogicalAnd, more, Matches(ranges, Unit(Ref(at)))),
          new IrBlock([Set(at, Binary(IrBinaryOp.Add, Ref(at), I32(1))), Set(taken, Binary(IrBinaryOp.Add, Ref(taken), I32(1)))])));
        if (min > 0)
          body.Add(Unchanged(Binary(IrBinaryOp.Less, Ref(taken), I32(min))));
      }

      body.Add(new IrReturn(Concat(Ref(by), Substring(Ref(at), Binary(IrBinaryOp.Subtract, Ref(count), Ref(at))))));
    }

    this.Callbacks.Add(new IrFunction(name, false, _str, [subject, by], locals, new IrBlock(body)));
    return name;
  }

  private readonly Dictionary<(string Ranges, bool Run), string> _unitSplits = [];

  /// <summary>
  /// <c>split</c> by a regular-expression literal every match of which is one code unit of a class or a maximal run of them (#2743;
  /// ECMA-262 §22.1.3.23, §22.2.6.14): the pieces between the matches, an empty one before a match at the start and after one at
  /// the end, the whole string where nothing matches. No match is empty, so no piece stands between two code units of one match.
  /// </summary>
  private IrExpr SplitUnits(IrExpr text, RegExpLiteral expression) {
    var (pattern, flags) = (expression.RegExp.Pattern, expression.RegExp.Flags);
    (IReadOnlyList<(char First, char Last)> Ranges, bool Run)? units;
    try {
      units = RegexOperations.UnitClass(pattern, flags.Replace("g", "", System.StringComparison.Ordinal));
    } catch (ArgumentException refused) {
      throw this.Unsupported(expression, $"a regular expression with {refused.Message}");
    }

    if (units is not { } shape)
      throw this.Unsupported(expression, "split with a regular expression that matches more than one class of code units");

    return new IrCall(this.UnitSplit(shape.Ranges, shape.Run), IrType.Array(_str), [text]);
  }

  /// <summary>The function <c>(str s) → str[]</c> that splits <c>s</c> at each code unit of the ranges, or each maximal run of them with <paramref name="run"/>.</summary>
  private string UnitSplit(IReadOnlyList<(char First, char Last)> ranges, bool run) {
    var key = (string.Join(",", ranges.Select(range => $"{(int)range.First:X}-{(int)range.Last:X}")), run);
    if (this._unitSplits.TryGetValue(key, out var known))
      return known;

    var name = this._unitSplits[key] = $"$split{this._unitSplits.Count}";
    var pieces = IrType.List(_str);
    var subject = new IrLocal("s", _str);
    var (result, at, count, start) = (new IrLocal("o", pieces), new IrLocal("i", IrType.I32), new IrLocal("n", IrType.I32), new IrLocal("p", IrType.I32));
    IrExpr Ref(IrLocal local) => new IrLocalRef(local);
    IrExpr Binary(IrBinaryOp op, IrExpr left, IrExpr right) => new IrBinary(op, left, right);
    IrExpr Unit(IrExpr index) => new IrConvert(IrType.I32, Str(IrIntrinsicOp.StrCodeUnitAt, IrType.U16, Ref(subject), index));
    IrExpr Matches(IrExpr value) => ranges.Count == 0 ? new IrConst(IrType.Bool, 0) : ranges.Select(range => range.First == range.Last
          ? Binary(IrBinaryOp.Equal, value, I32(range.First))
          : Binary(IrBinaryOp.LogicalAnd, Binary(IrBinaryOp.LessOrEqual, I32(range.First), value), Binary(IrBinaryOp.LessOrEqual, value, I32(range.Last))))
        .Aggregate((left, right) => Binary(IrBinaryOp.LogicalOr, left, right));
    IrStmt Set(IrLocal local, IrExpr to) => new IrAssign(local, to);
    IrStmt Step() => Set(at, Binary(IrBinaryOp.Add, Ref(at), I32(1)));
    IrStmt Piece() => new IrExprStmt(ListOp(IrCollectionOp.ListAdd, pieces, Ref(result), Str(IrIntrinsicOp.StrSubstring, _str, Ref(subject), Ref(start), Binary(IrBinaryOp.Subtract, Ref(at), Ref(start)))));

    var matched = new List<IrStmt> { Piece(), Step() };
    if (run)
      matched.Add(new IrWhile(Binary(IrBinaryOp.LogicalAnd, Binary(IrBinaryOp.Less, Ref(at), Ref(count)), Matches(Unit(Ref(at)))), new IrBlock([Step()])));
    matched.Add(Set(start, Ref(at)));

    IrStmt[] body = [
      new IrDeclare(result, ListOp(IrCollectionOp.ListNew, pieces)),
      new IrDeclare(at, I32(0)),
      new IrDeclare(start, I32(0)),
      new IrDeclare(count, Str(IrIntrinsicOp.StrLength, IrType.I32, Ref(subject))),
      new IrWhile(Binary(IrBinaryOp.Less, Ref(at), Ref(count)), new IrBlock([
        new IrIf(Matches(Unit(Ref(at))), new IrBlock(matched), new IrBlock([Step()]))
      ])),
      Piece(),
      new IrReturn(ListOp(IrCollectionOp.ListCopyToArray, pieces, Ref(result)))
    ];
    this.Callbacks.Add(new IrFunction(name, false, IrType.Array(_str), [subject], [result, at, count, start], new IrBlock(body)));
    return name;
  }

}
