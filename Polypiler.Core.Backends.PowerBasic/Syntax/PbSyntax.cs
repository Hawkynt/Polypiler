using System.Collections.Generic;

namespace Polypiler.Core.Backends.PowerBasic.Syntax;

// The syntax tree of the PowerBASIC 3.5 module a module is written as, for the subset the backend
// writes. The emitter builds it from the IR, the target passes rewrite it and PbPrinter is the only
// place that turns it into text; PbSyntaxReader reads that text back. There is no node for
// parentheses: the printer puts them exactly where the precedence of PowerBASIC's operators needs
// them, so a tree has one text. Keywords are written in upper case, names as the emitter chose them.

/// <summary>A node of the PowerBASIC syntax tree.</summary>
public abstract record PbNode;

/// <summary>What stands in front of a statement or a declaration: blank lines, then comment lines.</summary>
/// <param name="BlankLines">The blank lines.</param>
/// <param name="Comments">The comment lines, without the apostrophe.</param>
public sealed record PbTrivia(int BlankLines, IReadOnlyList<string> Comments) {

  /// <summary>Nothing.</summary>
  public static PbTrivia None { get; } = new(0, []);

  /// <summary>One blank line.</summary>
  public static PbTrivia Blank { get; } = new(1, []);

}

#region Expressions

/// <summary>An expression.</summary>
public abstract record PbExpression : PbNode;

/// <summary>An integer literal; negative values are written with a minus sign, or as hexadecimal digits of their bits.</summary>
/// <param name="Value">The value.</param>
public sealed record PbInteger(long Value) : PbExpression {

  /// <summary>The type suffix written after the digits: empty, <c>%</c>, <c>&amp;</c>, <c>?</c>, <c>??</c>, <c>???</c> or <c>&amp;&amp;</c>.</summary>
  public string Suffix { get; init; } = "";

  /// <summary>Whether the literal is written as <c>&amp;H</c> and the hexadecimal digits of its bits.</summary>
  public bool Hex { get; init; }

  /// <summary>Whether the decimal digits are those of the bits read as unsigned: a <c>QWORD</c> past the largest <c>QUAD</c>.</summary>
  public bool Unsigned { get; init; }

}

/// <summary>A floating-point literal, <c>#</c> after the digits of a <c>DOUBLE</c> and <c>!</c> after those of a <c>SINGLE</c>.</summary>
/// <param name="Value">The value, finite.</param>
/// <param name="IsSingle">Whether it is a <c>SINGLE</c>.</param>
public sealed record PbFloat(double Value, bool IsSingle) : PbExpression;

/// <summary>A string literal of printable ASCII characters.</summary>
/// <param name="Value">The characters.</param>
public sealed record PbString(string Value) : PbExpression;

/// <summary>A name: a variable, a parameter, a procedure called without arguments, or a built-in.</summary>
/// <param name="Name">The name, with its type suffix where it has one.</param>
public sealed record PbName(string Name) : PbExpression;

/// <summary>A member of a record: <c>target.name</c>.</summary>
/// <param name="Target">The record.</param>
/// <param name="Name">The member.</param>
public sealed record PbMember(PbExpression Target, string Name) : PbExpression;

/// <summary>A call of a function or an element of an array: <c>target(arguments)</c>.</summary>
/// <param name="Target">The function or the array.</param>
/// <param name="Arguments">The arguments or the index.</param>
public sealed record PbCall(PbExpression Target, IReadOnlyList<PbExpression> Arguments) : PbExpression;

/// <summary>A whole array as an argument: <c>name()</c>.</summary>
/// <param name="Name">The array.</param>
public sealed record PbArrayArgument(string Name) : PbExpression;

/// <summary>A unary operator: <c>-</c> or <c>NOT</c>.</summary>
/// <param name="Operator">The operator.</param>
/// <param name="Operand">The operand.</param>
public sealed record PbUnary(string Operator, PbExpression Operand) : PbExpression;

/// <summary>A binary operator.</summary>
/// <param name="Left">The left operand.</param>
/// <param name="Operator">The operator, as PowerBASIC writes it.</param>
/// <param name="Right">The right operand.</param>
public sealed record PbBinary(PbExpression Left, string Operator, PbExpression Right) : PbExpression;

#endregion

#region Types

/// <summary>A type as <c>AS</c> names it.</summary>
/// <param name="Name">The name, such as <c>LONG</c>.</param>
public sealed record PbTypeName(string Name) : PbNode;

/// <summary>The bounds of a dimension: <c>lower TO upper</c>.</summary>
/// <param name="Lower">The lower bound.</param>
/// <param name="Upper">The upper bound.</param>
public sealed record PbBounds(PbExpression Lower, PbExpression Upper) : PbNode;

/// <summary>A variable as a declaration names it.</summary>
/// <param name="Name">The name.</param>
/// <param name="Type">The type.</param>
public sealed record PbVariable(string Name, PbTypeName Type) : PbNode {

  /// <summary>Whether it is an array, written <c>name()</c> when it has no bounds.</summary>
  public bool IsArray { get; init; }

  /// <summary>The bounds of an array with a size.</summary>
  public IReadOnlyList<PbBounds> Bounds { get; init; } = [];

}

#endregion

#region Statements

/// <summary>A statement.</summary>
public abstract record PbStatement : PbNode {

  /// <summary>What stands in front of it.</summary>
  public PbTrivia Leading { get; init; } = PbTrivia.None;

}

/// <summary><c>LOCAL</c> variables of a procedure, or <c>STATIC</c> ones that keep their values between calls.</summary>
/// <param name="Variables">The variables.</param>
public sealed record PbLocal(IReadOnlyList<PbVariable> Variables) : PbStatement {

  /// <summary>Whether the variables are <c>STATIC</c>: zero on the first call, then what the last call left.</summary>
  public bool IsStatic { get; init; }

}

/// <summary>An assignment: <c>target = value</c>.</summary>
/// <param name="Target">A variable, an element or a member.</param>
/// <param name="Value">The value.</param>
public sealed record PbAssign(PbExpression Target, PbExpression Value) : PbStatement;

/// <summary>The call of a <c>SUB</c>: <c>CALL name(arguments)</c>.</summary>
/// <param name="Name">The procedure.</param>
/// <param name="Arguments">The arguments.</param>
public sealed record PbCallStatement(string Name, IReadOnlyList<PbExpression> Arguments) : PbStatement;

/// <summary>A branch of an <c>IF</c>: its condition and its statements.</summary>
/// <param name="Condition">The condition.</param>
/// <param name="Body">The statements.</param>
public sealed record PbIfBranch(PbExpression Condition, IReadOnlyList<PbStatement> Body) : PbNode;

/// <summary>A block <c>IF</c> with its <c>ELSEIF</c> branches and its <c>ELSE</c>.</summary>
/// <param name="Branches">The <c>IF</c> and every <c>ELSEIF</c>.</param>
/// <param name="Else">The statements of the <c>ELSE</c>, or <see langword="null"/>.</param>
public sealed record PbIf(IReadOnlyList<PbIfBranch> Branches, IReadOnlyList<PbStatement>? Else) : PbStatement;

/// <summary>A value of a <c>CASE</c>.</summary>
/// <param name="Value">The value.</param>
public sealed record PbCaseClause(PbExpression Value) : PbNode;

/// <summary>A <c>CASE</c> of a <c>SELECT CASE</c>.</summary>
/// <param name="Clauses">The values.</param>
/// <param name="Body">The statements.</param>
public sealed record PbCase(IReadOnlyList<PbCaseClause> Clauses, IReadOnlyList<PbStatement> Body) : PbNode;

/// <summary><c>SELECT CASE value</c> with its cases and its <c>CASE ELSE</c>.</summary>
/// <param name="Value">The value.</param>
/// <param name="Cases">The cases.</param>
/// <param name="Else">The statements of the <c>CASE ELSE</c>, or <see langword="null"/>.</param>
public sealed record PbSelect(PbExpression Value, IReadOnlyList<PbCase> Cases, IReadOnlyList<PbStatement>? Else) : PbStatement;

/// <summary>The test of a <c>DO</c> loop: <c>WHILE</c> or <c>UNTIL</c> a condition.</summary>
/// <param name="Until">Whether the loop runs until the condition holds.</param>
/// <param name="Condition">The condition.</param>
public sealed record PbLoopTest(bool Until, PbExpression Condition) : PbNode;

/// <summary>A <c>DO … LOOP</c> with its test before or after the body, or none.</summary>
/// <param name="Pre">The test after <c>DO</c>.</param>
/// <param name="Post">The test after <c>LOOP</c>.</param>
/// <param name="Body">The statements.</param>
public sealed record PbDoLoop(PbLoopTest? Pre, PbLoopTest? Post, IReadOnlyList<PbStatement> Body) : PbStatement;

/// <summary><c>EXIT</c> of a <c>DO</c>, a <c>FUNCTION</c> or a <c>SUB</c>.</summary>
/// <param name="Kind">The keyword after <c>EXIT</c>.</param>
public sealed record PbExit(string Kind) : PbStatement;

/// <summary><c>ITERATE</c>: the next pass of the innermost <c>DO</c> loop.</summary>
public sealed record PbIterate : PbStatement;

/// <summary><c>GOTO label</c>.</summary>
/// <param name="Label">The label.</param>
public sealed record PbGoTo(string Label) : PbStatement;

/// <summary>A label, on a line of its own.</summary>
/// <param name="Name">The label.</param>
public sealed record PbLabel(string Name) : PbStatement;

/// <summary><c>REDIM target(bounds)</c>: a new array in a dynamic array variable.</summary>
/// <param name="Target">The array variable.</param>
/// <param name="Bounds">Its bounds.</param>
public sealed record PbReDim(PbExpression Target, PbBounds Bounds) : PbStatement {

  /// <summary>Whether it keeps the elements the old and the new bounds share, <c>REDIM PRESERVE</c>.</summary>
  public bool Preserve { get; init; }

}

/// <summary><c>SHIFT LEFT</c> or <c>SHIFT RIGHT</c> of an integer variable by a count.</summary>
/// <param name="Left">Whether the bits move left.</param>
/// <param name="Target">The variable.</param>
/// <param name="Count">The count.</param>
public sealed record PbShift(bool Left, PbExpression Target, PbExpression Count) : PbStatement;

/// <summary><c>ERROR number</c>: raises a run-time error.</summary>
/// <param name="Number">The error number.</param>
public sealed record PbError(PbExpression Number) : PbStatement;

/// <summary><c>GOSUB label</c>: runs the statements from a label of the procedure up to a <c>RETURN</c>, then goes on after it.</summary>
/// <param name="Label">The label.</param>
public sealed record PbGoSub(string Label) : PbStatement;

/// <summary><c>RETURN</c>: back to the statement after the last <c>GOSUB</c>.</summary>
public sealed record PbReturn : PbStatement;

/// <summary><c>ON ERROR GOTO label</c>: a run-time error of the procedure, or of a procedure it calls that arms none, goes to the label.</summary>
/// <param name="Label">The label of the handler.</param>
public sealed record PbOnError(string Label) : PbStatement;

/// <summary><c>RESUME label</c>: leaves the error handler for a label of the procedure.</summary>
/// <param name="Label">The label.</param>
public sealed record PbResume(string Label) : PbStatement;

/// <summary><c>RESTORE</c>: the next <c>READ</c> takes the first <c>DATA</c> item of the module.</summary>
public sealed record PbRestore : PbStatement;

/// <summary><c>READ target</c>: the next <c>DATA</c> item into a variable or an element.</summary>
/// <param name="Target">The variable or element.</param>
public sealed record PbRead(PbExpression Target) : PbStatement;

/// <summary><c>RANDOMIZE seed</c>: seeds the generator <c>RND</c> draws from.</summary>
/// <param name="Seed">The seed.</param>
public sealed record PbRandomize(PbExpression Seed) : PbStatement;

/// <summary><c>PRINT value</c>: a line of standard output; <c>PRINT value;</c>, the value without the line's end, where <see cref="Continues"/>.</summary>
/// <param name="Value">The value.</param>
public sealed record PbPrint(PbExpression Value) : PbStatement {

  /// <summary>Whether the line goes on after the value: a semicolon behind it.</summary>
  public bool Continues { get; init; }

}

#endregion

#region Declarations

/// <summary>A declaration at the level of the module.</summary>
public abstract record PbDeclaration : PbNode {

  /// <summary>What stands in front of it.</summary>
  public PbTrivia Leading { get; init; } = PbTrivia.None;

}

/// <summary>A metastatement such as <c>$ERROR BOUNDS ON</c>.</summary>
/// <param name="Text">Its text, with the dollar sign.</param>
public sealed record PbMeta(string Text) : PbDeclaration;

/// <summary><c>DATA item, item, ...</c>: numbers a <c>READ</c> takes in order, each as PowerBASIC reads it.</summary>
/// <param name="Items">The items, each a decimal number.</param>
public sealed record PbData(IReadOnlyList<string> Items) : PbDeclaration;

/// <summary>A variable of the module that every procedure sees: <c>DIM name AS SHARED type</c>.</summary>
/// <param name="Variable">The variable.</param>
public sealed record PbShared(PbVariable Variable) : PbDeclaration;

/// <summary>
/// A user-defined type: <c>TYPE name</c>, whose fields follow one another, or <c>UNION name</c>, whose
/// fields share their first byte, each field on its own line up to <c>END TYPE</c> or <c>END UNION</c>.
/// </summary>
/// <param name="Name">The name of the type.</param>
/// <param name="IsUnion">Whether it is a <c>UNION</c>.</param>
/// <param name="Fields">The fields, in order.</param>
public sealed record PbRecord(string Name, bool IsUnion, IReadOnlyList<PbVariable> Fields) : PbDeclaration {

  /// <summary>Whether it is one of the backend's helpers rather than a type of the module.</summary>
  public bool IsHelper { get; init; }

}

/// <summary>A parameter of a procedure.</summary>
/// <param name="ByVal">Whether it is passed by value.</param>
/// <param name="Name">The name.</param>
/// <param name="Type">The type.</param>
public sealed record PbParameter(bool ByVal, string Name, PbTypeName Type) : PbNode {

  /// <summary>Whether it is an array, passed by reference as <c>name() AS type</c>.</summary>
  public bool IsArray { get; init; }

}

/// <summary>
/// A <c>FUNCTION</c> or a <c>SUB</c>: a function's name carries the suffix of its result type, and the
/// result is assigned to that name. The module declares each one with a <c>DECLARE</c> line first.
/// </summary>
/// <param name="Name">The name, with the suffix of the result type for a function.</param>
/// <param name="Parameters">The parameters.</param>
/// <param name="Returns">The result type of a function; <see langword="null"/> for a sub.</param>
/// <param name="Body">The statements.</param>
public sealed record PbProcedure(string Name, IReadOnlyList<PbParameter> Parameters, PbTypeName? Returns, IReadOnlyList<PbStatement> Body) : PbDeclaration {

  /// <summary>Whether it is one of the backend's helpers rather than a function of the module.</summary>
  public bool IsHelper { get; init; }

  /// <summary>Whether it is a <c>FUNCTION</c>.</summary>
  public bool IsFunction => this.Returns is not null;

}

/// <summary>Statements of the main program, which run when the program starts.</summary>
/// <param name="Body">The statements.</param>
public sealed record PbMain(IReadOnlyList<PbStatement> Body) : PbDeclaration;

/// <summary>A PowerBASIC source file: its header comment and its declarations.</summary>
/// <param name="Name">The name of the module.</param>
/// <param name="Header">The lines of the comment at its top.</param>
/// <param name="Declarations">The declarations, in order.</param>
public sealed record PbModule(string Name, IReadOnlyList<string> Header, IReadOnlyList<PbDeclaration> Declarations) : PbNode;

#endregion
