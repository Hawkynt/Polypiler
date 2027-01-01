using System.Collections.Generic;

namespace Polypiler.Core.Frontends.VisualBasic.Parsing;

// The syntax of a classic Visual Basic (VB6 / VBA) standard module as [MS-VBAL] section 5 gives it,
// for what the parser reads. Every node carries the line it starts on; a construct the parser
// recognizes but the frontend does not import is kept as VbaUnsupported with its name.

internal abstract record VbaNode(int Line);

internal sealed record VbaTypeRef(string Name, int Line) : VbaNode(Line);

internal sealed record VbaBound(VbaExpr? Lower, VbaExpr Upper);

internal sealed record VbaVariable(string Name, VbaTypeRef? Type, bool IsDynamicArray, IReadOnlyList<VbaBound> Bounds, int Line) : VbaNode(Line) {

  public bool IsArray => this.IsDynamicArray || this.Bounds.Count > 0;

}

internal sealed record VbaParameter(bool ByVal, bool Optional, string Name, VbaTypeRef? Type, bool IsArray, VbaExpr? Default, int Line) : VbaNode(Line);

#region Declarations

internal abstract record VbaDeclaration(int Line) : VbaNode(Line);

internal sealed record VbaOption(string Text, int Line) : VbaDeclaration(Line);

internal sealed record VbaTypeDeclaration(bool IsPublic, string Name, IReadOnlyList<VbaVariable> Fields, int Line) : VbaDeclaration(Line);

internal sealed record VbaEnumMember(string Name, VbaExpr? Value, int Line);

internal sealed record VbaEnumDeclaration(bool IsPublic, string Name, IReadOnlyList<VbaEnumMember> Members, int Line) : VbaDeclaration(Line);

internal sealed record VbaConstDeclaration(bool IsPublic, string Name, VbaTypeRef? Type, VbaExpr Value, int Line) : VbaDeclaration(Line);

internal sealed record VbaVariableDeclaration(bool IsPublic, IReadOnlyList<VbaVariable> Variables, int Line) : VbaDeclaration(Line);

internal sealed record VbaProcedure(bool IsPublic, bool IsFunction, string Name, IReadOnlyList<VbaParameter> Parameters, VbaTypeRef? Returns, bool ReturnsArray, IReadOnlyList<VbaStatement> Body, int Line) : VbaDeclaration(Line) {

  /// <summary>Which accessor of a property of a class the procedure is, or <see cref="VbaAccessor.None"/> for a <c>Sub</c> or a <c>Function</c>.</summary>
  public VbaAccessor Accessor { get; init; }

  /// <summary>The name of the procedure in its class, which its body assigns its result by; <see langword="null"/> for a procedure of the module, whose name it is.</summary>
  public string? Member { get; init; }

  /// <summary>The name the body assigns the result by.</summary>
  public string ResultName => this.Member ?? this.Name;

  /// <summary>Whether the procedure is the default member of its class (VBScript's <c>Public Default</c>), which a value of an object and a call of one reach.</summary>
  public bool IsDefault { get; init; }

}

/// <summary>What a procedure of a class is beyond a <c>Sub</c> or a <c>Function</c>: <c>Property Get</c>, <c>Property Let</c> or <c>Property Set</c>.</summary>
internal enum VbaAccessor { None, Get, Let, Set }

/// <summary>
/// A class of VBScript (<c>Class … End Class</c>): its variables, each a field, and its procedures,
/// <c>Class_Initialize</c> and <c>Class_Terminate</c> among them.
/// </summary>
internal sealed record VbaClassDeclaration(string Name, IReadOnlyList<VbaVariableDeclaration> Fields, IReadOnlyList<VbaProcedure> Members, int Line) : VbaDeclaration(Line);

internal sealed record VbaUnsupportedDeclaration(string Construct, int Line) : VbaDeclaration(Line);

internal sealed record VbaModule(string? Name, IReadOnlyList<VbaDeclaration> Declarations);

#endregion

#region Statements

internal abstract record VbaStatement(int Line) : VbaNode(Line);

internal sealed record VbaDim(IReadOnlyList<VbaVariable> Variables, int Line) : VbaStatement(Line);

internal sealed record VbaLocalConst(string Name, VbaTypeRef? Type, VbaExpr Value, int Line) : VbaStatement(Line);

internal sealed record VbaAssign(VbaExpr Target, VbaExpr Value, int Line) : VbaStatement(Line) {

  /// <summary>Whether the value is stored as it is, an object too, as <c>For Each</c> gives its item: no <c>Let</c> of an object, which raises an error.</summary>
  public bool Binds { get; init; }

}

/// <summary><c>Set target = value</c>: the assignment of an object reference.</summary>
internal sealed record VbaSet(VbaExpr Target, VbaExpr Value, int Line) : VbaStatement(Line);

internal sealed record VbaCallStatement(VbaExpr Target, IReadOnlyList<VbaExpr> Arguments, int Line) : VbaStatement(Line);

internal sealed record VbaIfBranch(VbaExpr Condition, IReadOnlyList<VbaStatement> Body);

internal sealed record VbaIf(IReadOnlyList<VbaIfBranch> Branches, IReadOnlyList<VbaStatement>? Else, int Line) : VbaStatement(Line);

/// <summary>A clause of a <c>Case</c>: a value, <c>lower To upper</c>, or <c>Is op value</c>.</summary>
internal sealed record VbaCaseClause(VbaExpr Value, VbaExpr? Upper, string? Is);

internal sealed record VbaCase(IReadOnlyList<VbaCaseClause> Clauses, IReadOnlyList<VbaStatement> Body);

internal sealed record VbaSelect(VbaExpr Value, IReadOnlyList<VbaCase> Cases, IReadOnlyList<VbaStatement>? Else, int Line) : VbaStatement(Line);

internal sealed record VbaFor(string Variable, VbaExpr Start, VbaExpr End, VbaExpr? Step, IReadOnlyList<VbaStatement> Body, int Line) : VbaStatement(Line);

/// <summary>
/// <c>For Each item In collection … Next</c> (VBScript): the collection held in <see cref="Holder"/>,
/// which shares the array, so that a store into an element shows in the loop and an assignment of the
/// whole variable does not, then a counted loop by <see cref="Counter"/> over it whose first statement
/// gives the item its element. The two names are locals of the procedure the frontend declares.
/// </summary>
internal sealed record VbaForEach(string Variable, VbaExpr Collection, IReadOnlyList<VbaStatement> Body, string Holder, string Counter, int Line) : VbaStatement(Line) {

  /// <summary>The collection stored into the holder as it is.</summary>
  public VbaAssign Hold { get; } = new(new VbaName(Holder, "", Line), Collection, Line) { Binds = true };

  /// <summary>The loop over the holder's elements, the item given each first.</summary>
  public VbaFor Loop { get; } = new(Counter,
    new VbaCall(new VbaName("LBound", "", Line), [new VbaName(Holder, "", Line)], Line),
    new VbaCall(new VbaName("UBound", "", Line), [new VbaName(Holder, "", Line)], Line),
    null,
    [new VbaAssign(new VbaName(Variable, "", Line), new VbaCall(new VbaName(Holder, "", Line), [new VbaName(Counter, "", Line)], Line), Line) { Binds = true }, .. Body],
    Line);

}

/// <summary>A <c>Do</c> loop, or <c>While … Wend</c> (a pretest while).</summary>
internal sealed record VbaDo(bool PreTest, bool Until, VbaExpr? Condition, IReadOnlyList<VbaStatement> Body, int Line) : VbaStatement(Line);

internal sealed record VbaExit(string Kind, int Line) : VbaStatement(Line);

internal sealed record VbaGoTo(string Label, int Line) : VbaStatement(Line);

internal sealed record VbaLabel(string Name, int Line) : VbaStatement(Line);

/// <summary><c>On Error GoTo label</c>, <c>On Error GoTo 0</c> (<see cref="Label"/> <c>0</c>) or <c>On Error Resume Next</c> (<see cref="Label"/> <see langword="null"/>).</summary>
internal sealed record VbaOnError(string? Label, int Line) : VbaStatement(Line);

/// <summary><c>Resume</c> (empty), <c>Resume Next</c> or <c>Resume label</c>.</summary>
internal sealed record VbaResume(string Target, int Line) : VbaStatement(Line);

internal sealed record VbaReDimItem(VbaExpr Target, IReadOnlyList<VbaBound> Bounds, VbaTypeRef? Type);

internal sealed record VbaReDim(bool Preserve, IReadOnlyList<VbaReDimItem> Items, int Line) : VbaStatement(Line);

internal sealed record VbaErase(IReadOnlyList<VbaExpr> Targets, int Line) : VbaStatement(Line);

/// <summary><c>Error n</c>: raises the run-time error <c>n</c>.</summary>
internal sealed record VbaError(VbaExpr Number, int Line) : VbaStatement(Line);

internal sealed record VbaUnsupported(string Construct, int Line) : VbaStatement(Line);

#endregion

#region Expressions

internal abstract record VbaExpr(int Line) : VbaNode(Line);

/// <summary>An integer literal with its type character (<c>%</c>, <c>&amp;</c>, <c>^</c>) or none, and whether it was written in hexadecimal or octal with how many digits.</summary>
internal sealed record VbaInteger(long Value, string Suffix, int Digits, bool Radix, int Line) : VbaExpr(Line);

internal sealed record VbaFloat(double Value, string Suffix, int Line) : VbaExpr(Line);

internal sealed record VbaString(string Value, int Line) : VbaExpr(Line);

/// <summary>A date literal, <c>#1/2/2000#</c>: its value, days since 1899-12-30.</summary>
internal sealed record VbaDate(double Value, int Line) : VbaExpr(Line);

internal sealed record VbaBoolean(bool Value, int Line) : VbaExpr(Line);

/// <summary>The literal <c>Empty</c>: the value of a <c>Variant</c> that holds nothing yet.</summary>
internal sealed record VbaEmpty(int Line) : VbaExpr(Line);

/// <summary>The literal <c>Null</c>: the value of a <c>Variant</c> known to be missing.</summary>
internal sealed record VbaNull(int Line) : VbaExpr(Line);

/// <summary>An argument left out between commas: a built-in takes its default, a procedure of the script is refused (#1923).</summary>
internal sealed record VbaOmitted(int Line) : VbaExpr(Line);

/// <summary><c>New C</c>: a new object of a class of the module.</summary>
internal sealed record VbaNew(string Class, int Line) : VbaExpr(Line);

/// <summary>The literal <c>Nothing</c>: the reference to no object.</summary>
internal sealed record VbaNothing(int Line) : VbaExpr(Line);

/// <summary><c>Me</c>: the object a procedure of a class runs on.</summary>
internal sealed record VbaMe(int Line) : VbaExpr(Line);

/// <summary>A name with the type character it was written with, or none.</summary>
internal sealed record VbaName(string Name, string Suffix, int Line) : VbaExpr(Line);

internal sealed record VbaMember(VbaExpr Target, string Name, int Line) : VbaExpr(Line);

internal sealed record VbaCall(VbaExpr Target, IReadOnlyList<VbaExpr> Arguments, int Line) : VbaExpr(Line);

/// <summary>
/// A separator of <c>Debug.Print</c>'s output list (MS-VBAL §5.4.5.8): <c>;</c>, which writes nothing,
/// or <c>,</c>, which advances to the next print zone (<paramref name="Zone"/>). It stands among the
/// call's arguments and is no value.
/// </summary>
internal sealed record VbaPrintSeparator(bool Zone, int Line) : VbaExpr(Line);

internal sealed record VbaUnary(string Operator, VbaExpr Operand, int Line) : VbaExpr(Line);

internal sealed record VbaBinary(VbaExpr Left, string Operator, VbaExpr Right, int Line) : VbaExpr(Line);

/// <summary>An expression in parentheses, which a call statement's argument list tells apart.</summary>
internal sealed record VbaParenthesized(VbaExpr Inner, int Line) : VbaExpr(Line);

#endregion
