using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.Perl.Ast;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.Perl.Lowering;

/// <summary>
/// <c>s///</c>, <c>s///g</c> and <c>s///r</c> with a constant pattern (#1975; perlop "s/PATTERN/REPLACEMENT/",
/// perlre). The pattern is compiled into functions of the module that match it by backtracking in the order
/// perlre specifies - the leftmost start, quantifiers greedy or lazy, alternatives left to right - so every
/// backend gets perl's semantics without a regular expression library of its own. Each node of the pattern
/// is a function <c>(s, i, caps) → end</c> that matches the node at <c>i</c> and then calls the function of
/// what follows it, the end of the whole match or -1. <c>caps</c> holds, one more than the position, where
/// <c>\K</c> was passed (slot 0), where each group started and ended (slots 2n and 2n+1) and where each
/// unbounded repetition of a group began its current pass; 0 is unset, and a node that fails puts back
/// what it set.
/// </summary>
internal sealed partial class PerlLowerer {

  /// <summary>The number of each pattern compiled, by its text.</summary>
  private readonly Dictionary<string, int> _patterns = new(StringComparer.Ordinal);

  /// <summary>The match whose captures <c>$1</c>…<c>$9</c> and <c>$&amp;</c> read while a replacement is lowered.</summary>
  private (IrLocal Source, IrLocal Captures, IrLocal Start, IrLocal End, int Groups)? _match;

  /// <summary>Whether a variable is a capture variable a replacement reads: <c>$1</c>…<c>$9</c> or <c>$&amp;</c>.</summary>
  private bool TryLowerCaptureVariable(PerlVariable variable, out IrExpr value) {
    value = null!;
    if (this._match is not { } match || variable.Sigil != '$' || variable.Lexical is not null)
      return false;
    var source = new IrLocalRef(match.Source);
    if (variable.Name == "&") {
      value = Substring(source, new IrLocalRef(match.Start), Sub(new IrLocalRef(match.End), new IrLocalRef(match.Start)));
      return true;
    }
    if (variable.Name is not { Length: 1 } digit || digit[0] is < '1' or > '9')
      return false;
    var group = digit[0] - '0';
    if (group > match.Groups) {
      value = new IrStrConst("");
      return true;
    }
    var begin = Slot(match.Captures, 2 * group);
    var end = Slot(match.Captures, 2 * group + 1);
    var set = new IrBinary(IrBinaryOp.LogicalAnd, new IrBinary(IrBinaryOp.Greater, begin, I32(0)), new IrBinary(IrBinaryOp.Greater, end, I32(0)));
    value = new IrConditional(set, Substring(source, Sub(begin, I32(1)), Sub(end, begin)), new IrStrConst(""));
    return true;
  }

  /// <summary>A substitution as a statement: its value is not wanted.</summary>
  private bool TryLowerSubstitutionStatement(PerlExpr expression, List<IrStmt> statements) {
    if (expression is not PerlPattern { Kind: "s" } pattern || pattern.Flags.Contains('r', StringComparison.Ordinal))
      return false;
    var (body, _) = this.LowerSubstitution(pattern);
    statements.AddRange(body);
    return true;
  }

  /// <summary>A substitution as a value: with <c>/r</c> the new string, else the number of substitutions or the empty string for none.</summary>
  private IrExpr LowerSubstitutionExpr(PerlPattern pattern) {
    var (body, value) = this.LowerSubstitution(pattern);
    return new IrBlockValue(new IrBlock(body), value);
  }

  private (List<IrStmt> Body, IrExpr Value) LowerSubstitution(PerlPattern pattern) {
    var flags = pattern.Flags;
    if (flags.FirstOrDefault(flag => flag is not ('g' or 'r')) is var other and not '\0')
      throw this.Fail(PerlFrontend.StringUnsupported, $"subst with the flag /{other}");
    if (pattern.Negated)
      throw this.Fail(PerlFrontend.StringUnsupported, "subst bound with !~");
    if (pattern.Pattern is not PerlString { Value: var text })
      throw this.Fail(PerlFrontend.StringUnsupported, "subst with a pattern built at run time");
    // An empty pattern is the last pattern that matched (perlop), which only the run knows.
    if (text.Length == 0)
      throw this.Fail(PerlFrontend.StringUnsupported, "subst with the empty pattern, which reuses the last successful match");
    if (pattern.Target is not { } target)
      throw this.Fail(PerlFrontend.StringUnsupported, "subst on $_");
    var global = flags.Contains('g', StringComparison.Ordinal);
    var returnsCopy = flags.Contains('r', StringComparison.Ordinal);
    if (!returnsCopy && target is not (PerlVariable { Sigil: '$' } or PerlElement))
      throw this.Fail(PerlFrontend.StringUnsupported, "subst of a target that is not a variable or an element");

    var (matcher, groups, size) = this.CompilePattern(text);
    var body = new List<IrStmt>();
    IrLocal Local(string name, IrType type, IrExpr initial) {
      var local = this.TempLocal(type, name);
      body.Add(new IrDeclare(local, initial));
      return local;
    }

    var source = Local("_subj", IrType.String, this.ToStringExpr(this.LiftExpr(target, PerlWant.Scalar)));
    var length = Local("_len", IrType.I32, new IrIntrinsic(IrIntrinsicOp.StrLength, IrType.I32, [new IrLocalRef(source)]));
    var captures = Local("_caps", IrType.Array(IrType.I32), NewCaptures(size));
    var output = Local("_out", IrType.String, new IrStrConst(""));
    var last = Local("_last", IrType.I32, I32(0));
    var position = Local("_pos", IrType.I32, I32(0));
    var count = Local("_count", IrType.I32, I32(0));
    var going = Local("_going", IrType.Bool, new IrConst(IrType.Bool, 1));
    var end = Local("_end", IrType.I32, I32(0));
    var start = Local("_start", IrType.I32, I32(0));

    var matched = new List<IrStmt> {
      new IrAssign(start, new IrConditional(new IrBinary(IrBinaryOp.Greater, Slot(captures, 0), I32(0)), Sub(Slot(captures, 0), I32(1)), new IrLocalRef(position)))
    };
    var outer = this._match;
    this._match = (source, captures, start, end, groups);
    IrExpr replacement;
    try {
      replacement = this.ToStringExpr(this.LiftExpr(pattern.Replacement!, PerlWant.Scalar));
    } finally {
      this._match = outer;
    }
    matched.Add(new IrAssign(output, new IrIntrinsic(IrIntrinsicOp.StrConcat, IrType.String, [
      new IrLocalRef(output), Substring(new IrLocalRef(source), new IrLocalRef(last), Sub(new IrLocalRef(start), new IrLocalRef(last))), replacement])));
    matched.Add(new IrAssign(last, new IrLocalRef(end)));
    matched.Add(new IrAssign(count, new IrBinary(IrBinaryOp.Add, new IrLocalRef(count), I32(1))));
    // /g restarts after the match; an empty match moves on by one code unit, as perl does.
    matched.Add(global
      ? new IrAssign(position, new IrConditional(new IrBinary(IrBinaryOp.Equal, new IrLocalRef(end), new IrLocalRef(position)),
          new IrBinary(IrBinaryOp.Add, new IrLocalRef(position), I32(1)), new IrLocalRef(end)))
      : new IrAssign(going, new IrConst(IrType.Bool, 0)));

    var pass = new List<IrStmt> {
      new IrAssign(captures, NewCaptures(size)),
      new IrAssign(end, new IrCall(matcher, IrType.I32, [new IrLocalRef(source), new IrLocalRef(position), new IrLocalRef(captures)])),
      new IrIf(new IrBinary(IrBinaryOp.Less, new IrLocalRef(end), I32(0)),
        new IrBlock([new IrAssign(position, new IrBinary(IrBinaryOp.Add, new IrLocalRef(position), I32(1)))]),
        new IrBlock(matched))
    };
    body.Add(new IrWhile(new IrBinary(IrBinaryOp.LogicalAnd, new IrLocalRef(going), new IrBinary(IrBinaryOp.LessOrEqual, new IrLocalRef(position), new IrLocalRef(length))), new IrBlock(pass)));
    IrExpr result = new IrIntrinsic(IrIntrinsicOp.StrConcat, IrType.String, [new IrLocalRef(output),
      new IrIntrinsic(IrIntrinsicOp.StrSubstring, IrType.String, [new IrLocalRef(source), new IrLocalRef(last)])]);
    if (returnsCopy)
      return (body, result);

    var store = new List<IrStmt>();
    this.StoreBack(target, result, store);
    body.Add(new IrIf(new IrBinary(IrBinaryOp.Greater, new IrLocalRef(count), I32(0)), new IrBlock(store), null));
    IrExpr value = new IrConditional(new IrBinary(IrBinaryOp.Greater, new IrLocalRef(count), I32(0)),
      this.Boxed(new IrConvert(IrType.I64, new IrLocalRef(count), IrConversion.Wrap)), this.Boxed(new IrStrConst("")));
    return (body, value);
  }

  private static IrExpr NewCaptures(int size) => new IrNewArray(IrType.Array(IrType.I32), I32(size));

  private static IrConst I32(long value) => new(IrType.I32, value);

  private static IrExpr Sub(IrExpr left, IrExpr right) => new IrBinary(IrBinaryOp.Subtract, left, right);

  private static IrExpr Slot(IrLocal captures, int index) => new IrArrayLoad(new IrLocalRef(captures), I32(index));

  private static IrExpr Substring(IrExpr source, IrExpr start, IrExpr length)
    => new IrIntrinsic(IrIntrinsicOp.StrSubstring, IrType.String, [source, start, length]);

  /// <summary>The function that matches a pattern at a position, its number of groups and the length of its capture array.</summary>
  private (string Matcher, int Groups, int Size) CompilePattern(string text) {
    PerlRegexNode root;
    int groups;
    try {
      (root, groups) = PerlRegex.Parse(text);
    } catch (FormatException unsupported) {
      throw this.Fail(PerlFrontend.StringUnsupported, $"subst with {unsupported.Message}");
    }
    if (!this._patterns.TryGetValue(text, out var number))
      this._patterns[text] = number = this._patterns.Count + 1;
    var compiler = new PatternCompiler($"PerlMatch{number}", groups);
    var matcher = compiler.Compile(root, compiler.Accept());
    foreach (var function in compiler.Functions)
      this._generated[function.Name] = function;
    return (matcher, groups, compiler.Size);
  }

  /// <summary>The functions of one pattern, built from its tree in continuation-passing order.</summary>
  private sealed class PatternCompiler(string prefix, int groups) {

    private int _count;

    /// <summary>The length of the capture array: \K, two slots per group and one per unbounded repetition of a group.</summary>
    public int Size { get; private set; } = 2 * groups + 2;

    public List<IrFunction> Functions { get; } = [];

    private readonly IrLocal _s = new("s", IrType.String);
    private readonly IrLocal _i = new("i", IrType.I32);
    private readonly IrLocal _caps = new("caps", IrType.Array(IrType.I32));

    private IrExpr S => new IrLocalRef(this._s);

    private IrExpr I => new IrLocalRef(this._i);

    private IrExpr Length => new IrIntrinsic(IrIntrinsicOp.StrLength, IrType.I32, [this.S]);

    private IrExpr At(IrExpr index) => new IrConvert(IrType.I32, new IrIntrinsic(IrIntrinsicOp.StrCodeUnitAt, IrType.U16, [this.S, index]), IrConversion.Wrap);

    private IrExpr Call(string function, IrExpr position) => new IrCall(function, IrType.I32, [this.S, position, new IrLocalRef(this._caps)]);

    private IrExpr Slot(int index) => new IrArrayLoad(new IrLocalRef(this._caps), I32(index));

    private IrStmt SetSlot(int index, IrExpr value) => new IrStore(new IrLocalRef(this._caps), I32(index), value);

    private static IrExpr And(IrExpr left, IrExpr right) => new IrBinary(IrBinaryOp.LogicalAnd, left, right);

    private static IrExpr Or(IrExpr left, IrExpr right) => new IrBinary(IrBinaryOp.LogicalOr, left, right);

    private static IrExpr Failed(IrExpr result) => new IrBinary(IrBinaryOp.Less, result, I32(0));

    private static IrStmt Return(IrExpr value) => new IrReturn(value);

    private string Function(List<IrLocal> locals, List<IrStmt> body) {
      var name = $"{prefix}_{++this._count}";
      this.Functions.Add(new IrFunction(name, false, IrType.I32, [this._s, this._i, this._caps], locals, new IrBlock(body)));
      return name;
    }

    /// <summary>The end of the match: where it got to.</summary>
    public string Accept() => this.Function([], [Return(this.I)]);

    /// <summary>The function that matches <paramref name="node"/> at its position and then <paramref name="next"/>.</summary>
    public string Compile(PerlRegexNode node, string next) {
      switch (node) {
        case PerlRegexClass set:
          return this.Function([], [
            new IrIf(And(new IrBinary(IrBinaryOp.Less, this.I, this.Length), this.Member(set, this.At(this.I))),
              new IrBlock([Return(this.Call(next, new IrBinary(IrBinaryOp.Add, this.I, I32(1))))]), null),
            Return(I32(-1))]);
        case PerlRegexSequence sequence:
          var continuation = next;
          for (var index = sequence.Items.Count - 1; index >= 0; --index)
            continuation = this.Compile(sequence.Items[index], continuation);
          return continuation;
        case PerlRegexAlternation alternation: {
          var tries = alternation.Alternatives.Select(alternative => this.Compile(alternative, next)).ToList();
          var result = new IrLocal("r", IrType.I32);
          var body = new List<IrStmt> { new IrDeclare(result, I32(-1)) };
          foreach (var attempt in tries) {
            body.Add(new IrAssign(result, this.Call(attempt, this.I)));
            body.Add(new IrIf(new IrBinary(IrBinaryOp.GreaterOrEqual, new IrLocalRef(result), I32(0)), new IrBlock([Return(new IrLocalRef(result))]), null));
          }
          body.Add(Return(I32(-1)));
          return this.Function([result], body);
        }
        case PerlRegexGroup { Number: 0 } group:
          return this.Compile(group.Body, next);
        case PerlRegexGroup group:
          return this.Saving(2 * group.Number, this.Compile(group.Body, this.Saving(2 * group.Number + 1, next)));
        case PerlRegexKeep:
          return this.Saving(0, next);
        case PerlRegexAssertion assertion:
          return this.Function([], [
            new IrIf(this.Holds(assertion.Kind), new IrBlock([Return(this.Call(next, this.I))]), null),
            Return(I32(-1))]);
        case PerlRegexLookahead look: {
          var inner = this.Compile(look.Body, this.Accept());
          var test = Failed(this.Call(inner, this.I));
          return this.Function([], [
            new IrIf(look.Negated ? new IrUnary(IrUnaryOp.LogicalNot, test) : test, new IrBlock([Return(I32(-1))]), null),
            Return(this.Call(next, this.I))]);
        }
        case PerlRegexRepeat { Body: PerlRegexClass set } repeat:
          return this.CharacterRepeat(set, repeat, next);
        case PerlRegexRepeat repeat:
          return this.GroupRepeat(repeat, next);
        default:
          throw new InvalidOperationException(node.GetType().Name);
      }
    }

    /// <summary>The function that writes the position (plus one) into a slot, calls <paramref name="next"/>, and puts the slot back where that fails.</summary>
    private string Saving(int slot, string next) {
      var old = new IrLocal("old", IrType.I32);
      var result = new IrLocal("r", IrType.I32);
      return this.Function([old, result], [
        new IrDeclare(old, this.Slot(slot)),
        this.SetSlot(slot, new IrBinary(IrBinaryOp.Add, this.I, I32(1))),
        new IrDeclare(result, this.Call(next, this.I)),
        new IrIf(Failed(new IrLocalRef(result)), new IrBlock([this.SetSlot(slot, new IrLocalRef(old))]), null),
        Return(new IrLocalRef(result))]);
    }

    /// <summary>A quantifier of one code unit: as many as it takes, then back off one at a time (greedy), or the other way round (lazy).</summary>
    private string CharacterRepeat(PerlRegexClass set, PerlRegexRepeat repeat, string next) {
      var taken = new IrLocal("n", IrType.I32);
      var tried = new IrLocal("c", IrType.I32);
      var result = new IrLocal("r", IrType.I32);
      var at = new IrBinary(IrBinaryOp.Add, this.I, new IrLocalRef(taken));
      IrExpr more = And(new IrBinary(IrBinaryOp.Less, at, this.Length), this.Member(set, this.At(at)));
      if (repeat.Max is { } max)
        more = And(new IrBinary(IrBinaryOp.Less, new IrLocalRef(taken), I32(max)), more);
      var attempt = new IrBlock([
        new IrAssign(result, this.Call(next, new IrBinary(IrBinaryOp.Add, this.I, new IrLocalRef(tried)))),
        new IrIf(new IrBinary(IrBinaryOp.GreaterOrEqual, new IrLocalRef(result), I32(0)), new IrBlock([Return(new IrLocalRef(result))]), null),
        new IrAssign(tried, new IrBinary(repeat.Greedy ? IrBinaryOp.Subtract : IrBinaryOp.Add, new IrLocalRef(tried), I32(1)))]);
      var body = new List<IrStmt> {
        new IrDeclare(taken, I32(0)),
        new IrWhile(more, new IrBlock([new IrAssign(taken, new IrBinary(IrBinaryOp.Add, new IrLocalRef(taken), I32(1)))])),
        new IrDeclare(result, I32(-1)),
        new IrDeclare(tried, repeat.Greedy ? new IrLocalRef(taken) : I32(repeat.Min)),
        new IrWhile(repeat.Greedy
          ? new IrBinary(IrBinaryOp.GreaterOrEqual, new IrLocalRef(tried), I32(repeat.Min))
          : new IrBinary(IrBinaryOp.LessOrEqual, new IrLocalRef(tried), new IrLocalRef(taken)), attempt),
        Return(I32(-1))
      };
      return this.Function([taken, result, tried], body);
    }

    /// <summary>The copies a quantifier of a group stands for: the least number one after the other, then the optional ones or a loop.</summary>
    private string GroupRepeat(PerlRegexRepeat repeat, string next) {
      const int limit = 64;
      if (repeat.Min > limit || repeat.Max - repeat.Min > limit)
        throw new FormatException($"a quantifier of a group above {limit}");
      string tail;
      if (repeat.Max is { } max) {
        tail = next;
        for (var copy = 0; copy < max - repeat.Min; ++copy)
          tail = this.Optional(repeat.Body, tail, next, repeat.Greedy);
      } else {
        tail = this.Loop(repeat.Body, next, repeat.Greedy);
      }
      for (var copy = 0; copy < repeat.Min; ++copy)
        tail = this.Compile(repeat.Body, tail);
      return tail;
    }

    /// <summary>One optional pass of a group: the group then <paramref name="further"/>, or <paramref name="next"/> without it.</summary>
    private string Optional(PerlRegexNode body, string further, string next, bool greedy) {
      var pass = this.Compile(body, further);
      var result = new IrLocal("r", IrType.I32);
      var (first, second) = greedy ? (pass, next) : (next, pass);
      return this.Function([result], [
        new IrDeclare(result, this.Call(first, this.I)),
        new IrIf(Failed(new IrLocalRef(result)), new IrBlock([Return(this.Call(second, this.I))]), null),
        Return(new IrLocalRef(result))]);
    }

    /// <summary>
    /// An unbounded repetition of a group. Its slot holds where the current pass began; a pass that
    /// matches nothing ends the repetition, as perl stops a loop that makes no progress.
    /// </summary>
    private string Loop(PerlRegexNode body, string next, bool greedy) {
      var slot = this.Size++;
      var loopName = $"{prefix}_{this._count + 1}";
      // The function of the loop is created first, so that the guard after each pass can call it.
      var placeholder = this.Function([], [Return(I32(-1))]);
      var guard = this.Function([], [
        new IrIf(new IrBinary(IrBinaryOp.Equal, new IrBinary(IrBinaryOp.Add, this.I, I32(1)), this.Slot(slot)), new IrBlock([Return(I32(-1))]), null),
        Return(this.Call(loopName, this.I))]);
      var pass = this.Compile(body, guard);
      var old = new IrLocal("old", IrType.I32);
      var result = new IrLocal("r", IrType.I32);
      var tryPass = new List<IrStmt> {
        new IrAssign(old, this.Slot(slot)),
        this.SetSlot(slot, new IrBinary(IrBinaryOp.Add, this.I, I32(1))),
        new IrAssign(result, this.Call(pass, this.I)),
        this.SetSlot(slot, new IrLocalRef(old))
      };
      var tryNext = new IrAssign(result, this.Call(next, this.I));
      var loopBody = new List<IrStmt> { new IrDeclare(old, I32(0)), new IrDeclare(result, I32(-1)) };
      if (greedy) {
        loopBody.AddRange(tryPass);
        loopBody.Add(new IrIf(Failed(new IrLocalRef(result)), new IrBlock([tryNext]), null));
      } else {
        loopBody.Add(tryNext);
        loopBody.Add(new IrIf(Failed(new IrLocalRef(result)), new IrBlock(tryPass), null));
      }
      loopBody.Add(Return(new IrLocalRef(result)));
      var index = this.Functions.FindIndex(function => function.Name == placeholder);
      this.Functions[index] = new IrFunction(placeholder, false, IrType.I32, [this._s, this._i, this._caps], [old, result], new IrBlock(loopBody));
      return placeholder == loopName ? loopName : throw new InvalidOperationException("the loop function moved");
    }

    /// <summary>Whether a code unit is in a class.</summary>
    private IrExpr Member(PerlRegexClass set, IrExpr unit) {
      IrExpr? test = null;
      foreach (var (low, high) in set.Ranges) {
        IrExpr one = low == high
          ? new IrBinary(IrBinaryOp.Equal, unit, I32(low))
          : And(new IrBinary(IrBinaryOp.GreaterOrEqual, unit, I32(low)), new IrBinary(IrBinaryOp.LessOrEqual, unit, I32(high)));
        test = test is null ? one : Or(test, one);
      }
      test ??= new IrConst(IrType.Bool, 0);
      return set.Negated ? new IrUnary(IrUnaryOp.LogicalNot, test) : test;
    }

    private IrExpr IsWordAt(IrExpr index)
      => And(And(new IrBinary(IrBinaryOp.GreaterOrEqual, index, I32(0)), new IrBinary(IrBinaryOp.Less, index, this.Length)),
        this.Member(new PerlRegexClass(PerlRegex.Word, false), this.At(index)));

    private IrExpr Holds(string kind) {
      var atEnd = new IrBinary(IrBinaryOp.Equal, this.I, this.Length);
      var beforeFinalNewline = And(new IrBinary(IrBinaryOp.Equal, this.I, Sub(this.Length, I32(1))),
        new IrBinary(IrBinaryOp.Equal, this.At(this.I), I32('\n')));
      var boundary = new IrBinary(IrBinaryOp.NotEqual, this.IsWordAt(Sub(this.I, I32(1))), this.IsWordAt(this.I));
      return kind switch {
        "^" or "A" => new IrBinary(IrBinaryOp.Equal, this.I, I32(0)),
        "z" => atEnd,
        "$" or "Z" => Or(atEnd, beforeFinalNewline),
        "b" => boundary,
        _ => new IrUnary(IrUnaryOp.LogicalNot, boundary)
      };
    }

  }

}
