using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.VisualBasic.Parsing;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.VisualBasic.Lowering;

/// <summary>
/// The object the Windows Script Host gives a script, <c>WScript</c>, in a procedure as at the top of
/// the script, <c>Option Explicit</c> or not (#1769). <c>WScript.Echo</c> writes its arguments to
/// standard output, one space between two, as the host converts them: <c>Null</c> as <c>null</c>, a
/// <c>Boolean</c> as <c>-1</c> or <c>0</c> (the conversion to text without its words), every other
/// value as <c>CStr</c> writes it. <c>WScript.Arguments</c> is the host's arguments, <c>WScript.Quit</c>
/// its exit, <c>WScript.StdOut</c> and <c>WScript.StdErr</c> its output streams (#1842),
/// <c>WScript.StdIn</c> its standard input (#1844). The host's other members are refused by name.
/// </summary>
internal sealed partial class VbaLowerer {

  /// <summary>Whether a name is the host's object: <c>WScript</c> in a script, where no variable of that name hides it.</summary>
  private bool IsHost(string name)
    => this.Script && string.Equals(name, "WScript", StringComparison.OrdinalIgnoreCase) && this.Lookup(name) is null && !this._localConstants.ContainsKey(name) && !this._constants.ContainsKey(name);

  /// <summary><c>WScript.Echo</c>: the text of each argument, one space between two, as one line.</summary>
  private IrWriteLine Echo(IReadOnlyList<VbaExpr> arguments, int line) {
    var parts = this.InOrder(arguments, argument => this.Echoed(this.LetValue(this.Expression(argument)), line));
    if (parts.Count == 0)
      return new IrWriteLine(new IrStrConst(""));
    var text = parts.Skip(1).Aggregate(parts[0], (joined, part) => new IrIntrinsic(IrIntrinsicOp.StrConcat, IrType.String, [joined, new IrStrConst(" "), part]));
    return new IrWriteLine(text);
  }

  /// <summary>
  /// <c>MsgBox</c> as a statement (#1923): cscript opens a modal dialog, which a console translation has
  /// no form of. The host model writes the prompt to standard output as <c>WScript.Echo</c> writes a
  /// value, after the buttons, the title, the help file and the context are evaluated, in order, and
  /// dropped. Its value, the button pressed, is refused where it is used.
  /// </summary>
  private IEnumerable<IrStmt> MsgBox(IReadOnlyList<VbaExpr> arguments, int line) {
    if (arguments.Count == 0 || arguments[0] is VbaOmitted)
      throw this.Unresolved(line, "MsgBox without a prompt");
    if (arguments.Count > 5)
      throw this.Unresolved(line, $"MsgBox takes at most 5 arguments, not {arguments.Count}");

    var prompt = this.Temporary(IrType.String, this.Echoed(this.LetValue(this.Expression(arguments[0])), line));
    foreach (var argument in arguments.Skip(1).Where(argument => argument is not VbaOmitted)) {
      var value = this.Expression(argument);
      if (!Pure(value.Expr))
        this._pending.Add(new IrExprStmt(value.Expr));
    }

    return [new IrWriteLine(new IrLocalRef(prompt))];
  }

  /// <summary>The text the host writes a value as.</summary>
  private IrExpr Echoed(VbaValue value, int line) {
    if (value.Type.Kind == VbaKind.Boolean && !value.Type.IsVariant)
      return new IrConditional(value.Expr, new IrStrConst("-1"), new IrStrConst("0"));
    if (!value.Type.IsVariant)
      return this.Text(value, line);

    var held = new IrLocalRef(this.Temporary(IrType.Variant, value.Expr));
    IrExpr Is(IrVariantTag tag) => new IrBinary(IrBinaryOp.Equal, new IrVariantTagOf(held), I32((int)tag));
    var text = this.HelperCall((value.Tags & VbaTags.Currency) != VbaTags.None ? "PlyVarTextC" : "PlyVarText", held);
    if ((value.Tags & VbaTags.Boolean) != VbaTags.None)
      text = new IrConditional(Is(IrVariantTag.Bool), new IrConditional(new IrVariantValue(held, IrVariantTag.Bool) { IsTested = true }, new IrStrConst("-1"), new IrStrConst("0")), text);
    if ((value.Tags & VbaTags.Null) != VbaTags.None)
      text = new IrConditional(Is(IrVariantTag.Null), new IrStrConst("null"), text);
    return text;
  }

  /// <summary>Whether an expression is the member of a name of the host's object.</summary>
  private bool IsHostMember(VbaExpr expression, string name)
    => expression is VbaMember { Target: VbaName { Name: var host }, Name: var member } && this.IsHost(host) && Is(member, name);

  private static bool Is(string name, string expected) => string.Equals(name, expected, StringComparison.OrdinalIgnoreCase);

  private static IrExpr Arguments() => IrHost.Of(IrHostOp.Arguments);

  /// <summary>
  /// A member of the host as a value: <c>WScript.Arguments.Count</c> and <c>.Length</c>, and
  /// <c>WScript.ScriptFullName</c>, the full path of the program that runs, with <c>WScript.ScriptName</c>,
  /// its text after the last <c>\</c> or <c>/</c> (#1874); <see langword="null"/> for a member of anything
  /// else. Every other member of the host is refused by name.
  /// </summary>
  private VbaValue? HostMember(VbaMember member) {
    if (this.IsHostMember(member.Target, "Arguments")) {
      if (Is(member.Name, "Count") || Is(member.Name, "Length"))
        return new(new IrCollection(IrCollectionOp.ListCount, IrType.I32, [Arguments()]), VbaType.Long);
      throw this.Unsupported(member.Line, $"WScript.Arguments.{member.Name}, a member of the host's arguments other than Count, Length and Item");
    }
    if (this.IsHostMember(member.Target, "StdIn"))
      return this.StdInRead(member.Name, member.Line);
    if (member.Target is not VbaName { Name: var host } || !this.IsHost(host))
      return null;
    if (Is(member.Name, "ScriptFullName"))
      return new(IrHost.Of(IrHostOp.Program), VbaType.String);
    if (Is(member.Name, "ScriptName"))
      return new(this.HelperCall("PlyFileName", IrHost.Of(IrHostOp.Program)), VbaType.String);
    throw this.Unsupported(member.Line, $"WScript.{member.Name} as a value, a member of the host the frontend does not take");
  }

  /// <summary>
  /// <c>For Each</c> over <c>WScript.Arguments</c>: the counted loop by the loop's counter from 0 to
  /// <c>Count - 1</c>, whose first statement gives the item the argument.
  /// </summary>
  private static VbaFor OverArguments(VbaForEach each) {
    var line = each.Line;
    var arguments = (VbaMember)each.Collection;
    var last = new VbaBinary(new VbaMember(arguments, "Count", line), "-", new VbaInteger(1, "", 1, false, line), line);
    var item = new VbaAssign(new VbaName(each.Variable, "", line), new VbaCall(arguments, [new VbaName(each.Counter, "", line)], line), line);
    return new VbaFor(each.Counter, new VbaInteger(0, "", 1, false, line), last, null, [item, .. each.Body], line);
  }

  /// <summary>An argument of the script, <c>WScript.Arguments(i)</c> or <c>.Item(i)</c>; an index outside them raises 9.</summary>
  private VbaValue? HostArgument(VbaCall call) {
    if (call.Target is VbaMember { Target: var stream, Name: var read } && this.IsHostMember(stream, "StdIn")) {
      if (call.Arguments.Count != 0)
        throw this.Unsupported(call.Line, $"WScript.StdIn.{read} with {call.Arguments.Count} arguments");
      return this.StdInRead(read, call.Line);
    }
    if (!this.IsHostMember(call.Target, "Arguments") && !(call.Target is VbaMember { Target: var arguments, Name: var item } && Is(item, "Item") && this.IsHostMember(arguments, "Arguments")))
      return null;
    if (call.Arguments.Count != 1)
      throw this.Unsupported(call.Line, "an argument of the script taken without exactly one index");

    var list = this.Temporary(IrType.List(IrType.String), Arguments());
    var index = this.Temporary(IrType.I32, this.Coerce(this.LetValue(this.Expression(call.Arguments[0])), VbaType.Long, call.Line));
    var outside = new IrBinary(IrBinaryOp.LogicalOr, new IrBinary(IrBinaryOp.Less, new IrLocalRef(index), I32(0)),
      new IrBinary(IrBinaryOp.GreaterOrEqual, new IrLocalRef(index), new IrCollection(IrCollectionOp.ListCount, IrType.I32, [new IrLocalRef(list)])));
    this._pending.Add(new IrIf(outside, new IrBlock([Throw(IrExceptionClass.IndexOutOfRangeException)]), null));
    return new(new IrCollection(IrCollectionOp.ListGet, IrType.String, [new IrLocalRef(list), new IrLocalRef(index)]), VbaType.String);
  }

  /// <summary><c>WScript.Quit [code]</c>: the host's exit with the code as <c>CLng</c> converts it, 0 without one.</summary>
  private IrStmt Quit(IReadOnlyList<VbaExpr> arguments, int line) {
    if (arguments.Count > 1)
      throw this.Unsupported(line, "WScript.Quit with more than one argument");
    var code = arguments.Count == 0 ? I32(0) : this.Coerce(this.LetValue(this.Expression(arguments[0])), VbaType.Long, line);
    return new IrExprStmt(IrHost.Of(IrHostOp.Exit, code));
  }

  /// <summary>
  /// A write to <c>WScript.StdOut</c> or <c>WScript.StdErr</c>: <c>Write</c> the text of its argument,
  /// <c>WriteLine</c> that text and <c>vbCrLf</c>, <c>WriteBlankLines</c> as many <c>vbCrLf</c> as its
  /// argument says; <see langword="null"/> for a call of anything else.
  /// </summary>
  private IrStmt? HostWrite(VbaCallStatement call) {
    if (call.Target is not VbaMember { Target: var stream, Name: var method })
      return null;
    var output = this.IsHostMember(stream, "StdOut");
    if (this.IsHostMember(stream, "StdIn") && call.Arguments.Count == 0 && (Is(method, "ReadLine") || Is(method, "ReadAll")))
      return new IrExprStmt(this.StdInRead(method, call.Line).Expr);
    if (!output && !this.IsHostMember(stream, "StdErr")) {
      if (this.IsHostMember(stream, "StdIn") || this.IsHostMember(stream, "Arguments"))
        throw this.Unsupported(call.Line, $"WScript.{((VbaMember)stream).Name}.{method}, a member of the host the frontend does not take");
      return null;
    }

    var name = $"WScript.{((VbaMember)stream).Name}.{method}";
    IrExpr Text(int count) {
      if (call.Arguments.Count != count)
        throw this.Unsupported(call.Line, $"{name} with {call.Arguments.Count} arguments");
      if (count == 0)
        return new IrStrConst("");
      var value = this.LetValue(this.Expression(call.Arguments[0]));
      if (!value.Type.IsVariant || (value.Tags & VbaTags.Null) == VbaTags.None)
        return this.Text(value, call.Line);
      // The stream takes a string: Null is the type mismatch of the call, not the 94 of a conversion.
      var held = new IrLocalRef(this.Temporary(IrType.Variant, value.Expr));
      return new IrConditional(new IrBinary(IrBinaryOp.Equal, new IrVariantTagOf(held), I32((int)IrVariantTag.Null)), this.HelperCall("PlyVarMismatchText"), this.Text(value with { Expr = held }, call.Line));
    }

    IrExpr text;
    if (Is(method, "Write")) {
      text = Text(1);
    } else if (Is(method, "WriteLine")) {
      text = new IrIntrinsic(IrIntrinsicOp.StrConcat, IrType.String, [Text(Math.Min(call.Arguments.Count, 1)), new IrStrConst("\r\n")]);
    } else if (Is(method, "WriteBlankLines")) {
      if (call.Arguments.Count != 1)
        throw this.Unsupported(call.Line, $"{name} with {call.Arguments.Count} arguments");
      var lines = this.Temporary(IrType.I32, this.Coerce(this.LetValue(this.Expression(call.Arguments[0])), VbaType.Long, call.Line));
      text = new IrConditional(new IrBinary(IrBinaryOp.Less, new IrLocalRef(lines), I32(0)), new IrStrConst(""),
        new IrIntrinsic(IrIntrinsicOp.StrRepeat, IrType.String, [new IrStrConst("\r\n"), new IrLocalRef(lines)]));
    } else {
      throw this.Unsupported(call.Line, $"{name}, a member of the host's streams other than Write, WriteLine and WriteBlankLines");
    }

    return new IrExprStmt(IrHost.Of(output ? IrHostOp.WriteOutput : IrHostOp.WriteError, text));
  }

  #region Standard input

  /// <summary>Standard input, opened at its first read; made where the script names <c>WScript.StdIn</c>.</summary>
  private IrGlobal? _stdIn;

  /// <summary>The line <c>AtEndOfStream</c> read ahead, with its line end, empty at the end; null when none waits.</summary>
  private IrGlobal? _stdInAhead;

  /// <summary>Whether an expression names <c>WScript.StdIn</c>, as <see cref="PrepareErr"/> finds it before anything is declared.</summary>
  private bool NamesStdIn(VbaExpr expression)
    => this.Script && expression is VbaMember { Target: VbaName { Name: var host }, Name: var member } && Is(host, "WScript") && Is(member, "StdIn");

  /// <summary>Makes the globals of standard input where a script names it.</summary>
  private void PrepareStdIn(IEnumerable<VbaExpr> expressions) {
    if (!expressions.Any(this.NamesStdIn))
      return;
    this._stdIn = new IrGlobal("StdIn", IrHostFiles.TextFileType, null);
    this._stdInAhead = new IrGlobal("StdInAhead", IrType.String, new IrNull(IrType.String));
  }

  /// <summary>The globals of standard input the module uses.</summary>
  private IEnumerable<IrGlobal> StdInGlobals() => this._stdIn is { } input ? [input, this._stdInAhead!] : [];

  /// <summary>
  /// A read of <c>WScript.StdIn</c>: <c>ReadLine</c> the next line without its line end,
  /// <c>ReadAll</c> the rest, <c>AtEndOfStream</c> whether nothing is left; a read at the end raises 62.
  /// Its other members are refused by name.
  /// </summary>
  private VbaValue StdInRead(string member, int line) {
    var (name, type) = Is(member, "ReadLine") ? ("PlyStdInLine", VbaType.String)
      : Is(member, "ReadAll") ? ("PlyStdInAll", VbaType.String)
      : Is(member, "AtEndOfStream") ? ("PlyStdInEnd", VbaType.Boolean)
      : throw this.Unsupported(line, $"WScript.StdIn.{member}, a member of the host's standard input other than ReadLine, ReadAll and AtEndOfStream");
    this._objectHelpers.TryAdd(name, () => this.StdInHelper(name));
    return new(new IrCall(name, type.Ir, []), type);
  }

  /// <summary>
  /// The functions of standard input: <c>PlyStdIn</c> opens it once; <c>PlyStdInNext</c> gives the line
  /// read ahead, else the next one, with its line end; <c>PlyStdInLine</c>, <c>PlyStdInAll</c> and
  /// <c>PlyStdInEnd</c> are the three members.
  /// </summary>
  private IrFunction StdInHelper(string name) {
    var input = this._stdIn!;
    var ahead = this._stdInAhead!;
    var text = new IrLocal("t", IrType.String);
    var length = new IrLocal("n", IrType.I32);
    IrExpr Ahead() => new IrGlobalRef(ahead);
    IrExpr Text() => new IrLocalRef(text);
    IrExpr File() => new IrCall("PlyStdIn", IrHostFiles.TextFileType, []);
    IrExpr Empty(IrExpr value) => new IrBinary(IrBinaryOp.Equal, new IrIntrinsic(IrIntrinsicOp.StrLength, IrType.I32, [value]), I32(0));
    IrStmt AtEnd() => new IrIf(Empty(Text()), new IrBlock([this.RaiseStatement(62)]), null);
    IrExpr Ends(string end) => new IrIntrinsic(IrIntrinsicOp.StrEndsWith, IrType.Bool, [Text(), new IrStrConst(end)]);
    IrExpr Cut(int count) => new IrIntrinsic(IrIntrinsicOp.StrSubstring, IrType.String, [Text(), I32(0), new IrBinary(IrBinaryOp.Subtract, new IrLocalRef(length), I32(count))]);
    if (name != "PlyStdIn")
      this._objectHelpers.TryAdd("PlyStdIn", () => this.StdInHelper("PlyStdIn"));
    if (name is "PlyStdInLine" or "PlyStdInAll")
      this._objectHelpers.TryAdd("PlyStdInNext", () => this.StdInHelper("PlyStdInNext"));
    IrExpr Next() => new IrCall("PlyStdInNext", IrType.String, []);
    return name switch {
      "PlyStdIn" => new IrFunction(name, false, IrHostFiles.TextFileType, [], [], new IrBlock([
        new IrIf(new IrIsNull(new IrGlobalRef(input)), new IrBlock([new IrGlobalAssign(input, IrHost.Of(IrHostOp.Input))]), null),
        new IrReturn(new IrGlobalRef(input))
      ])),
      "PlyStdInNext" => new IrFunction(name, false, IrType.String, [], [text], new IrBlock([
        new IrDeclare(text, Ahead()),
        new IrIf(new IrIsNull(Text()), new IrBlock([new IrReturn(IrHost.Of(IrHostOp.ReadLine, File()))]), null),
        new IrGlobalAssign(ahead, new IrNull(IrType.String)),
        new IrReturn(Text())
      ])),
      "PlyStdInEnd" => new IrFunction(name, false, IrType.Bool, [], [], new IrBlock([
        new IrIf(new IrIsNull(Ahead()), new IrBlock([new IrGlobalAssign(ahead, IrHost.Of(IrHostOp.ReadLine, File()))]), null),
        new IrReturn(Empty(Ahead()))
      ])),
      "PlyStdInAll" => new IrFunction(name, false, IrType.String, [], [text], new IrBlock([
        new IrDeclare(text, new IrIntrinsic(IrIntrinsicOp.StrConcat, IrType.String, [Next(), IrHost.Of(IrHostOp.Read, File())])),
        AtEnd(),
        new IrReturn(Text())
      ])),
      _ => new IrFunction(name, false, IrType.String, [], [text, length], new IrBlock([
        new IrDeclare(text, Next()),
        AtEnd(),
        new IrDeclare(length, new IrIntrinsic(IrIntrinsicOp.StrLength, IrType.I32, [Text()])),
        new IrIf(Ends("\r\n"), new IrBlock([new IrReturn(Cut(2))]), null),
        new IrIf(new IrBinary(IrBinaryOp.LogicalOr, Ends("\n"), Ends("\r")), new IrBlock([new IrReturn(Cut(1))]), null),
        new IrReturn(Text())
      ]))
    };
  }

  #endregion

}
