using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Polypiler.Core.Frontends.Kotlin.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.Kotlin.Lowering;

/// <summary>
/// Kotlin's regular expressions on the JVM (#2698): <c>Regex</c> of a constant pattern, translated by
/// <see cref="KotlinRegexPattern"/> into the canonical form of <see cref="IrIntrinsicOp.RegexExec"/>
/// when the program is imported, is an object of a class of the module that holds the pattern to
/// search with and the one that matches only the whole subject. <c>MatchResult</c> is a second class
/// with <c>value</c>, <c>groupValues</c> and <c>range</c>. The searches step past an empty match as
/// <c>Matcher.find</c> does; <c>findAll</c> is the list of the matches, which no lambda can tell from
/// Kotlin's lazy sequence, since a search has no effects.
/// </summary>
internal sealed partial class KotlinLowerer {

  #region Regular expressions

  /// <summary>The class of the regular expressions, made at the first use.</summary>
  private Container? _regex;

  /// <summary>The class of the matches, made at the first use.</summary>
  private Container? _match;

  /// <summary>Whether a type is the class of the regular expressions.</summary>
  private bool IsRegex(IrType type) => this._regex is { } made && type == IrType.Object(made.Type!);

  /// <summary>The type of a name of the library's regular expressions, or <see langword="null"/>.</summary>
  private IrType? RegexTypeNamed(KTypeRef type, KNode at) => type.Arguments.Count > 0 ? null : type.Name switch {
    "Regex" or "kotlin.text.Regex" => IrType.Object(this.RegexClass(at).Type!),
    "MatchResult" or "kotlin.text.MatchResult" => IrType.Object(this.MatchClass(at).Type!),
    "MatchGroup" or "kotlin.text.MatchGroup" => IrType.Object(this.GroupClass(at).Type!),
    _ => null
  };

  /// <summary>
  /// A class of the module with properties of the types and a constructor that stores them; those named
  /// in <paramref name="mutable"/> are fields the functions of the module write.
  /// </summary>
  private Container LibraryClass(string name, (string Name, KTypeRef Type, IrType Ir)[] properties, KNode at, IReadOnlyCollection<string>? mutable = null) {
    var container = new Container(name, this._file);
    bool Mutable(string property) => mutable?.Contains(property) == true;
    var parameters = properties.Select(property => new KClassParameter(property.Name, Mutable(property.Name) ? "var" : "val", property.Type, null) { At = at.At }).ToList();
    container.Class = new KClass(name, [], parameters, [], [], []) { At = at.At };
    container.Type = new IrClassType(this.TakeName(name)) { IsSealed = true };
    foreach (var property in properties)
      this.AddMember(container, property.Name, property.Ir, Mutable(property.Name), false, false, at);

    container.Type.Define(container.Fields);
    var creator = new IrConstructor(this.TakeName(container.Type.Name + ".ctor"));
    container.Type.DefineMembers([creator], [], container.IrProperties, []);
    var self = new IrLocal("this", IrType.Object(container.Type));
    var values = properties.Select(property => new IrLocal(property.Name, property.Ir)).ToList();
    var stores = values.Select((value, index) => (IrStmt)new IrFieldStore(new IrLocalRef(self), container.Fields[index], new IrLocalRef(value))).ToList();
    this._tupleConstructors.Add(new IrFunction(creator.Function, true, IrType.Void, [self, .. values], [], new IrBlock(stores)));
    this.Register(container);
    this._libraryClasses.Add(container);
    return container;
  }

  /// <summary>The classes of the module that stand for one of the library.</summary>
  private readonly HashSet<Container> _libraryClasses = new(ReferenceEqualityComparer.Instance);

  private static KTypeRef TypeRef(string name, params KTypeRef[] arguments) => new(name, arguments, false);

  /// <summary>The class of the regular expressions: the canonical pattern to search with and the one of the whole subject.</summary>
  private Container RegexClass(KNode at) => this._regex ??= this.LibraryClass("Regex", [
    ("canonical", TypeRef("String"), IrType.String), ("whole", TypeRef("String"), IrType.String)
  ], at);

  /// <summary>
  /// The class of the matches: <c>value</c>, <c>groupValues</c> (an empty string for a group without a
  /// match), <c>range</c> and the groups (#3865).
  /// </summary>
  private Container MatchClass(KNode at) => this._match ??= this.LibraryClass("MatchResult", [
    ("value", TypeRef("String"), IrType.String), ("groupValues", TypeRef("List", TypeRef("String")), IrType.List(IrType.String)), ("range", TypeRef("IntRange"), this.ProgressionType(at)),
    (HiddenGroups, TypeRef("List", TypeRef("MatchGroup")), IrType.List(this.GroupType(at)))
  ], at);

  /// <summary>
  /// The field of the groups of a match: every group, one without a match marked so, since no list of the
  /// IR holds an optional object; <c>groups[i]</c> and <c>groups.size</c> read it (#3865).
  /// </summary>
  private const string HiddenGroups = "kotlin_groups";

  /// <summary>The class of the groups of a match, made at the first use.</summary>
  private Container? _group;

  /// <summary>
  /// The class of a group of a match: its <c>value</c> and its <c>range</c> (#3865). It is a data class, as in
  /// Kotlin: two groups are equal by both, and a group a program reaches always took part in its match.
  /// </summary>
  private Container GroupClass(KNode at) {
    if (this._group is { } made)
      return made;

    var container = this.LibraryClass("MatchGroup", [
      ("value", TypeRef("String"), IrType.String), ("range", TypeRef("IntRange"), this.ProgressionType(at)), (HiddenFound, TypeRef("Boolean"), IrType.Bool)
    ], at);
    container.Class = container.Class! with { Modifiers = ["data"] };
    return this._group = container;
  }

  /// <summary>Whether a type is that of a group of a match.</summary>
  private bool IsGroup(IrType type) => this._group is { } made && type == IrType.Object(made.Type!);

  /// <summary>The field of a group that tells whether it took part in the match.</summary>
  private const string HiddenFound = "kotlin_found";

  private IrType GroupType(KNode at) => IrType.Object(this.GroupClass(at).Type!);

  private IrType MatchType(KNode at) => IrType.Object(this.MatchClass(at).Type!);

  /// <summary><c>Regex(pattern)</c>, <c>Regex(pattern, RegexOption.IGNORE_CASE)</c> and <c>pattern.toRegex(…)</c> of a constant pattern.</summary>
  private IrExpr NewRegex(IrExpr pattern, KExpression? option, KNode at) {
    var ignoreCase = option switch {
      null => false,
      KMember { Name: "IGNORE_CASE", Receiver: KName { Name: "RegexOption" } or KMember { Name: "RegexOption" } } => true,
      _ => throw Refuse(KotlinFrontend.Memory, option, "a Regex with an option but RegexOption.IGNORE_CASE is outside the imported subset")
    };

    if (this.RegexTemplateOf(pattern) is { } parts)
      return this.NewRegexOf(parts, ignoreCase, at);

    if (pattern is not IrStrConst { Value: var text })
      throw Refuse(KotlinFrontend.Memory, at, "a Regex of a pattern known only when the program runs is outside the imported subset: one of constant text and Regex.escape, as a template or a val of one in the same function, is in it");

    KotlinRegexPattern translated;
    try {
      translated = KotlinRegexPattern.Translate(text, ignoreCase);
    } catch (ArgumentException refused) {
      throw Refuse(KotlinFrontend.Memory, at, $"a regular expression with {refused.Message} is outside the imported subset");
    }

    var type = this.RegexClass(at).Type!;
    return new IrNew(IrType.Object(type), type.Constructors[0], [new IrStrConst(translated.Canonical), new IrStrConst(translated.Whole)]);
  }

  private IrExpr Pattern(IrExpr regex, bool whole, KNode at) => new IrFieldLoad(regex, this.RegexClass(at).Fields[whole ? 1 : 0]);

  private static IrExpr Exec(IrExpr text, IrExpr pattern, IrExpr start) => new IrIntrinsic(IrIntrinsicOp.RegexExec, IrType.Array(IrType.I32), [text, pattern, start]);

  private static IrExpr Spans(IrLocal spans, IrExpr index) => new IrArrayLoad(Local(spans), index);

  private static IrExpr Found(IrLocal spans) => Binary(IrBinaryOp.Greater, new IrArrayLength(Local(spans)), Integer(0));

  private static IrExpr Slice(IrExpr text, IrExpr start, IrExpr end) => new IrIntrinsic(IrIntrinsicOp.StrSubstring, IrType.String, [text, start, Binary(IrBinaryOp.Subtract, end, start)]);

  /// <summary>Where the search after a match goes on: at its end, one further after an empty match, as <c>Matcher.find</c> steps.</summary>
  private static IrExpr After(IrLocal spans) {
    var end = Binary(IrBinaryOp.Add, Spans(spans, Integer(0)), Spans(spans, Integer(1)));
    return new IrConditional(Binary(IrBinaryOp.Equal, Spans(spans, Integer(1)), Integer(0)), Binary(IrBinaryOp.Add, end, Integer(1)), end);
  }

  /// <summary>The match of the spans <see cref="IrIntrinsicOp.RegexExec"/> gives: the groups' texts, an empty one where a group took no part.</summary>
  private IEnumerable<IrStmt> NewMatch(IrLocal spans, IrExpr text, IrLocal into, KNode at) {
    var groups = new IrLocal("groups", IrType.List(IrType.String));
    var matched = new IrLocal("matched", IrType.List(this.GroupType(at)));
    var index = new IrLocal("index", IrType.I32);
    IrExpr Start() => Spans(spans, Local(index));
    IrExpr Length() => Spans(spans, Binary(IrBinaryOp.Add, Local(index), Integer(1)));
    IrExpr Missing() => Binary(IrBinaryOp.Less, Start(), Integer(0));
    var part = new IrConditional(Missing(), new IrStrConst(""), new IrIntrinsic(IrIntrinsicOp.StrSubstring, IrType.String, [text, Start(), Length()]));
    var groupType = this.GroupClass(at).Type!;
    // A group without a match is an empty one at -1..-2, marked as not found.
    var group = new IrNew(IrType.Object(groupType), groupType.Constructors[0], [
      part,
      this.NewProgression(at, IrType.I32, Start(), Binary(IrBinaryOp.Subtract, Binary(IrBinaryOp.Add, Start(), Length()), Integer(1)), Integer(1)),
      Binary(IrBinaryOp.GreaterOrEqual, Start(), Integer(0))
    ]);
    var type = this.MatchClass(at).Type!;
    var first = Spans(spans, Integer(0));
    var last = Binary(IrBinaryOp.Subtract, Binary(IrBinaryOp.Add, first, Spans(spans, Integer(1))), Integer(1));
    return [
      new IrDeclare(groups, new IrCollection(IrCollectionOp.ListNew, IrType.List(IrType.String), [])),
      new IrDeclare(matched, new IrCollection(IrCollectionOp.ListNew, IrType.List(this.GroupType(at)), [])),
      new IrDeclare(index, Integer(0)),
      new IrWhile(Binary(IrBinaryOp.Less, Local(index), new IrArrayLength(Local(spans))), new IrBlock([
        new IrExprStmt(new IrCollection(IrCollectionOp.ListAdd, IrType.Void, [Local(groups), part])),
        new IrExprStmt(new IrCollection(IrCollectionOp.ListAdd, IrType.Void, [Local(matched), group])),
        new IrAssign(index, Binary(IrBinaryOp.Add, Local(index), Integer(2)))
      ])),
      new IrAssign(into, new IrNew(IrType.Object(type), type.Constructors[0], [Get(Local(groups), Integer(0)), Local(groups), this.NewProgression(at, IrType.I32, first, last, Integer(1)), Local(matched)]))
    ];
  }

  /// <summary><c>find</c> and <c>matchEntire</c>: the first match from the start of a pattern, or none.</summary>
  private string FindHelper(KNode at) {
    var type = this.MatchType(at);
    return this.Helper("regex find", IrType.Optional(type), [new IrLocal("pattern", IrType.String), new IrLocal("text", IrType.String)], parameters => {
      var spans = new IrLocal("spans", IrType.Array(IrType.I32));
      var match = new IrLocal("match", type);
      return [
        new IrDeclare(spans, Exec(Local(parameters[1]), Local(parameters[0]), Integer(0))),
        new IrIf(Not(Found(spans)), Returning(new IrNone(IrType.Optional(type))), null),
        new IrDeclare(match, null),
        .. this.NewMatch(spans, Local(parameters[1]), match, at),
        new IrReturn(new IrSome(Local(match)))
      ];
    });
  }

  /// <summary><c>findAll</c>: every match, each search after the one before.</summary>
  private string FindAllHelper(KNode at) {
    var type = this.MatchType(at);
    return this.Helper("regex find all", IrType.List(type), [new IrLocal("pattern", IrType.String), new IrLocal("text", IrType.String)], parameters => {
      var spans = new IrLocal("spans", IrType.Array(IrType.I32));
      var match = new IrLocal("match", type);
      var all = new IrLocal("all", IrType.List(type));
      var start = new IrLocal("start", IrType.I32);
      return [
        new IrDeclare(all, new IrCollection(IrCollectionOp.ListNew, IrType.List(type), [])),
        new IrDeclare(start, Integer(0)),
        new IrWhile(new IrConst(IrType.Bool, 1), new IrBlock([
          new IrDeclare(spans, Exec(Local(parameters[1]), Local(parameters[0]), Local(start))),
          new IrIf(Not(Found(spans)), new IrBlock([new IrBreak()]), null),
          new IrDeclare(match, null),
          .. this.NewMatch(spans, Local(parameters[1]), match, at),
          new IrExprStmt(new IrCollection(IrCollectionOp.ListAdd, IrType.Void, [Local(all), Local(match)])),
          new IrAssign(start, After(spans))
        ])),
        new IrReturn(Local(all))
      ];
    });
  }

  /// <summary><c>replace</c> and <c>replaceFirst</c> with a replacement of plain text, as <c>Matcher.replaceAll</c> and <c>replaceFirst</c> write it.</summary>
  private string ReplaceHelper(bool all) => this.Helper(all ? "regex replace" : "regex replace first", IrType.String,
    [new IrLocal("pattern", IrType.String), new IrLocal("text", IrType.String), new IrLocal("replacement", IrType.String)], parameters => {
      var text = Local(parameters[1]);
      var spans = new IrLocal("spans", IrType.Array(IrType.I32));
      var written = new IrLocal("written", IrType.String);
      var copied = new IrLocal("copied", IrType.I32);
      var start = new IrLocal("start", IrType.I32);
      List<IrStmt> pass = [
        new IrDeclare(spans, Exec(text, Local(parameters[0]), Local(start))),
        new IrIf(Not(Found(spans)), new IrBlock([new IrBreak()]), null),
        new IrAssign(written, Concat(Concat(Local(written), Slice(text, Local(copied), Spans(spans, Integer(0)))), Local(parameters[2]))),
        new IrAssign(copied, Binary(IrBinaryOp.Add, Spans(spans, Integer(0)), Spans(spans, Integer(1))))
      ];
      pass.Add(all ? new IrAssign(start, After(spans)) : new IrBreak());
      return [
        new IrDeclare(written, new IrStrConst("")),
        new IrDeclare(copied, Integer(0)),
        new IrDeclare(start, Integer(0)),
        new IrWhile(new IrConst(IrType.Bool, 1), new IrBlock(pass)),
        new IrReturn(Concat(Local(written), Slice(text, Local(copied), TextLength(text))))
      ];
    });

  /// <summary><c>split</c>: Kotlin's parts between the matches, the empty ones at the end kept, unlike Java's.</summary>
  private string RegexSplitHelper() => this.Helper("regex split", IrType.List(IrType.String), [new IrLocal("pattern", IrType.String), new IrLocal("text", IrType.String)], parameters => {
    var text = Local(parameters[1]);
    var spans = new IrLocal("spans", IrType.Array(IrType.I32));
    var parts = new IrLocal("parts", IrType.List(IrType.String));
    var copied = new IrLocal("copied", IrType.I32);
    var start = new IrLocal("start", IrType.I32);
    return [
      new IrDeclare(parts, new IrCollection(IrCollectionOp.ListNew, IrType.List(IrType.String), [])),
      new IrDeclare(copied, Integer(0)),
      new IrDeclare(start, Integer(0)),
      new IrWhile(new IrConst(IrType.Bool, 1), new IrBlock([
        new IrDeclare(spans, Exec(text, Local(parameters[0]), Local(start))),
        new IrIf(Not(Found(spans)), new IrBlock([new IrBreak()]), null),
        new IrExprStmt(new IrCollection(IrCollectionOp.ListAdd, IrType.Void, [Local(parts), Slice(text, Local(copied), Spans(spans, Integer(0)))])),
        new IrAssign(copied, Binary(IrBinaryOp.Add, Spans(spans, Integer(0)), Spans(spans, Integer(1)))),
        new IrAssign(start, After(spans))
      ])),
      new IrExprStmt(new IrCollection(IrCollectionOp.ListAdd, IrType.Void, [Local(parts), Slice(text, Local(copied), TextLength(text))])),
      new IrReturn(Local(parts))
    ];
  });

  /// <summary>The canonical pattern of Kotlin's line breaks, <c>\r\n</c>, <c>\n</c> and <c>\r</c>, in that order.</summary>
  private const string LineBreaks = @"\u000D\u000A|\u000A|\u000D";

  /// <summary><c>lines()</c>: the parts between the line breaks.</summary>
  private IrExpr Lines(IrExpr text) => new IrCall(this.RegexSplitHelper(), IrType.List(IrType.String), [new IrStrConst(LineBreaks), text]);

  /// <summary>A replacement of plain text: Java's <c>\</c> escapes the next character; a group reference <c>$</c> is refused.</summary>
  private IrExpr Replacement(KExpression argument, string name) {
    if (this.Expression(argument, IrType.String) is not IrStrConst { Value: var text })
      throw Refuse(KotlinFrontend.Memory, argument, $"{name} with a replacement known only when the program runs is outside the imported subset");

    var plain = new StringBuilder();
    for (var index = 0; index < text.Length; ++index) {
      if (text[index] == '$')
        throw Refuse(KotlinFrontend.Memory, argument, $"{name} with a group reference in the replacement is outside the imported subset");

      if (text[index] == '\\' && ++index == text.Length)
        throw Refuse(KotlinFrontend.Memory, argument, $"{name} with a '\\' at the end of the replacement is outside the imported subset");

      plain.Append(text[index]);
    }

    return new IrStrConst(plain.ToString());
  }

  /// <summary>
  /// A member of a regular expression on a subject: <c>find</c>, <c>findAll</c>, <c>matchEntire</c>,
  /// <c>matches</c>, <c>containsMatchIn</c>, <c>replace</c>, <c>replaceFirst</c>, <c>split</c>;
  /// <paramref name="regexFirst"/> where the expression is the receiver, which Kotlin evaluates before the subject.
  /// </summary>
  private IrExpr RegexMember(IrExpr regex, string name, IrExpr text, IReadOnlyList<KExpression> rest, bool regexFirst, KCall call) {
    var plain = rest.Count == 0 && call.Trailing is null;
    switch (name) {
      case "find" or "matchEntire" when plain:
        return new IrCall(this.FindHelper(call), IrType.Optional(this.MatchType(call)), [this.Pattern(regex, name == "matchEntire", call), text]);
      case "findAll" when plain:
        return new IrCall(this.FindAllHelper(call), IrType.List(this.MatchType(call)), [this.Pattern(regex, false, call), text]);
      case "matches" or "containsMatchIn" when plain: {
        var spans = this.Once(Exec(text, this.Pattern(regex, name == "matches", call), Integer(0)), "spans");
        return Binary(IrBinaryOp.Greater, new IrArrayLength(spans), Integer(0));
      }
      case "replace" when rest is [] && call.Trailing is { } trailing:
        return this.ReplaceWith(regex, text, trailing, regexFirst, call);
      case "replace" when rest is [KLambda lambda] && call.Trailing is null:
        return this.ReplaceWith(regex, text, lambda, regexFirst, call);
      case "replace" or "replaceFirst" when rest.Count == 1 && call.Trailing is null && rest[0] is not KLambda:
        return new IrCall(this.ReplaceHelper(name == "replace"), IrType.String, [this.Pattern(regex, false, call), text, this.Replacement(rest[0], name)]);
      case "split" when plain:
        return new IrCall(this.RegexSplitHelper(), IrType.List(IrType.String), [this.Pattern(regex, false, call), text]);
      default:
        throw Refuse(KotlinFrontend.Function, call, $"the member '{name}' of a Regex with these arguments is outside the imported subset");
    }
  }

  /// <summary><c>regex.f(text, …)</c>.</summary>
  private IrExpr RegexCall(IrExpr regex, KMember member, KCall call) {
    if (call.Arguments.Count == 0 || call.Arguments.Any(argument => argument is KNamedArgument or KSpread))
      throw Refuse(KotlinFrontend.Function, call, $"the member '{member.Name}' of a Regex with these arguments is outside the imported subset");

    var text = this.TextOf(call.Arguments[0], member.Name);
    return this.RegexMember(regex, member.Name, text, [.. call.Arguments.Skip(1)], true, call);
  }

  private IrExpr TextOf(KExpression argument, string name) => this.Expression(argument, IrType.String) is { Type.IsString: true } text ? text
    : throw Refuse(KotlinFrontend.Memory, argument, $"{name} of a Regex takes a String here");

  /// <summary>
  /// The members of a string with a regular expression: <c>replace</c>, <c>replaceFirst</c>,
  /// <c>split</c>, <c>matches</c>, <c>contains</c>, and <c>toRegex</c>; <see langword="null"/> where the
  /// call is none of them.
  /// </summary>
  private IrExpr? RegexOfString(string name, IrExpr receiver, IReadOnlyList<KExpression> arguments, KCall call) {
    if (name == "toRegex" && arguments.Count <= 1 && call.Trailing is null)
      return this.NewRegex(receiver, arguments.Count == 1 ? arguments[0] : null, call);

    if (name is not ("replace" or "replaceFirst" or "split" or "matches" or "contains") || arguments.Count == 0 || arguments[0] is KNamedArgument or KSpread or KLambda
      || !this.IsRegex(this.Probe(() => this.Expression(arguments[0], null)).Type))
      return null;

    var regex = this.Expression(arguments[0], null);
    return this.RegexMember(regex, name == "contains" ? "containsMatchIn" : name, receiver, [.. arguments.Skip(1)], false, call);
  }

  /// <summary>Whether an expression is a match, its type that of the class of the matches.</summary>
  private bool IsMatch(KExpression expression) {
    var type = this.Probe(() => this.Expression(expression, null)).Type;
    return this._match is { } match && type == IrType.Object(match.Type!);
  }

  /// <summary>
  /// <c>match.groups[i]</c> (#3865): the group, or <c>null</c> for one that took no part in the match; an
  /// index past the last throws as the list does. <see langword="null"/> where the receiver is no match's groups.
  /// </summary>
  private IrExpr? GroupOfMatch(KIndex index) {
    if (index.Receiver is not KMember { Name: "groups", Safe: false } groups || !this.IsMatch(groups.Receiver))
      return null;

    var at = this.Expression(index.Index, IrType.I32);
    var list = new IrFieldLoad(this.Expression(groups.Receiver, null), this.MatchClass(index).Fields[3]);
    var group = this.Once(Get(list, at), "group");
    var found = IrType.Optional(this.GroupType(index));
    return new IrConditional(new IrFieldLoad(group, this.GroupClass(index).Fields[2]), new IrSome(group), new IrNone(found));
  }

  /// <summary><c>match.groups.size</c> (#3865): the number of groups with the whole match; <see langword="null"/> for any other member.</summary>
  private IrExpr? GroupCount(KMember member)
    => member is { Name: "size", Safe: false, Receiver: KMember { Name: "groups", Safe: false } groups } && this.IsMatch(groups.Receiver)
      ? new IrCollection(IrCollectionOp.ListCount, IrType.I32, [new IrFieldLoad(this.Expression(groups.Receiver, null), this.MatchClass(member).Fields[3])])
      : null;

  /// <summary>
  /// <c>val (a, b) = match.destructured</c> (#3865): the values of the groups from the first, in order, an
  /// empty string for a group without a match; a name past the last group throws, as <c>componentN</c> of
  /// Kotlin's <c>Destructured</c> does. <see langword="false"/> where the value is no match's <c>destructured</c>.
  /// </summary>
  private bool DestructureMatch(KDestructuring destructuring, List<IrStmt> into) {
    if (destructuring.Initializer is not KMember { Name: "destructured", Safe: false } member || !this.IsMatch(member.Receiver))
      return false;

    var values = this.Once(new IrFieldLoad(this.Expression(member.Receiver, null), this.MatchClass(member).Fields[1]), "destructured");
    for (var index = 0; index < destructuring.Names.Count; ++index) {
      if (destructuring.Names[index] == "_")
        continue;

      var local = this.NewLocal(destructuring.Names[index], IrType.String);
      this.Flush(into);
      into.Add(new IrDeclare(local, Get(values, Integer(index + 1))));
      this.Scope.Add(destructuring.Names[index], new Variable(local, destructuring.Mutable));
    }

    return true;
  }

  #endregion

}
