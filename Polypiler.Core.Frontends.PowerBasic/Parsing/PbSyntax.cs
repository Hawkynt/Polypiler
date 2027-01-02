using System.Collections.Generic;

namespace Polypiler.Core.Frontends.PowerBasic.Parsing;

// The syntax of a PowerBASIC 3.5 program for what the parser reads. Every node carries the file and the
// line it starts on; a statement the parser recognizes but the frontend does not import yet is kept as
// PbUnsupported with its name, which the lowering reports.

/// <summary>Where a node starts: the file and the 1-based line.</summary>
internal readonly record struct PbAt(string File, int Line);

internal abstract record PbNode(PbAt At);

/// <summary>A type as written after <c>AS</c>: a keyword or the name of a <c>TYPE</c>, with the length of a fixed-length <c>STRING * n</c>, and <c>PTR</c> after it for a pointer to it.</summary>
internal sealed record PbTypeRef(string Name, PbExpr? Length, PbAt At) : PbNode(At) {

  /// <summary>Whether the type is a pointer to the type named: <c>AS INTEGER PTR</c>.</summary>
  public bool IsPointer { get; init; }

  /// <summary>The type arguments of pb36's <c>AS Name OF type</c> (#4220), <see langword="null"/> for any other type.</summary>
  public IReadOnlyList<PbTypeRef>? Arguments { get; init; }

  /// <summary>Whether the type is pb36's nullable of the type named: <c>AS INTEGER?</c> (#4208).</summary>
  public bool IsNullable { get; init; }

}

/// <summary>A type parameter of pb36's generic <c>TYPE</c> or procedure (#4220), with its constraint: <c>NUMERIC</c>, <c>ANY</c> or none.</summary>
internal sealed record PbTypeParameter(string Name, string? Constraint, PbAt At) : PbNode(At);

/// <summary>The bounds of one dimension of an array: <c>upper</c> or <c>lower TO upper</c>.</summary>
internal sealed record PbBound(PbExpr? Lower, PbExpr Upper);

/// <summary>A variable of a <c>DIM</c>, <c>STATIC</c>, <c>LOCAL</c>, <c>SHARED</c> or <c>REDIM</c>, or a field of a <c>TYPE</c>.</summary>
/// <param name="Name">The name without its suffix.</param>
/// <param name="Suffix">The type suffix it was written with, or empty.</param>
/// <param name="Bounds">The bounds of an array, empty for <c>()</c> and for a scalar.</param>
/// <param name="IsArray">Whether the name is followed by parentheses.</param>
/// <param name="Type">The <c>AS</c> type, or <see langword="null"/>.</param>
/// <param name="Shared">Whether the <c>AS</c> clause says <c>SHARED</c> (<c>DIM x AS SHARED INTEGER</c>).</param>
internal sealed record PbVariable(string Name, string Suffix, IReadOnlyList<PbBound> Bounds, bool IsArray, PbTypeRef? Type, bool Shared, PbAt At) : PbNode(At) {

  /// <summary>
  /// The values of pb36's <c>DIM a() = { ... }</c> without a suffix or an <c>AS</c> type, which the array takes
  /// its element type from; <see langword="null"/> for any other variable.
  /// </summary>
  public IReadOnlyList<PbExpr>? Elements { get; init; }

  /// <summary>pb36's <c>DIM x [AS type] = value</c>: the value the variable starts with, <see langword="null"/> for none.</summary>
  public PbExpr? Initializer { get; init; }

  /// <summary>Whether the variable takes its type from its initializer: it has one, and neither a suffix nor an <c>AS</c> type.</summary>
  public bool Inferred => this.Initializer is not null && this.Type is null && this.Suffix.Length == 0;

}

/// <summary>A parameter of a procedure.</summary>
internal sealed record PbParameter(string Name, string Suffix, bool ByVal, bool IsArray, PbTypeRef? Type, PbAt At) : PbNode(At);

#region Statements

internal abstract record PbStatement(PbAt At) : PbNode(At);

/// <summary>What declares variables: <c>DIM</c>, <c>STATIC</c>, <c>LOCAL</c>, <c>SHARED</c> with types, <c>REDIM</c>.</summary>
internal enum PbDeclareKind { Dim, Static, Local, Shared, ReDim }

/// <summary>A declaration of variables; <see cref="Shared"/> is <c>DIM SHARED</c>, <see cref="Preserve"/> <c>REDIM PRESERVE</c>.</summary>
internal sealed record PbDim(PbDeclareKind Kind, bool Shared, bool Preserve, IReadOnlyList<PbVariable> Variables, PbAt At) : PbStatement(At) {

  /// <summary>The segment of memory <c>DIM ... AT</c> lays the array over, <see langword="null"/> for an array of its own.</summary>
  public PbExpr? Segment { get; init; }

  /// <summary>Whether it is a <c>COMMON</c>, whose variables a <c>CHAIN</c> hands to the program it runs.</summary>
  public bool Common { get; init; }

  /// <summary>Whether <c>DIM VIRTUAL</c> puts the arrays in expanded memory.</summary>
  public bool Virtual { get; init; }

}

/// <summary>
/// An element of a pb36 array initializer literal: a value (<see cref="Value"/>), a range <c>lo TO hi</c>
/// (<see cref="Value"/> and <see cref="To"/>) or the spread <c>..arr</c> of an array (<see cref="Spread"/>).
/// </summary>
internal sealed record PbInitElement(PbExpr? Value, PbExpr? To, PbName? Spread);

/// <summary><c>DEF SEG [= segment]</c>: the segment <c>PEEK</c> and <c>POKE</c> reach, 0 without one.</summary>
internal sealed record PbDefSeg(PbExpr? Segment, PbAt At) : PbStatement(At);

/// <summary>An equate, <c>%NAME = value</c>.</summary>
internal sealed record PbEquate(string Name, PbExpr Value, PbAt At) : PbStatement(At);

internal sealed record PbAssign(PbExpr Target, PbExpr Value, PbAt At) : PbStatement(At) {

  /// <summary>The operator of pb36's compound assignment it was written as (<c>+=</c>, #4233), <see langword="null"/> for <c>=</c>.</summary>
  public string? Compound { get; init; }

}

/// <summary>A call of a <c>SUB</c>: <c>CALL name(args)</c>, <c>name args</c> or <c>name</c>.</summary>
internal sealed record PbCallStatement(string Name, string Suffix, IReadOnlyList<PbExpr> Arguments, PbAt At) : PbStatement(At) {

  /// <summary>The type arguments of a call of pb36's generic <c>SUB</c> given explicitly (#4220).</summary>
  public IReadOnlyList<PbTypeRef>? TypeArguments { get; init; }

}

/// <summary>pb36's call of a <c>TYPE</c> member as a statement, <c>o.M a</c> or <c>o.M(a)</c>: its parentheses are the argument list.</summary>
internal sealed record PbMemberCall(PbExpr Receiver, string Name, string Suffix, IReadOnlyList<PbExpr> Arguments, PbAt At) : PbStatement(At);

internal sealed record PbIfBranch(PbExpr Condition, IReadOnlyList<PbStatement> Body);

internal sealed record PbIf(IReadOnlyList<PbIfBranch> Branches, IReadOnlyList<PbStatement>? Else, PbAt At) : PbStatement(At);

/// <summary>A clause of a <c>CASE</c>: a value, <c>lower TO upper</c>, or a relation <c>&gt; value</c>.</summary>
internal sealed record PbCaseClause(PbExpr Value, PbExpr? Upper, string? Relation);

internal sealed record PbCase(IReadOnlyList<PbCaseClause> Clauses, IReadOnlyList<PbStatement> Body);

internal sealed record PbSelect(PbExpr Subject, IReadOnlyList<PbCase> Cases, IReadOnlyList<PbStatement>? Else, PbAt At) : PbStatement(At);

internal sealed record PbFor(PbExpr Counter, PbExpr Start, PbExpr End, PbExpr? Step, IReadOnlyList<PbStatement> Body, PbAt At) : PbStatement(At);

/// <summary>A <c>DO</c> loop, or <c>WHILE … WEND</c> (a pretest while).</summary>
internal sealed record PbDo(bool PreTest, bool Until, PbExpr? Condition, IReadOnlyList<PbStatement> Body, PbAt At) : PbStatement(At);

/// <summary><c>EXIT FOR</c>, <c>DO</c>, <c>SUB</c>, <c>FUNCTION</c>, <c>DEF</c>, <c>SELECT</c>, <c>IF</c> (<see cref="Kind"/> in upper case).</summary>
internal sealed record PbExit(string Kind, PbAt At) : PbStatement(At);

/// <summary><c>ITERATE FOR</c> or <c>ITERATE DO</c>.</summary>
internal sealed record PbIterate(string Kind, PbAt At) : PbStatement(At);

internal sealed record PbLabel(string Name, PbAt At) : PbStatement(At);

internal sealed record PbGoTo(string Label, PbAt At) : PbStatement(At);

internal sealed record PbGoSub(string Label, PbAt At) : PbStatement(At);

internal sealed record PbReturn(PbAt At) : PbStatement(At);

/// <summary><c>ON n GOTO l1, l2, …</c> or <c>ON n GOSUB …</c>.</summary>
/// <summary><c>GOTO DWORD address</c> and <c>GOSUB DWORD address</c>: a jump to the label whose <c>CODEPTR32</c> the address is.</summary>
internal sealed record PbJumpTo(PbExpr Address, bool GoSub, PbAt At) : PbStatement(At);

internal sealed record PbOnJump(PbExpr Selector, IReadOnlyList<string> Labels, bool GoSub, PbAt At) : PbStatement(At);

/// <summary><c>ON ERROR GOTO label</c>, <c>ON ERROR GOTO 0</c> (<see cref="Label"/> <see langword="null"/>) or <c>ON ERROR RESUME NEXT</c>.</summary>
internal sealed record PbOnError(string? Label, bool ResumeNext, PbAt At) : PbStatement(At);

/// <summary><c>EXIT FAR AT label</c>, which sets where a later <c>EXIT FAR</c> goes on, and <c>EXIT FAR</c>, which goes there out of every procedure called since (no label).</summary>
internal sealed record PbExitFar(string? Label, PbAt At) : PbStatement(At);

/// <summary>Where <c>RESUME</c> goes on: the statement that failed, the one after it, or a label.</summary>
internal enum PbResumeKind { Same, Next, Label }

/// <summary><c>RESUME</c>, <c>RESUME 0</c>, <c>RESUME NEXT</c> or <c>RESUME label</c>.</summary>
internal sealed record PbResume(PbResumeKind Kind, string? Label, PbAt At) : PbStatement(At);

/// <summary><c>ERROR n</c>: raises the error of that number.</summary>
internal sealed record PbRaise(PbExpr Code, PbAt At) : PbStatement(At);

/// <summary>pb36's <c>DEFER statement</c> (#4194): the statement runs when the enclosing block exits, normally or while a fault unwinds.</summary>
internal sealed record PbDefer(PbStatement Statement, PbAt At) : PbStatement(At);

/// <summary><c>ERRCLEAR</c> as a statement: <c>ERR</c> is 0 again.</summary>
internal sealed record PbErrClear(PbAt At) : PbStatement(At);

/// <summary><c>END</c>, <c>STOP</c> or <c>SYSTEM</c>: the end of the program.</summary>
internal sealed record PbEnd(PbAt At) : PbStatement(At);

/// <summary>An item of <c>PRINT</c>: an expression, or a separator.</summary>
internal abstract record PbPrintItem;

internal sealed record PbPrintValue(PbExpr Value) : PbPrintItem;

/// <summary><c>;</c>, which writes nothing, or <c>,</c>, which advances to the next print zone.</summary>
internal sealed record PbPrintSeparator(bool Zone) : PbPrintItem;

/// <summary><c>PRINT</c> to the screen, or with <see cref="File"/> to the file of that number (<c>PRINT #n, …</c>).</summary>
internal sealed record PbPrint(IReadOnlyList<PbPrintItem> Items, PbAt At) : PbStatement(At) {

  public PbExpr? File { get; init; }

  /// <summary>The format of <c>PRINT USING</c>, <see langword="null"/> for a plain <c>PRINT</c>.</summary>
  public PbExpr? Using { get; init; }

}

/// <summary>The modes of <c>OPEN</c>, numbered as the file table keeps them: 0 is a number that is not open.</summary>
internal enum PbFileMode {
  Input = 1,
  Output,
  Append,
  Random,
  Binary
}

/// <summary><c>OPEN path FOR mode AS #n [LEN = length]</c>, or the older <c>OPEN mode$, #n, path[, length]</c>.</summary>
internal sealed record PbOpen(PbExpr Path, PbFileMode Mode, PbExpr Number, PbExpr? Length, PbAt At) : PbStatement(At);

/// <summary><c>CLOSE</c> or <c>RESET</c> of the files of the numbers, all of them for none.</summary>
internal sealed record PbClose(IReadOnlyList<PbExpr> Numbers, PbAt At) : PbStatement(At);

/// <summary><c>WRITE [#n,] items</c>: strings quoted, numbers without blanks, separated by commas.</summary>
internal sealed record PbWrite(PbExpr? File, IReadOnlyList<PbExpr> Items, PbAt At) : PbStatement(At);

/// <summary><c>INPUT #n, targets</c>, or <c>LINE INPUT #n, target</c> with <see cref="Line"/>.</summary>
internal sealed record PbInputFile(PbExpr? File, bool Line, IReadOnlyList<PbExpr> Targets, PbAt At) : PbStatement(At) {

  /// <summary>The prompt of a console <c>INPUT</c>, <see langword="null"/> for none.</summary>
  public string? Prompt { get; init; }

  /// <summary>Whether a semicolon follows the prompt, which adds PowerBASIC's question mark.</summary>
  public bool Question { get; init; }

}

/// <summary>
/// A statement of the run-time library that takes its arguments as they come, a left-out one
/// <see langword="null"/>: <c>CLS</c>, <c>LOCATE</c>, <c>COLOR</c>, <c>WIDTH</c>, <c>PALETTE</c>,
/// <c>RANDOMIZE</c>, <c>SLEEP</c>, <c>DELAY</c>, <c>BEEP</c> and <c>SOUND</c>.
/// </summary>
internal sealed record PbRuntimeStatement(string Keyword, IReadOnlyList<PbExpr?> Arguments, PbAt At) : PbStatement(At);

/// <summary><c>ANY set</c>: the characters of a set, as an argument of <c>INSTR</c>, <c>TALLY</c>, <c>EXTRACT$</c> and <c>REMOVE$</c>.</summary>
internal sealed record PbAny(PbExpr Value, PbAt At) : PbExpr(At);

/// <summary>The <c>FUNCTION</c> of <c>FUNCTION = value</c>: the result of the function the statement stands in.</summary>
internal sealed record PbResult(PbAt At) : PbExpr(At);

/// <summary><c>REPLACE [ANY] find WITH replacement IN target</c>.</summary>
internal sealed record PbReplace(bool Any, PbExpr Find, PbExpr With, PbExpr Target, PbAt At) : PbStatement(At);

/// <summary><c>LSET target = value</c>, or <c>RSET</c> with <see cref="Right"/>: the value in the length of the target.</summary>
internal sealed record PbJustify(bool Right, PbExpr Target, PbExpr Value, PbAt At) : PbStatement(At);

/// <summary><c>ASC(target, position) = code</c>: one character of a string replaced.</summary>
internal sealed record PbAscAssign(PbExpr Target, PbExpr Position, PbExpr Value, PbAt At) : PbStatement(At);

/// <summary><c>ARRAY SORT a(start) FOR n, ...</c> or <c>ARRAY SCAN</c>: the array from its start element on, and the clauses.</summary>
internal sealed record PbArrayStatement(bool Scan, PbName Array, PbExpr? Start, PbExpr? Count, IReadOnlyList<PbArrayOption> Options, PbAt At) : PbStatement(At);

/// <summary>A clause of <c>ARRAY SORT</c> or <c>ARRAY SCAN</c>: <c>FROM a TO b</c>, <c>DESCEND</c>, <c>TAGARRAY t(s)</c>, <c>TO v</c> or a relation and its match.</summary>
internal sealed record PbArrayOption(string Kind, PbExpr? Value, PbExpr? Other);

/// <summary><c>FIELD #n, width AS name$, ...</c>: windows on the record of a file that a bare <c>GET</c> and <c>PUT</c> move.</summary>
internal sealed record PbField(PbExpr File, IReadOnlyList<PbFieldItem> Items, PbAt At) : PbStatement(At);

/// <summary>A window of <c>FIELD</c>: its width and the string variable it is.</summary>
internal sealed class PbFieldItem(PbExpr width, PbExpr target) {

  public PbExpr Width { get; } = width;

  public PbExpr Target { get; } = target;
}

/// <summary><c>BIT SET</c>, <c>BIT RESET</c> or <c>BIT TOGGLE</c> of one bit of an integer.</summary>
internal sealed record PbBitStatement(string Operation, PbExpr Target, PbExpr Bit, PbAt At) : PbStatement(At);

/// <summary><c>MKDIR</c>, <c>RMDIR</c> or <c>CHDIR</c> of a path.</summary>
internal sealed record PbDirectory(string Keyword, PbExpr Path, PbAt At) : PbStatement(At);

/// <summary>An argument of a statement of the run-time library, <see langword="null"/> where it is left out.</summary>
internal sealed record PbArgument(PbExpr? Value);

/// <summary>The prompt of a console <c>INPUT</c> and whether a semicolon follows it.</summary>
internal sealed record PbInputPrompt(string Text, bool Question);

/// <summary><c>GET #n[, record][, variable]</c> or <c>PUT</c>.</summary>
internal sealed record PbRecordIo(bool Put, PbExpr File, PbExpr? Record, PbExpr? Variable, PbAt At) : PbStatement(At);

/// <summary><c>GET$ #n, count, target</c>.</summary>
internal sealed record PbGetBytes(PbExpr File, PbExpr Count, PbExpr Target, PbAt At) : PbStatement(At);

/// <summary><c>PUT$ #n, value</c>.</summary>
internal sealed record PbPutBytes(PbExpr File, PbExpr Value, PbAt At) : PbStatement(At);

/// <summary><c>SEEK #n, position</c>.</summary>
internal sealed record PbSeek(PbExpr File, PbExpr Position, PbAt At) : PbStatement(At);

/// <summary><c>KILL path</c>.</summary>
internal sealed record PbKill(PbExpr Path, PbAt At) : PbStatement(At);

/// <summary><c>SETEOF #n</c>: the file ends where the program is in it.</summary>
internal sealed record PbSetEof(PbExpr File, PbAt At) : PbStatement(At);

/// <summary><c>NAME old AS new</c>.</summary>
internal sealed record PbRename(PbExpr From, PbExpr To, PbAt At) : PbStatement(At);

/// <summary><c>INCR target[, amount]</c> or <c>DECR</c>.</summary>
internal sealed record PbIncrement(PbExpr Target, PbExpr? Amount, bool Decrement, PbAt At) : PbStatement(At);

internal sealed record PbSwap(PbExpr Left, PbExpr Right, PbAt At) : PbStatement(At);

/// <summary><c>SHIFT LEFT|RIGHT target, count</c> or <c>ROTATE LEFT|RIGHT</c>.</summary>
internal sealed record PbShift(bool Left, bool Rotate, PbExpr Target, PbExpr Count, PbAt At) : PbStatement(At);

/// <summary><c>MID$(target, start[, length]) = value</c>.</summary>
internal sealed record PbMidAssign(PbExpr Target, PbExpr Start, PbExpr? Length, PbExpr Value, PbAt At) : PbStatement(At);

/// <summary><c>DATA</c>: its items, each the text and whether it was quoted.</summary>
internal sealed record PbData(IReadOnlyList<(string Text, bool Quoted)> Items, PbAt At) : PbStatement(At);

internal sealed record PbRead(IReadOnlyList<PbExpr> Targets, PbAt At) : PbStatement(At);

/// <summary><c>RESTORE [label]</c>.</summary>
internal sealed record PbRestore(string? Label, PbAt At) : PbStatement(At);

/// <summary><c>ERASE</c> of arrays.</summary>
/// <summary>A name with its type suffix, as a statement lists array names.</summary>
internal sealed record PbArrayName(string Name, string Suffix);

/// <summary><c>OPTION BASE</c>: the lower bound of the arrays whose dimensions give none.</summary>
internal sealed record PbOptionBase(PbExpr Base, PbAt At) : PbStatement(At);

internal sealed record PbErase(IReadOnlyList<PbArrayName> Names, PbAt At) : PbStatement(At);

/// <summary>A metastatement: its name and the rest of its line, which <c>$ERROR</c> and <c>$STACK</c> are read from and the others (<c>$DYNAMIC</c>, <c>$COMPILE</c>, …) need nothing of.</summary>
internal sealed record PbMeta(string Name, string Rest, PbAt At) : PbStatement(At);

/// <summary>A statement the frontend recognizes but does not import yet, by its name.</summary>
internal sealed record PbUnsupported(string Construct, PbAt At) : PbStatement(At);

/// <summary><c>SUB</c>, <c>FUNCTION</c> or <c>DEF FN</c>; it stands where it is written among the statements of the main program.</summary>
internal sealed record PbProcedure(bool IsFunction, bool IsDefFn, string Name, string Suffix, IReadOnlyList<PbParameter> Parameters, PbTypeRef? Returns, bool IsStatic, IReadOnlyList<PbStatement> Body, PbAt At) : PbStatement(At) {

  /// <summary>
  /// The name a pb36 <c>TYPE</c> member has inside its <c>TYPE</c>, which its body names its result by; the procedure
  /// itself is <c>Type.Member</c>, with the record as its first parameter <c>THIS</c>. <see langword="null"/> for
  /// a procedure of its own.
  /// </summary>
  public string? Member { get; init; }

  /// <summary>The name the body of an instance of a generic procedure (#4220) gives its result, its template's; <see langword="null"/> for any other procedure.</summary>
  public string? Template { get; init; }

  /// <summary>The type parameters of pb36's generic procedure (#4220), empty for any other.</summary>
  public IReadOnlyList<PbTypeParameter> TypeParameters { get; init; } = [];

  /// <summary><c>GET</c> or <c>SET</c> for an accessor of a pb36 <c>PROPERTY</c> (#4178), <see langword="null"/> for any other procedure.</summary>
  public string? Accessor { get; init; }

  /// <summary>The hidden field of the record an accessor's <c>FIELD</c> names, <see langword="null"/> for any other procedure.</summary>
  public string? Backing { get; init; }

}

/// <summary>pb36's <c>PROPERTY P AS T</c> in a <c>TYPE</c>: both automatic accessors over one hidden field.</summary>
internal sealed record PbAutoProperty(PbProcedure Get, PbProcedure Set, PbAt At) : PbNode(At);

/// <summary><c>TYPE name … END TYPE</c>.</summary>
internal sealed record PbTypeDeclaration(string Name, IReadOnlyList<PbVariable> Fields, PbAt At) : PbStatement(At) {

  /// <summary>pb36's <c>SUB</c> and <c>FUNCTION</c> members, lifted to procedures <c>Type.Member</c> that take the record as <c>THIS</c>.</summary>
  public IReadOnlyList<PbProcedure> Methods { get; init; } = [];

  /// <summary>The type parameters of pb36's generic <c>TYPE</c> (#4220), empty for any other.</summary>
  public IReadOnlyList<PbTypeParameter> TypeParameters { get; init; } = [];

  /// <summary>Whether it is a <c>UNION</c>, whose fields all start at its first byte.</summary>
  public bool IsUnion { get; init; }

}

/// <summary>pb36's <c>TYPE Name AS type</c> (#4242): another name of a type, resolved where it is used.</summary>
internal sealed record PbTypeAlias(string Name, PbTypeRef Type, PbAt At) : PbStatement(At);

/// <summary>A member of pb36's <c>ENUM</c>, with the value it is set to, <see langword="null"/> for the previous one plus one.</summary>
internal sealed record PbEnumMember(string Name, PbExpr? Value, PbAt At);

/// <summary>pb36's <c>ENUM Name [AS type] ... END ENUM</c> (#4242): integer constants, and the name an alias of their type.</summary>
internal sealed record PbEnum(string Name, PbTypeRef? Type, IReadOnlyList<PbEnumMember> Members, PbAt At) : PbStatement(At);

/// <summary><c>DECLARE SUB|FUNCTION …</c>: nothing the lowering needs, the procedure itself is in the source.</summary>
internal sealed record PbDeclare(string Name, PbAt At) : PbStatement(At);

/// <summary><c>DEFINT</c>, <c>DEFLNG</c>, …: the default type of names by their first letter.</summary>
internal sealed record PbDefType(string Type, IReadOnlyList<(char From, char To)> Ranges, PbAt At) : PbStatement(At);

#endregion

#region Expressions

internal abstract record PbExpr(PbAt At) : PbNode(At);

/// <summary>An integer literal with its suffix, and whether it was written with a radix (<c>&amp;H</c>, <c>&amp;O</c>, <c>&amp;B</c>) with the bits that pick its type.</summary>
internal sealed record PbInteger(long Value, string Suffix, bool Radix, int Bits, PbAt At) : PbExpr(At);

/// <summary>A floating-point literal with its suffix and the significant digits written.</summary>
internal sealed record PbFloat(double Value, string Suffix, int Digits, PbAt At) : PbExpr(At);

internal sealed record PbString(string Value, PbAt At) : PbExpr(At);

/// <summary>A name with the suffix it was written with; an equate keeps its <c>%</c>.</summary>
internal sealed record PbName(string Name, string Suffix, PbAt At) : PbExpr(At) {

  /// <summary>The type arguments of a call of pb36's generic procedure given explicitly, <c>Max OF LONG (3, 4)</c> (#4220).</summary>
  public IReadOnlyList<PbTypeRef>? TypeArguments { get; init; }

}

/// <summary><c>name(arguments)</c>: an element of an array or the call of a function, which the lowering tells apart.</summary>
internal sealed record PbCall(PbExpr Target, IReadOnlyList<PbExpr> Arguments, PbAt At) : PbExpr(At);

/// <summary><c>record.field</c>.</summary>
internal sealed record PbMember(PbExpr Target, string Name, PbAt At, string Suffix = "") : PbExpr(At);

/// <summary>pb36's <c>x ?? d</c> (#4208): the value of the nullable <c>x</c>, or <c>d</c> when it is empty.</summary>
internal sealed record PbCoalesce(PbExpr Nullable, PbExpr Default, PbAt At) : PbExpr(At);

/// <summary>pb36's <c>x?.m</c> (#4208): the member of the nullable's value, or the default when it is empty.</summary>
internal sealed record PbNullMember(PbExpr Nullable, string Name, string Suffix, PbAt At) : PbExpr(At);

internal sealed record PbUnary(string Operator, PbExpr Operand, PbAt At) : PbExpr(At);

internal sealed record PbBinary(PbExpr Left, string Operator, PbExpr Right, PbAt At) : PbExpr(At);

/// <summary>pb36's ternary <c>IF(condition, whenTrue, whenFalse)</c> (#4198), which evaluates only the arm it selects.</summary>
internal sealed record PbTernary(PbExpr Condition, PbExpr WhenTrue, PbExpr WhenFalse, PbAt At) : PbExpr(At);

/// <summary>An expression in parentheses, or an argument written <c>BYVAL</c>, which is passed as a value however the parameter is declared.</summary>
internal sealed record PbParenthesized(PbExpr Inner, PbAt At, bool ByVal = false) : PbExpr(At);

/// <summary><c>@p</c> and <c>@p[index]</c>: what a pointer points at, or the element <c>index</c> targets after it.</summary>
internal sealed record PbDeref(PbName Pointer, PbExpr? Index, PbAt At) : PbExpr(At);

#endregion

/// <summary>A parsed program: its statements in the order written, procedures and types among them.</summary>
internal sealed record PbProgram(IReadOnlyList<PbStatement> Statements);
