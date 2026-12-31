using System.Collections.Generic;
using System.Linq;
using System.Text;
using Polypiler.Core.Frontends.Kotlin.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.Kotlin.Lowering;

/// <summary>
/// Patterns built when the program runs (#3761): constant text and values of <c>Regex.escape</c>, the shape a pattern
/// that looks for a name takes. <c>Regex.escape</c> is <c>Pattern.quote</c>, its value <c>\Q…\E</c> with every
/// <c>\E</c> of the text written <c>\E\\E\Q</c>. A template of constant text and such values, or a <c>val</c> it
/// initialises, is remembered with its parts: the constant text is translated when the program is imported, each
/// value of <c>Regex.escape</c> a hole in it, and the program writes the escaped text into the holes, every code unit
/// a <c>\uHHHH</c> escape of the canonical form. A surrogate that the text does not pair stays unpaired, as Java's
/// code points read it: an unpaired high one matches no high half of a pair, and an unpaired low one no low half,
/// since a pattern with a surrogate never starts a match inside a pair. <c>replace</c> with a lambda is Kotlin's: the
/// lambda's text taken literally, the search stopped once a match reaches the end of the subject.
/// </summary>
internal sealed partial class KotlinLowerer {

  #region Patterns of the program's text

  /// <summary>
  /// A part of a pattern built when the program runs: constant text, or the local that holds the text a <c>Regex.escape</c>
  /// quoted and the value that gives it where the call stands, the local itself where a declaration before the statement did.
  /// </summary>
  private sealed record RegexPart(string? Text, IrLocal? Escaped, IrExpr? Value);

  /// <summary>The values of templates and of <c>Regex.escape</c> that are patterns of constant text and escaped text, by their expression.</summary>
  private readonly Dictionary<IrExpr, IReadOnlyList<RegexPart>> _regexTemplates = new(ReferenceEqualityComparer.Instance);

  /// <summary>The <c>val</c>s such a value initialised.</summary>
  private readonly Dictionary<IrLocal, IReadOnlyList<RegexPart>> _regexLocals = new(ReferenceEqualityComparer.Instance);

  /// <summary>Whether a call is <c>Regex.escape</c> of Kotlin's own <c>Regex</c> with one argument.</summary>
  private bool IsRegexEscape(KCall call)
    => call is { Callee: KMember { Name: "escape", Receiver: KName { Name: "Regex" } }, Arguments: [not (KNamedArgument or KSpread or KLambda)], Trailing: null }
      && this.Scope.Find("Regex") is null && this.TypeNamed("Regex") is null;

  /// <summary>
  /// <c>Regex.escape(text)</c>: Java's <c>Pattern.quote</c>, the text held for the pattern it may stand in. Only what the
  /// argument needs is kept where the call stands (<see cref="InPlace"/>); the local is declared before the statement,
  /// where the pattern sees it.
  /// </summary>
  private IrExpr RegexEscape(KCall call) {
    var argument = call.Arguments[0];
    var text = this.InPlace(call, () => this.Value(this.Expression(argument, IrType.String)));
    if (!text.Type.IsString)
      throw Refuse(KotlinFrontend.Memory, argument, "Regex.escape takes a String");

    // A text that has no effect and that nothing changes is held before the statement, any other one where the call stands.
    IrLocal held;
    IrExpr value;
    if (text is IrStrConst || text is IrLocalRef && this.IsSettled(new EarlierOperand(argument, false))) {
      held = this.NewLocal("escaped", IrType.String);
      this._pending.Add(new IrDeclare(held, text));
      value = Local(held);
    } else {
      (value, held) = this.BoundHere(text, "escaped");
    }

    var quoted = Concat(new IrStrConst(@"\Q"), new IrIntrinsic(IrIntrinsicOp.StrReplaceAll, IrType.String, [value, new IrStrConst(@"\E"), new IrStrConst(@"\E\\E\Q")]), new IrStrConst(@"\E"));
    this._regexTemplates[quoted] = [new RegexPart(null, held, value)];
    return quoted;
  }

  /// <summary>A string template: its parts' texts one after the other, remembered as a pattern where they are constant text and values of <c>Regex.escape</c>.</summary>
  private IrExpr Template(KTemplate template) {
    var parts = template.Parts.Select(part => this.Text(this.Expression(part, null), part)).ToList();
    var value = parts.Aggregate((left, right) => Concat(left, right));
    if (!parts.Any(this._regexTemplates.ContainsKey))
      return value;

    var pattern = new List<RegexPart>();
    foreach (var part in parts) {
      if (part is IrStrConst { Value: var text })
        pattern.Add(new RegexPart(text, null, null));
      else if (this._regexTemplates.TryGetValue(part, out var inner))
        pattern.AddRange(inner);
      else
        return value;
    }

    this._regexTemplates[value] = pattern;
    return value;
  }

  /// <summary>Remembers a <c>val</c> of a pattern built when the program runs.</summary>
  private void RememberRegexLocal(IrLocal local, IrExpr value, bool mutable) {
    if (!mutable && this._regexTemplates.TryGetValue(value, out var parts))
      this._regexLocals[local] = [.. parts.Select(part => part.Escaped is { } held ? part with { Value = Local(held) } : part)];
  }

  /// <summary>The parts of a pattern built when the program runs, where the pattern is one and its locals are this function's; else <see langword="null"/>.</summary>
  private IReadOnlyList<RegexPart>? RegexTemplateOf(IrExpr pattern) {
    var parts = this._regexTemplates.GetValueOrDefault(pattern)
      ?? (pattern is IrLocalRef { Local: var local } && this._locals.Contains(local) ? this._regexLocals.GetValueOrDefault(local) : null);
    return parts is not null && parts.All(part => part.Escaped is null || this._locals.Contains(part.Escaped)) ? parts : null;
  }

  /// <summary>A <c>Regex</c> of constant text and escaped text: the text translated with a hole for each escaped one, which the program fills.</summary>
  private IrExpr NewRegexOf(IReadOnlyList<RegexPart> parts, bool ignoreCase, KNode at) {
    var text = new StringBuilder();
    var holes = new HashSet<int>();
    var escaped = new List<IrExpr>();
    foreach (var part in parts) {
      if (part.Value is { } value) {
        holes.Add(text.Length);
        text.Append(KotlinRegexPattern.Hole);
        escaped.Add(value);
      } else {
        text.Append(part.Text);
      }
    }

    KotlinRegexPattern translated;
    try {
      translated = KotlinRegexPattern.Translate(text.ToString(), ignoreCase, holes);
    } catch (System.ArgumentException refused) {
      throw Refuse(KotlinFrontend.Memory, at, $"a regular expression with {refused.Message} is outside the imported subset");
    }

    if (translated.Holes != escaped.Count)
      throw Refuse(KotlinFrontend.Memory, at, "a regular expression with Regex.escape inside a class, after a backslash or in the syntax of a group is outside the imported subset: the quoted text stands as a sequence of its own");

    // The canonical pattern comes first: it evaluates an escaped text where the call stands, and the other one reads it.
    var filled = new List<(IrExpr First, IrExpr Again)>();
    foreach (var value in escaped) {
      var quoted = new IrCall(this.EscapedTextHelper(), IrType.String, [value]);
      if (value is IrLocalRef) {
        var once = this.Once(quoted, "quoted");
        filled.Add((once, once));
      } else {
        var (bind, local) = this.BoundHere(quoted, "quoted");
        filled.Add((bind, Local(local)));
      }
    }

    IrExpr Filled(string canonical, bool again) {
      var pieces = canonical.Split(KotlinRegexPattern.Hole);
      var written = new List<IrExpr> { new IrStrConst(pieces[0]) };
      for (var index = 1; index < pieces.Length; ++index)
        written.AddRange([again ? filled[index - 1].Again : filled[index - 1].First, new IrStrConst(pieces[index])]);

      return Concat([.. written]);
    }

    var type = this.RegexClass(at).Type!;
    return new IrNew(IrType.Object(type), type.Constructors[0], [Filled(translated.Canonical, false), Filled(translated.Whole, true)]);
  }

  /// <summary>Text in the canonical form, which matches it and nothing else: each code unit a <c>\uHHHH</c> escape, an unpaired surrogate kept from the halves of a pair.</summary>
  private string EscapedTextHelper() => this.Helper("regex escaped text", IrType.String, [new IrLocal("text", IrType.String)], parameters => {
    var text = Local(parameters[0]);
    var written = new IrLocal("written", IrType.String);
    var index = new IrLocal("index", IrType.I32);
    var unit = new IrLocal("unit", IrType.I32);
    IrExpr UnitAt(IrExpr at) => new IrConvert(IrType.I32, new IrIntrinsic(IrIntrinsicOp.StrCodeUnitAt, IrType.U16, [text, at]));
    IrExpr Within(IrExpr value, int low, int high) => Binary(IrBinaryOp.LogicalAnd, Binary(IrBinaryOp.GreaterOrEqual, value, Integer(low)), Binary(IrBinaryOp.LessOrEqual, value, Integer(high)));
    IrExpr Digit(int shift) => new IrIntrinsic(IrIntrinsicOp.StrSubstring, IrType.String,
      [new IrStrConst("0123456789ABCDEF"), Binary(IrBinaryOp.And, Binary(IrBinaryOp.ShiftRightLogical, Local(unit), Integer(shift)), Integer(15)), Integer(1)]);
    var next = Binary(IrBinaryOp.Add, Local(index), Integer(1));
    var paired = Binary(IrBinaryOp.LogicalAnd, Binary(IrBinaryOp.Less, next, TextLength(text)), Within(UnitAt(next), 0xDC00, 0xDFFF));
    var pairing = Binary(IrBinaryOp.LogicalAnd, Binary(IrBinaryOp.Greater, Local(index), Integer(0)),
      Within(UnitAt(Binary(IrBinaryOp.Subtract, Local(index), Integer(1))), 0xD800, 0xDBFF));
    return [
      new IrDeclare(written, new IrStrConst("")),
      new IrDeclare(index, Integer(0)),
      new IrWhile(Binary(IrBinaryOp.Less, Local(index), TextLength(text)), new IrBlock([
        new IrDeclare(unit, UnitAt(Local(index))),
        new IrIf(Binary(IrBinaryOp.LogicalAnd, Within(Local(unit), 0xDC00, 0xDFFF), Not(pairing)),
          new IrBlock([new IrAssign(written, Concat(Local(written), new IrStrConst(@"(?<![\uD800-\uDBFF])")))]), null),
        new IrAssign(written, Concat(Local(written), new IrStrConst(@"\u"), Digit(12), Digit(8), Digit(4), Digit(0))),
        new IrIf(Binary(IrBinaryOp.LogicalAnd, Within(Local(unit), 0xD800, 0xDBFF), Not(paired)),
          new IrBlock([new IrAssign(written, Concat(Local(written), new IrStrConst(@"(?![\uDC00-\uDFFF])")))]), null),
        new IrAssign(index, next)
      ])),
      new IrReturn(Local(written))
    ];
  });

  /// <summary>The match of the spans <see cref="IrIntrinsicOp.RegexExec"/> gives on a subject.</summary>
  private string MatchOfHelper(KNode at) {
    var type = this.MatchType(at);
    return this.Helper("regex match", type, [new IrLocal("spans", IrType.Array(IrType.I32)), new IrLocal("text", IrType.String)], parameters => {
      var match = new IrLocal("match", type);
      return [
        new IrDeclare(match, null),
        .. this.NewMatch(parameters[0], Local(parameters[1]), match, at),
        new IrReturn(Local(match))
      ];
    });
  }

  /// <summary>Whether a call is <c>replace</c> with a lambda, of a string or of a regular expression.</summary>
  private bool ReplacesWithLambda(KMember member, KCall call)
    => member.Name == "replace" && LambdaOf(call) is not null && this.ProbedType(member.Receiver) is { } probed
      && (probed.IsOptional ? probed.Underlying! : probed) is var held && (held.IsString || this.IsRegex(held));

  /// <summary>
  /// <c>replace</c> with a lambda, as Kotlin's <c>Regex.replace(input, transform)</c> writes it: each match's
  /// text replaced by the lambda's, taken literally; after a match that reaches the end of the subject no
  /// search follows, so no empty match there is replaced. <paramref name="regexFirst"/> where the expression is the
  /// receiver, evaluated before the subject.
  /// </summary>
  private IrExpr ReplaceWith(IrExpr regex, IrExpr text, KLambda lambda, bool regexFirst, KCall call) {
    var type = this.MatchType(call);
    var statements = new List<IrStmt>();
    var saved = this._pending.ToList();
    this._pending.Clear();
    var subject = this.NewLocal("subject", IrType.String);
    var pattern = this.NewLocal("pattern", IrType.String);
    var written = this.NewLocal("replaced", IrType.String);
    var copied = this.NewLocal("copied", IrType.I32);
    var start = this.NewLocal("start", IrType.I32);
    var spans = this.NewLocal("spans", IrType.Array(IrType.I32));
    var match = this.NewLocal("match", type);
    IrDeclare[] operands = [new(subject, text), new(pattern, this.Pattern(regex, false, call))];
    statements.AddRange(regexFirst ? operands.Reverse() : operands);
    statements.Add(new IrDeclare(written, new IrStrConst("")));
    statements.Add(new IrDeclare(copied, Integer(0)));
    statements.Add(new IrDeclare(start, Integer(0)));
    var body = new List<IrStmt> {
      new IrDeclare(spans, Exec(Local(subject), Local(pattern), Local(start))),
      new IrIf(Not(Found(spans)), new IrBlock([new IrBreak()]), null),
      new IrDeclare(match, new IrCall(this.MatchOfHelper(call), type, [Local(spans), Local(subject)]))
    };
    // A lambda that only throws has no result; its text would be one.
    var result = this.InferResult(lambda, [type], "replace") is var inferred && inferred == IrType.Void ? IrType.String : inferred;
    var replacement = this.Inline(lambda, "replace", [Local(match)], result, body)!;
    body.Add(new IrAssign(written, Concat(Local(written), Slice(Local(subject), Local(copied), Spans(spans, Integer(0))), this.Text(Local(replacement), lambda))));
    body.Add(new IrAssign(copied, Binary(IrBinaryOp.Add, Spans(spans, Integer(0)), Spans(spans, Integer(1)))));
    body.Add(new IrAssign(start, After(spans)));
    body.Add(new IrIf(Binary(IrBinaryOp.GreaterOrEqual, Local(copied), TextLength(Local(subject))), new IrBlock([new IrBreak()]), null));
    statements.Add(new IrWhile(new IrConst(IrType.Bool, 1), new IrBlock(body)));
    this.Restore(saved, statements);
    return Concat(Local(written), Slice(Local(subject), Local(copied), TextLength(Local(subject))));
  }

  #endregion

}
