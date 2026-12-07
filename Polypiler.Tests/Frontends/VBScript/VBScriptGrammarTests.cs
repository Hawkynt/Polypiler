using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core;
using Polypiler.Core.Frontends.VBScript;
using Polypiler.Core.Frontends.VBScript.Parsing;
using Polypiler.Tests.Frontends.VisualBasic;

namespace Polypiler.Tests.Frontends.VBScript;

/// <summary>
/// The VBScript parser generated from <c>vbscript.pgram</c>, the overlay of the classic Visual Basic
/// grammar (#1613): every form of the grammar gives the tree, and every error the diagnostics, the
/// hand-written parser it replaced gave - the cases below were run on both side by side, which agreed
/// on each - and the parse goes on after an error as that parser did.
/// </summary>
[TestFixture]
public sealed class VBScriptGrammarTests {

  /// <summary>The tree of a script on one line, or its diagnostics: those of the lexer, or of the parser.</summary>
  private static string Outcome(string source) {
    var diagnostics = new List<Diagnostic>();
    var tokens = VBScriptLexer.Tokenize("t.vbs", source, diagnostics);
    if (diagnostics.Count > 0)
      return "lex: " + string.Join(" | ", diagnostics.Select(diagnostic => diagnostic.ToString()));

    var program = VBScriptParser.Parse("t.vbs", tokens, diagnostics);
    return diagnostics.Count > 0 ? string.Join(" | ", diagnostics.Select(diagnostic => diagnostic.ToString())) : VbaTreeText.Shape(program);
  }

  /// <summary>Scenario: a typed declaration is refused with the same message as before.</summary>
  [Test]
  public void ATypedDeclaration_IsRefused() {
    var result = VBScriptFrontend.Import("t.vbs", "Dim x As Long\n");
    Assert.That(result.Module, Is.Null);
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.ToString()), Is.EqualTo(new[] { "t.vbs(1,7): error PLY2600: VBScript syntax error: expected end of statement, found 'As'" }));
  }

  /// <summary>A token knows where it starts and ends.</summary>
  [Test]
  public void Tokens_KnowTheirExtent() {
    var token = VBScriptLexer.Tokenize("t.vbs", "x = abc", [])[2];
    Assert.That((token.Start, token.End), Is.EqualTo((new Polypiler.Core.Syntax.SourcePosition(1, 5, 0), new Polypiler.Core.Syntax.SourcePosition(1, 8, 0))));
  }

  /// <summary>Every keyword of the grammar is a token kind of the lexer (<c>@literals</c>), so the parser matches none by its text.</summary>
  [Test]
  public void EveryKeyword_IsAKind() => Assert.That(VBScriptParser.Keywords.Concat(VBScriptParser.SoftKeywords), Is.Empty);

  /// <summary>Test design 4: the empty script is the empty tree.</summary>
  [TestCase("")]
  [TestCase("\n\n")]
  public void TheEmptyScript_IsTheEmptyTree(string source) => Assert.That(Outcome(source), Is.EqualTo("VbsProgram([])"));

  /// <summary>A script nested past the parser's limit is an error on the frontend's stack, not a crash; one just inside parses.</summary>
  [Test]
  public void DeepNesting_IsParsedOrRefused() {
    static string Nested(int depth) => "x = " + new string('(', depth) + "1" + new string(')', depth) + "\n";
    Assert.That(VBScriptFrontend.Import("t.vbs", Nested(9000)).Diagnostics, Is.Empty);
    Assert.That(string.Join("\n", VBScriptFrontend.Import("t.vbs", Nested(20000)).Diagnostics), Does.Contain("PLY2600").And.Contain("the script nests deeper than 200000 levels"));
  }

  /// <summary>The forms of scripts, declarations, classes, statements and expressions, and the errors of each missing item, the parse going on after each.</summary>
  [TestCase("", "VbsProgram([])")]
  [TestCase("\n\n:", "VbsProgram([])")]
  [TestCase("Option Explicit", "VbsProgram(OptionExplicit [])")]
  [TestCase("Option x", "t.vbs(1,8): error PLY2600: VBScript syntax error: expected 'Explicit', found 'x' | t.vbs(1,8): error PLY2600: VBScript syntax error: expected end of statement, found 'x'")]
  [TestCase("Option Explicit y\nDim a", "t.vbs(1,17): error PLY2600: VBScript syntax error: expected end of statement, found 'y'")]
  [TestCase("'@param a: i32\n'@return i32\nFunction F(a)\n'@param b: i32\nF = a\nEnd Function", "VbsProgram([VbsProcedureDecl(Function Name=F [VbsParam(Name=a ByRef)] [VbsAssignStmt(VbsIdentExpr(Name=F) VbsIdentExpr(Name=a))] IsPublic [@param a: i32 @return i32 @param b: i32])])")]
  [TestCase("Public Default Function F()\nEnd Function", "VbsProgram([VbsProcedureDecl(Function Name=F [] [] IsPublic [] IsDefault)])")]
  [TestCase("Private Default Function F()\nEnd Function", "t.vbs(1,9): error PLY2600: VBScript syntax error: expected variable name, found 'Default' | t.vbs(1,9): error PLY2600: VBScript syntax error: expected end of statement, found 'Default' | t.vbs(2,1): error PLY2600: VBScript syntax error: unexpected token 'End' in expression | t.vbs(2,5): error PLY2600: VBScript syntax error: unexpected token 'Function' in expression")]
  [TestCase("Public Const C = 1", "VbsProgram([VbsConstDecl([VbsConstant(Name=C VbsIntLit)] IsPublic)])")]
  [TestCase("Private Const C = 1, D", "t.vbs(1,23): error PLY2600: VBScript syntax error: expected '=', found '' | t.vbs(1,23): error PLY2600: VBScript syntax error: expected literal constant, found ''")]
  [TestCase("Private Const C = 1, D = 2", "VbsProgram([VbsConstDecl([VbsConstant(Name=C VbsIntLit) VbsConstant(Name=D VbsIntLit)])])")]
  [TestCase("Public x, y()", "VbsProgram([VbsDimDecl([VbsDimVar(Name=x []) VbsDimVar(Name=y [])] IsPublic)])")]
  [TestCase("Private a(5), b(1, 2)", "VbsProgram([VbsDimDecl([VbsDimVar(Name=a [VbsIntLit]) VbsDimVar(Name=b [VbsIntLit VbsIntLit])])])")]
  [TestCase("Public Sub S(ByVal a, ByRef b, c())\nEnd Sub", "VbsProgram([VbsProcedureDecl(Sub Name=S [VbsParam(Name=a) VbsParam(Name=b ByRef) VbsParam(Name=c ByRef)] [] IsPublic [])])")]
  [TestCase("Private Property Get P()\nP = 1\nEnd Property", "VbsProgram([VbsProcedureDecl(PropertyGet Name=P [] [VbsAssignStmt(VbsIdentExpr(Name=P) VbsIntLit)] [])])")]
  [TestCase("Public Property Let P(v)\nEnd Property", "VbsProgram([VbsProcedureDecl(PropertyLet Name=P [VbsParam(Name=v ByRef)] [] IsPublic [])])")]
  [TestCase("Property Set P(v)\nEnd Property", "VbsProgram([VbsProcedureDecl(PropertySet Name=P [VbsParam(Name=v ByRef)] [] IsPublic [])])")]
  [TestCase("Property P()\nEnd Property", "t.vbs(1,10): error PLY2600: VBScript syntax error: expected 'Get', 'Let', or 'Set' after 'Property'")]
  [TestCase("Property Get P(\nEnd Property", "t.vbs(1,16): error PLY2600: VBScript syntax error: expected parameter name, found '\n' | t.vbs(1,16): error PLY2600: VBScript syntax error: expected ')', found '\n'")]
  [TestCase("Function F(a b)\nEnd Function", "t.vbs(1,14): error PLY2600: VBScript syntax error: expected ')', found 'b' | t.vbs(1,15): error PLY2600: VBScript syntax error: unexpected token ')' in expression")]
  [TestCase("Function F(a(1))\nEnd Function", "t.vbs(1,14): error PLY2600: VBScript syntax error: expected ')', found '1' | t.vbs(1,14): error PLY2600: VBScript syntax error: expected ')', found '1' | t.vbs(1,15): error PLY2600: VBScript syntax error: unexpected token ')' in expression | t.vbs(1,16): error PLY2600: VBScript syntax error: expected end of statement, found ')'")]
  [TestCase("Function (a)\nEnd Function", "t.vbs(1,10): error PLY2600: VBScript syntax error: expected procedure name, found '('")]
  [TestCase("Function F()", "t.vbs(1,13): error PLY2600: VBScript syntax error: expected 'End', found '' | t.vbs(1,13): error PLY2600: VBScript syntax error: expected Function, found ''")]
  [TestCase("Function F()\nEnd Sub", "t.vbs(2,1): error PLY2600: VBScript syntax error: unexpected token 'End' in expression | t.vbs(2,5): error PLY2600: VBScript syntax error: unexpected token 'Sub' in expression | t.vbs(2,8): error PLY2600: VBScript syntax error: expected 'End', found '' | t.vbs(2,8): error PLY2600: VBScript syntax error: expected Function, found ''")]
  [TestCase("Sub S()\nEnd", "t.vbs(2,1): error PLY2600: VBScript syntax error: unexpected token 'End' in expression | t.vbs(2,4): error PLY2600: VBScript syntax error: expected 'End', found '' | t.vbs(2,4): error PLY2600: VBScript syntax error: expected Sub, found ''")]
  [TestCase("Sub S() x\nEnd Sub", "VbsProgram([VbsProcedureDecl(Sub Name=S [] [VbsCallStmt(VbsIdentExpr(Name=x) [])] IsPublic [])])")]
  [TestCase("Class C\nDim f\nPublic g\nPrivate h\nPublic Function M()\nM = 1\nEnd Function\nProperty Get P()\nEnd Property\nEnd Class", "VbsProgram([VbsClassDecl(Name=C [VbsDimDecl([VbsDimVar(Name=f [])] IsPublic) VbsDimDecl([VbsDimVar(Name=g [])] IsPublic) VbsDimDecl([VbsDimVar(Name=h [])])] [VbsProcedureDecl(Function Name=M [] [VbsAssignStmt(VbsIdentExpr(Name=M) VbsIntLit)] IsPublic []) VbsProcedureDecl(PropertyGet Name=P [] [] IsPublic [])])])")]
  [TestCase("Class C\nx = 1\nEnd Class", "t.vbs(2,6): error PLY2600: VBScript syntax error: unexpected statement inside Class declaration")]
  [TestCase("Class C\nConst K = 1\nEnd Class", "t.vbs(2,12): error PLY2600: VBScript syntax error: unexpected statement inside Class declaration")]
  [TestCase("Class C\nClass D\nEnd Class\nEnd Class", "t.vbs(2,1): error PLY2600: VBScript syntax error: unexpected token 'Class' in expression | t.vbs(2,8): error PLY2600: VBScript syntax error: unexpected statement inside Class declaration | t.vbs(4,1): error PLY2600: VBScript syntax error: unexpected token 'End' in expression | t.vbs(4,5): error PLY2600: VBScript syntax error: unexpected token 'Class' in expression")]
  [TestCase("Class C\nDim f", "t.vbs(2,6): error PLY2600: VBScript syntax error: expected 'End', found '' | t.vbs(2,6): error PLY2600: VBScript syntax error: expected 'Class', found ''")]
  [TestCase("Class\nEnd Class", "t.vbs(1,6): error PLY2600: VBScript syntax error: expected class name, found '\n'")]
  [TestCase("Class C\nEnd x", "t.vbs(2,1): error PLY2600: VBScript syntax error: unexpected token 'End' in expression | t.vbs(2,6): error PLY2600: VBScript syntax error: unexpected statement inside Class declaration | t.vbs(2,6): error PLY2600: VBScript syntax error: expected 'End', found '' | t.vbs(2,6): error PLY2600: VBScript syntax error: expected 'Class', found ''")]
  [TestCase("Class C\n'@param a\nFunction F(a)\nEnd Function\nEnd Class", "VbsProgram([VbsClassDecl(Name=C [] [VbsProcedureDecl(Function Name=F [VbsParam(Name=a ByRef)] [] IsPublic [@param a])])])")]
  [TestCase("Const = 1", "t.vbs(1,7): error PLY2600: VBScript syntax error: expected constant name, found '='")]
  [TestCase("Const C 1", "t.vbs(1,9): error PLY2600: VBScript syntax error: expected '=', found '1'")]
  [TestCase("Const C = -1.5", "VbsProgram([VbsConstDecl([VbsConstant(Name=C VbsUnaryExpr(Negate VbsFloatLit))] IsPublic)])")]
  [TestCase("Const C = +2", "VbsProgram([VbsConstDecl([VbsConstant(Name=C VbsUnaryExpr(Plus VbsIntLit))] IsPublic)])")]
  [TestCase("Const C = \"s\"", "VbsProgram([VbsConstDecl([VbsConstant(Name=C VbsStringLit)] IsPublic)])")]
  [TestCase("Const C = False", "VbsProgram([VbsConstDecl([VbsConstant(Name=C VbsBoolLit)] IsPublic)])")]
  [TestCase("Const C = Nothing: x = 1", "VbsProgram([VbsConstDecl([VbsConstant(Name=C VbsNothingLit)] IsPublic) VbsAssignStmt(VbsIdentExpr(Name=x) VbsIntLit)])")]
  [TestCase("If x Then Const C = Null Else y = 1", "VbsProgram([VbsIfStmt(VbsIdentExpr(Name=x) [VbsConstDecl([VbsConstant(Name=C VbsNullLit)])] [] [VbsAssignStmt(VbsIdentExpr(Name=y) VbsIntLit)])])")]
  [TestCase("Const C = Empty x", "t.vbs(1,17): error PLY2600: VBScript syntax error: expected literal constant, found 'x'")]
  [TestCase("Const C = B", "t.vbs(1,11): error PLY2600: VBScript syntax error: expected literal constant, found 'B'")]
  [TestCase("Const C = -B 1", "t.vbs(1,12): error PLY2600: VBScript syntax error: expected literal constant, found 'B'")]
  [TestCase("Const C = (2)", "VbsProgram([VbsConstDecl([VbsConstant(Name=C VbsIntLit)] IsPublic)])")]
  [TestCase("Const C = -(+2)", "VbsProgram([VbsConstDecl([VbsConstant(Name=C VbsUnaryExpr(Negate VbsUnaryExpr(Plus VbsIntLit)))] IsPublic)])")]
  [TestCase("Const C = (2", "t.vbs(1,13): error PLY2600: VBScript syntax error: expected ')', found ''")]
  [TestCase("Const C = -(2", "t.vbs(1,14): error PLY2600: VBScript syntax error: expected ')', found ''")]
  [TestCase("Dim", "t.vbs(1,4): error PLY2600: VBScript syntax error: expected variable name, found ''")]
  [TestCase("Dim a,", "t.vbs(1,7): error PLY2600: VBScript syntax error: expected variable name, found ''")]
  [TestCase("Dim a(1", "t.vbs(1,8): error PLY2600: VBScript syntax error: expected ')', found ''")]
  [TestCase("Dim a(1, 2", "t.vbs(1,11): error PLY2600: VBScript syntax error: expected ')', found ''")]
  [TestCase("Dim a(1, 2, 3)", "VbsProgram([VbsDimDecl([VbsDimVar(Name=a [VbsIntLit VbsIntLit VbsIntLit])] IsPublic)])")]
  [TestCase("Dim a(", "t.vbs(1,7): error PLY2600: VBScript syntax error: unexpected token '' in expression | t.vbs(1,7): error PLY2600: VBScript syntax error: expected ')', found ''")]
  [TestCase("ReDim a(5)", "VbsProgram([VbsReDimStmt([VbsDimVar(Name=a [VbsIntLit])])])")]
  [TestCase("ReDim Preserve a(n + 1), b(2)", "VbsProgram([VbsReDimStmt(Preserve [VbsDimVar(Name=a [VbsBinaryExpr(Add VbsIdentExpr(Name=n) VbsIntLit)]) VbsDimVar(Name=b [VbsIntLit])])])")]
  [TestCase("ReDim Preserve a(n + 1), b", "t.vbs(1,26): error PLY2600: VBScript syntax error: expected the upper bound of 'b' in ReDim")]
  [TestCase("x = 1", "VbsProgram([VbsAssignStmt(VbsIdentExpr(Name=x) VbsIntLit)])")]
  [TestCase("x = 1 2", "t.vbs(1,7): error PLY2600: VBScript syntax error: expected end of statement, found '2'")]
  [TestCase("x = 1: y = 2", "VbsProgram([VbsAssignStmt(VbsIdentExpr(Name=x) VbsIntLit) VbsAssignStmt(VbsIdentExpr(Name=y) VbsIntLit)])")]
  [TestCase("(a) = 1", "VbsProgram([VbsUnsupportedStmt(Construct=parenthesized assignment target)])")]
  [TestCase("(a)", "VbsProgram([VbsCallStmt(VbsIdentExpr(Name=a) [])])")]
  [TestCase("x.y.z = 1", "VbsProgram([VbsAssignStmt(VbsMemberExpr(VbsMemberExpr(VbsIdentExpr(Name=x))) VbsIntLit)])")]
  [TestCase("x.End = 1", "VbsProgram([VbsAssignStmt(VbsMemberExpr(VbsIdentExpr(Name=x)) VbsIntLit)])")]
  [TestCase("x. = 1", "t.vbs(1,4): error PLY2600: VBScript syntax error: expected member name after '.', found '='")]
  [TestCase("x(1, 2) = 3", "VbsProgram([VbsAssignStmt(VbsCallOrIndexExpr(VbsIdentExpr(Name=x) [VbsIntLit VbsIntLit]) VbsIntLit)])")]
  [TestCase("x(1", "t.vbs(1,4): error PLY2600: VBScript syntax error: expected ')', found ''")]
  [TestCase("F", "VbsProgram([VbsCallStmt(VbsIdentExpr(Name=F) [])])")]
  [TestCase("F 1, 2", "VbsProgram([VbsCallStmt(VbsIdentExpr(Name=F) [VbsIntLit VbsIntLit])])")]
  [TestCase("F(1)", "VbsProgram([VbsCallStmt(VbsIdentExpr(Name=F) [VbsIntLit])])")]
  [TestCase("F (1), 2", "VbsProgram([VbsCallStmt(VbsIdentExpr(Name=F) [VbsIntLit VbsIntLit])])")]
  [TestCase("F (a), 2", "VbsProgram([VbsCallStmt(VbsIdentExpr(Name=F) [VbsParenExpr(VbsIdentExpr(Name=a)) VbsIntLit])])")]
  [TestCase("F , 2", "VbsProgram([VbsCallStmt(VbsIdentExpr(Name=F) [VbsOmitted VbsIntLit])])")]
  [TestCase("x = F(, 2)", "VbsProgram([VbsAssignStmt(VbsIdentExpr(Name=x) VbsCallOrIndexExpr(VbsIdentExpr(Name=F) [VbsOmitted VbsIntLit]))])")]
  [TestCase("F() 1", "VbsProgram([VbsCallStmt(VbsCallOrIndexExpr(VbsIdentExpr(Name=F) []) [VbsIntLit])])")]
  [TestCase("Call F", "VbsProgram([VbsCallStmt(VbsIdentExpr(Name=F) [])])")]
  [TestCase("Call F(1, 2)", "VbsProgram([VbsCallStmt(VbsIdentExpr(Name=F) [VbsIntLit VbsIntLit])])")]
  [TestCase("Call 5", "VbsProgram([VbsCallStmt(VbsIntLit [])])")]
  [TestCase("Set o = New K", "VbsProgram([VbsAssignStmt(VbsIdentExpr(Name=o) VbsNewExpr IsSet)])")]
  [TestCase("Set o = New", "t.vbs(1,12): error PLY2600: VBScript syntax error: expected class name, found ''")]
  [TestCase("Set o 1", "t.vbs(1,7): error PLY2600: VBScript syntax error: expected '=', found '1'")]
  [TestCase("Set o = Nothing", "VbsProgram([VbsAssignStmt(VbsIdentExpr(Name=o) VbsNothingLit IsSet)])")]
  [TestCase("If a Then x = 1", "VbsProgram([VbsIfStmt(VbsIdentExpr(Name=a) [VbsAssignStmt(VbsIdentExpr(Name=x) VbsIntLit)] [])])")]
  [TestCase("If a Then x = 1 Else y = 2", "VbsProgram([VbsIfStmt(VbsIdentExpr(Name=a) [VbsAssignStmt(VbsIdentExpr(Name=x) VbsIntLit)] [] [VbsAssignStmt(VbsIdentExpr(Name=y) VbsIntLit)])])")]
  [TestCase("If a Then x = 1: y = 2 Else z = 3: w = 4", "VbsProgram([VbsIfStmt(VbsIdentExpr(Name=a) [VbsAssignStmt(VbsIdentExpr(Name=x) VbsIntLit) VbsAssignStmt(VbsIdentExpr(Name=y) VbsIntLit)] [] [VbsAssignStmt(VbsIdentExpr(Name=z) VbsIntLit) VbsAssignStmt(VbsIdentExpr(Name=w) VbsIntLit)])])")]
  [TestCase("If a Then : x = 1", "VbsProgram([VbsIfStmt(VbsIdentExpr(Name=a) [VbsAssignStmt(VbsIdentExpr(Name=x) VbsIntLit)] [])])")]
  [TestCase("If a Then x = 1 :", "VbsProgram([VbsIfStmt(VbsIdentExpr(Name=a) [VbsAssignStmt(VbsIdentExpr(Name=x) VbsIntLit)] [])])")]
  [TestCase("If a Then x = 1 : Else y = 2", "VbsProgram([VbsIfStmt(VbsIdentExpr(Name=a) [VbsAssignStmt(VbsIdentExpr(Name=x) VbsIntLit)] [] [VbsAssignStmt(VbsIdentExpr(Name=y) VbsIntLit)])])")]
  [TestCase("If a Then x = 1 y", "t.vbs(1,17): error PLY2600: VBScript syntax error: expected end of statement, found 'y'")]
  [TestCase("If a Then Else y = 2", "VbsProgram([VbsIfStmt(VbsIdentExpr(Name=a) [] [] [VbsAssignStmt(VbsIdentExpr(Name=y) VbsIntLit)])])")]
  [TestCase("If a Then x = 1 Else y = 2 Else z = 3", "t.vbs(1,28): error PLY2600: VBScript syntax error: unexpected token 'Else' in expression")]
  [TestCase("If a Then x = 1 Else : y = 2", "VbsProgram([VbsIfStmt(VbsIdentExpr(Name=a) [VbsAssignStmt(VbsIdentExpr(Name=x) VbsIntLit)] [] [VbsAssignStmt(VbsIdentExpr(Name=y) VbsIntLit)])])")]
  [TestCase("If a Then If b Then x = 1 Else y = 2", "VbsProgram([VbsIfStmt(VbsIdentExpr(Name=a) [VbsIfStmt(VbsIdentExpr(Name=b) [VbsAssignStmt(VbsIdentExpr(Name=x) VbsIntLit)] [] [VbsAssignStmt(VbsIdentExpr(Name=y) VbsIntLit)])] [])])")]
  [TestCase("If a Then\nx = 1\nElseIf b Then\nx = 2\nElse\nx = 3\nEnd If", "VbsProgram([VbsIfStmt(VbsIdentExpr(Name=a) [VbsAssignStmt(VbsIdentExpr(Name=x) VbsIntLit)] [VbsElseIf(VbsIdentExpr(Name=b) [VbsAssignStmt(VbsIdentExpr(Name=x) VbsIntLit)])] [VbsAssignStmt(VbsIdentExpr(Name=x) VbsIntLit)])])")]
  [TestCase("If a Then\nx = 1", "t.vbs(2,6): error PLY2600: VBScript syntax error: expected 'End', found '' | t.vbs(2,6): error PLY2600: VBScript syntax error: expected 'If', found ''")]
  [TestCase("If a Then\nElse\nElseIf b Then\nEnd If", "t.vbs(3,1): error PLY2600: VBScript syntax error: unexpected token 'ElseIf' in expression | t.vbs(3,10): error PLY2600: VBScript syntax error: expected end of statement, found 'Then'")]
  [TestCase("If a Then\nElse\nElse\nEnd If", "t.vbs(3,1): error PLY2600: VBScript syntax error: unexpected token 'Else' in expression")]
  [TestCase("If a x = 1\nEnd If", "t.vbs(1,6): error PLY2600: VBScript syntax error: expected 'Then', found 'x' | t.vbs(2,1): error PLY2600: VBScript syntax error: unexpected token 'End' in expression | t.vbs(2,5): error PLY2600: VBScript syntax error: unexpected token 'If' in expression")]
  [TestCase("If a Then\nEnd x", "t.vbs(2,1): error PLY2600: VBScript syntax error: unexpected token 'End' in expression | t.vbs(2,6): error PLY2600: VBScript syntax error: expected 'End', found '' | t.vbs(2,6): error PLY2600: VBScript syntax error: expected 'If', found ''")]
  [TestCase("If a Then\nElseIf b\nEnd If", "t.vbs(2,9): error PLY2600: VBScript syntax error: expected 'Then', found '\n'")]
  [TestCase("If a Then\n'@param x\nx = 1\nEnd If", "VbsProgram([VbsIfStmt(VbsIdentExpr(Name=a) [VbsAssignStmt(VbsIdentExpr(Name=x) VbsIntLit)] [])])")]
  [TestCase("Select Case x\nCase 1, 2\ny = 1\nCase Else\ny = 2\nEnd Select", "VbsProgram([VbsSelectStmt(VbsIdentExpr(Name=x) [VbsCaseClause([VbsIntLit VbsIntLit] [VbsAssignStmt(VbsIdentExpr(Name=y) VbsIntLit)])] [VbsAssignStmt(VbsIdentExpr(Name=y) VbsIntLit)])])")]
  [TestCase("Select Case x\nEnd Select", "VbsProgram([VbsSelectStmt(VbsIdentExpr(Name=x) [])])")]
  [TestCase("Select Case x\n\nCase 1\nEnd Select", "VbsProgram([VbsSelectStmt(VbsIdentExpr(Name=x) [VbsCaseClause([VbsIntLit] [])])])")]
  [TestCase("Select x\nEnd Select", "t.vbs(1,8): error PLY2600: VBScript syntax error: expected 'Case', found 'x'")]
  [TestCase("Select Case x\nCase 1 To 5\nEnd Select", "t.vbs(2,8): error PLY2600: VBScript syntax error: unexpected token 'To' in expression")]
  [TestCase("Select Case x\nCase Else\nCase 1\nEnd Select", "t.vbs(3,1): error PLY2600: VBScript syntax error: unexpected token 'Case' in expression")]
  [TestCase("Select Case x\nCase 1\ny = 1", "t.vbs(3,6): error PLY2600: VBScript syntax error: expected 'End', found '' | t.vbs(3,6): error PLY2600: VBScript syntax error: expected 'Select', found ''")]
  [TestCase("Select Case x\n'@param z\nCase 1\nEnd Select", "t.vbs(2,1): error PLY2600: VBScript syntax error: expected 'End', found '@param z' | t.vbs(2,1): error PLY2600: VBScript syntax error: expected 'Select', found '@param z' | t.vbs(2,1): error PLY2600: VBScript syntax error: expected end of statement, found '@param z' | t.vbs(4,1): error PLY2600: VBScript syntax error: unexpected token 'End' in expression | t.vbs(4,5): error PLY2600: VBScript syntax error: unexpected token 'Select' in expression")]
  [TestCase("Select Case x\nEnd Sub", "t.vbs(2,5): error PLY2600: VBScript syntax error: expected 'Select', found 'Sub' | t.vbs(2,5): error PLY2600: VBScript syntax error: expected end of statement, found 'Sub'")]
  [TestCase("For i = 1 To 10 Step 2\nx = i\nNext i", "t.vbs(3,6): error PLY2600: VBScript syntax error: expected end of statement, found 'i'")]
  [TestCase("For i = 1 To 10 Step 2\nx = i\nNext", "VbsProgram([VbsForStmt(Variable=i VbsIntLit VbsIntLit VbsIntLit [VbsAssignStmt(VbsIdentExpr(Name=x) VbsIdentExpr(Name=i))])])")]
  [TestCase("For i = 1 To 10\nNext", "VbsProgram([VbsForStmt(Variable=i VbsIntLit VbsIntLit [])])")]
  [TestCase("For i 1 To 2\nNext", "t.vbs(1,7): error PLY2600: VBScript syntax error: expected '=', found '1'")]
  [TestCase("For i = 1 2\nNext", "t.vbs(1,11): error PLY2600: VBScript syntax error: expected 'To', found '2'")]
  [TestCase("For = 1 To 2\nNext", "t.vbs(1,5): error PLY2600: VBScript syntax error: expected loop variable, found '='")]
  [TestCase("For i = 1 To 2\nx = 1", "t.vbs(2,6): error PLY2600: VBScript syntax error: expected 'Next', found ''")]
  [TestCase("For Each v In c\nx = v\nNext v", "t.vbs(3,6): error PLY2600: VBScript syntax error: expected end of statement, found 'v'")]
  [TestCase("For Each v In c\nx = v\nNext", "VbsProgram([VbsForEachStmt(Variable=v VbsIdentExpr(Name=c) [VbsAssignStmt(VbsIdentExpr(Name=x) VbsIdentExpr(Name=v))])])")]
  [TestCase("For Each v c\nNext", "t.vbs(1,12): error PLY2600: VBScript syntax error: expected 'In', found 'c'")]
  [TestCase("For Each In c\nNext", "t.vbs(1,10): error PLY2600: VBScript syntax error: expected loop variable, found 'In'")]
  [TestCase("Do While a\nx = 1\nLoop", "VbsProgram([VbsDoLoopStmt(VbsIdentExpr(Name=a) [VbsAssignStmt(VbsIdentExpr(Name=x) VbsIntLit)])])")]
  [TestCase("Do Until a\nLoop", "VbsProgram([VbsDoLoopStmt(IsUntil VbsIdentExpr(Name=a) [])])")]
  [TestCase("Do\nLoop While a", "VbsProgram([VbsDoLoopStmt(IsPostCondition VbsIdentExpr(Name=a) [])])")]
  [TestCase("Do\nLoop Until a", "VbsProgram([VbsDoLoopStmt(IsPostCondition IsUntil VbsIdentExpr(Name=a) [])])")]
  [TestCase("Do While a\nLoop Until b", "t.vbs(1,1): error PLY2600: VBScript syntax error: Do...Loop cannot specify both a pre-condition and a post-condition")]
  [TestCase("Do\nx = 1", "t.vbs(2,6): error PLY2600: VBScript syntax error: expected 'Loop', found ''")]
  [TestCase("While a\nx = 1\nWend", "VbsProgram([VbsDoLoopStmt(VbsIdentExpr(Name=a) [VbsAssignStmt(VbsIdentExpr(Name=x) VbsIntLit)])])")]
  [TestCase("While a\nx = 1", "t.vbs(2,6): error PLY2600: VBScript syntax error: expected 'Wend', found ''")]
  [TestCase("Exit For", "VbsProgram([VbsExitStmt(For)])")]
  [TestCase("Exit Do", "VbsProgram([VbsExitStmt(Do)])")]
  [TestCase("Exit Function", "VbsProgram([VbsExitStmt(Function)])")]
  [TestCase("Exit Sub", "VbsProgram([VbsExitStmt(Sub)])")]
  [TestCase("Exit Property", "VbsProgram([VbsExitStmt(Property)])")]
  [TestCase("Exit", "t.vbs(1,5): error PLY2600: VBScript syntax error: expected For, Do, Function, Sub, or Property after Exit, found ''")]
  [TestCase("Exit x", "t.vbs(1,6): error PLY2600: VBScript syntax error: expected For, Do, Function, Sub, or Property after Exit, found 'x' | t.vbs(1,6): error PLY2600: VBScript syntax error: expected end of statement, found 'x'")]
  [TestCase("On Error Resume Next", "VbsProgram([VbsOnErrorStmt(ResumeNext)])")]
  [TestCase("On Error Resume", "t.vbs(1,16): error PLY2600: VBScript syntax error: expected 'Next', found ''")]
  [TestCase("On Error GoTo 0", "VbsProgram([VbsOnErrorStmt])")]
  [TestCase("On Error GoTo L1", "VbsProgram([VbsUnsupportedStmt(Construct=On Error GoTo label)])")]
  [TestCase("On Error GoTo 1", "VbsProgram([VbsUnsupportedStmt(Construct=On Error GoTo label)])")]
  [TestCase("On Error x", "t.vbs(1,10): error PLY2600: VBScript syntax error: expected 'Resume Next' or 'GoTo 0' after 'On Error' | t.vbs(1,10): error PLY2600: VBScript syntax error: expected end of statement, found 'x'")]
  [TestCase("On x", "t.vbs(1,4): error PLY2600: VBScript syntax error: expected 'Error', found 'x' | t.vbs(1,4): error PLY2600: VBScript syntax error: expected 'Resume Next' or 'GoTo 0' after 'On Error' | t.vbs(1,4): error PLY2600: VBScript syntax error: expected end of statement, found 'x'")]
  [TestCase("With o\n.x = 1\nEnd With", "VbsProgram([VbsWithStmt(VbsIdentExpr(Name=o) [VbsAssignStmt(VbsMemberExpr(VbsWithExpr) VbsIntLit)])])")]
  [TestCase("With o : .x .y : End With", "VbsProgram([VbsWithStmt(VbsIdentExpr(Name=o) [VbsCallStmt(VbsMemberExpr(VbsWithExpr) [VbsMemberExpr(VbsWithExpr)])])])")]
  [TestCase("With o\n.x = 1", "t.vbs(2,7): error PLY2600: VBScript syntax error: expected 'End', found '' | t.vbs(2,7): error PLY2600: VBScript syntax error: expected 'With', found ''")]
  [TestCase("Erase a", "VbsProgram([VbsEraseStmt(Name=a)])")]
  [TestCase("Erase a, b", "VbsProgram([VbsUnsupportedStmt(Construct=Erase of more than one array)])")]
  [TestCase("Execute \"x = 1\"", "VbsProgram([VbsUnsupportedStmt(Construct=Execute)])")]
  [TestCase("ExecuteGlobal s", "VbsProgram([VbsUnsupportedStmt(Construct=ExecuteGlobal)])")]
  [TestCase("Eval s", "VbsProgram([VbsUnsupportedStmt(Construct=Eval)])")]
  [TestCase("x = Eval(s)", "t.vbs(1,5): error PLY2600: VBScript syntax error: unexpected token 'Eval' in expression")]
  [TestCase("x = True Or False And Not Empty Xor Null", "VbsProgram([VbsAssignStmt(VbsIdentExpr(Name=x) VbsBinaryExpr(Xor VbsBinaryExpr(Or VbsBoolLit(Value) VbsBinaryExpr(And VbsBoolLit VbsUnaryExpr(Not VbsEmptyLit))) VbsNullLit))])")]
  [TestCase("x = 1 + 2 * 3 / 4 \\ 5 Mod 6 - 7 & \"s\" ^ 2", "VbsProgram([VbsAssignStmt(VbsIdentExpr(Name=x) VbsBinaryExpr(Concat VbsBinaryExpr(Subtract VbsBinaryExpr(Add VbsIntLit VbsBinaryExpr(Mod VbsBinaryExpr(IntDivide VbsBinaryExpr(Divide VbsBinaryExpr(Multiply VbsIntLit VbsIntLit) VbsIntLit) VbsIntLit) VbsIntLit)) VbsIntLit) VbsBinaryExpr(Power VbsStringLit VbsIntLit)))])")]
  [TestCase("x = a = b Or a <> b Or a < b Or a <= b Or a > b Or a >= b Or a Is Nothing", "VbsProgram([VbsAssignStmt(VbsIdentExpr(Name=x) VbsBinaryExpr(Or VbsBinaryExpr(Or VbsBinaryExpr(Or VbsBinaryExpr(Or VbsBinaryExpr(Or VbsBinaryExpr(Or VbsBinaryExpr(Equal VbsIdentExpr(Name=a) VbsIdentExpr(Name=b)) VbsBinaryExpr(NotEqual VbsIdentExpr(Name=a) VbsIdentExpr(Name=b))) VbsBinaryExpr(Less VbsIdentExpr(Name=a) VbsIdentExpr(Name=b))) VbsBinaryExpr(LessEqual VbsIdentExpr(Name=a) VbsIdentExpr(Name=b))) VbsBinaryExpr(Greater VbsIdentExpr(Name=a) VbsIdentExpr(Name=b))) VbsBinaryExpr(GreaterEqual VbsIdentExpr(Name=a) VbsIdentExpr(Name=b))) VbsBinaryExpr(Is VbsIdentExpr(Name=a) VbsNothingLit)))])")]
  [TestCase("x = -2 ^ 2", "VbsProgram([VbsAssignStmt(VbsIdentExpr(Name=x) VbsBinaryExpr(Power VbsUnaryExpr(Negate VbsIntLit) VbsIntLit))])")]
  [TestCase("x = 2 ^ -2", "VbsProgram([VbsAssignStmt(VbsIdentExpr(Name=x) VbsBinaryExpr(Power VbsIntLit VbsUnaryExpr(Negate VbsIntLit)))])")]
  [TestCase("x = +1", "VbsProgram([VbsAssignStmt(VbsIdentExpr(Name=x) VbsUnaryExpr(Plus VbsIntLit))])")]
  [TestCase("x = - - 1", "VbsProgram([VbsAssignStmt(VbsIdentExpr(Name=x) VbsUnaryExpr(Negate VbsUnaryExpr(Negate VbsIntLit)))])")]
  [TestCase("x = Not Not a", "VbsProgram([VbsAssignStmt(VbsIdentExpr(Name=x) VbsUnaryExpr(Not VbsUnaryExpr(Not VbsIdentExpr(Name=a))))])")]
  [TestCase("x = Me.x", "VbsProgram([VbsAssignStmt(VbsIdentExpr(Name=x) VbsMemberExpr(VbsMeExpr))])")]
  [TestCase("x = New K", "VbsProgram([VbsAssignStmt(VbsIdentExpr(Name=x) VbsNewExpr)])")]
  [TestCase("x = &HFF + 1.5 + \"s\" + 3000000000", "VbsProgram([VbsAssignStmt(VbsIdentExpr(Name=x) VbsBinaryExpr(Add VbsBinaryExpr(Add VbsBinaryExpr(Add VbsIntLit VbsFloatLit) VbsStringLit) VbsIntLit))])")]
  [TestCase("x = )", "t.vbs(1,5): error PLY2600: VBScript syntax error: unexpected token ')' in expression")]
  [TestCase("x = 1 +", "t.vbs(1,8): error PLY2600: VBScript syntax error: unexpected token '' in expression")]
  [TestCase("x = (1", "t.vbs(1,7): error PLY2600: VBScript syntax error: expected ')', found ''")]
  [TestCase("x = End", "t.vbs(1,5): error PLY2600: VBScript syntax error: unexpected token 'End' in expression")]
  [TestCase("x = F(1,", "t.vbs(1,9): error PLY2600: VBScript syntax error: unexpected token '' in expression | t.vbs(1,9): error PLY2600: VBScript syntax error: expected ')', found ''")]
  [TestCase("x = F(,)", "t.vbs(1,8): error PLY2600: VBScript syntax error: unexpected token ')' in expression | t.vbs(1,9): error PLY2600: VBScript syntax error: expected ')', found ''")]
  [TestCase("Dim x : x = 1 _\n + 2", "VbsProgram([VbsDimDecl([VbsDimVar(Name=x [])] IsPublic) VbsAssignStmt(VbsIdentExpr(Name=x) VbsBinaryExpr(Add VbsIntLit VbsIntLit))])")]
  [TestCase("x = 1 _ 2", "lex: t.vbs(1,7): error PLY2600: VBScript syntax error: expected newline after line continuation '_'")]
  [TestCase("x = \"open", "lex: t.vbs(1,5): error PLY2600: VBScript syntax error: unterminated string literal")]
  [TestCase("x = &H", "lex: t.vbs(1,5): error PLY2600: VBScript syntax error: invalid hexadecimal literal '&H'")]
  [TestCase("x = 1e+", "lex: t.vbs(1,5): error PLY2600: VBScript syntax error: malformed exponent in numeric literal '1e+'")]
  [TestCase("x = ~", "lex: t.vbs(1,5): error PLY2600: VBScript syntax error: unexpected character '~'")]
  [TestCase("Rem a comment\nx = 1 : Rem another", "VbsProgram([VbsAssignStmt(VbsIdentExpr(Name=x) VbsIntLit)])")]
  [TestCase("As Long", "VbsProgram([VbsCallStmt(VbsIdentExpr(Name=As) [VbsIdentExpr(Name=Long)])])")]
  [TestCase("Dim x As Long", "t.vbs(1,7): error PLY2600: VBScript syntax error: expected end of statement, found 'As'")]
  [TestCase("Property Get P()\n", "t.vbs(2,1): error PLY2600: VBScript syntax error: expected 'End', found '' | t.vbs(2,1): error PLY2600: VBScript syntax error: expected Property, found ''")]
  [TestCase("Property Let P(v)\nEnd Sub", "t.vbs(2,1): error PLY2600: VBScript syntax error: unexpected token 'End' in expression | t.vbs(2,5): error PLY2600: VBScript syntax error: unexpected token 'Sub' in expression | t.vbs(2,8): error PLY2600: VBScript syntax error: expected 'End', found '' | t.vbs(2,8): error PLY2600: VBScript syntax error: expected Property, found ''")]
  [TestCase("If a Then x = 1 Else", "VbsProgram([VbsIfStmt(VbsIdentExpr(Name=a) [VbsAssignStmt(VbsIdentExpr(Name=x) VbsIntLit)] [] [])])")]
  [TestCase("If a Then x = 1 Else :", "VbsProgram([VbsIfStmt(VbsIdentExpr(Name=a) [VbsAssignStmt(VbsIdentExpr(Name=x) VbsIntLit)] [] [])])")]
  [TestCase("Function F()\n'@param a: i32\nF = 1\nEnd Function", "VbsProgram([VbsProcedureDecl(Function Name=F [] [VbsAssignStmt(VbsIdentExpr(Name=F) VbsIntLit)] IsPublic [@param a: i32])])")]
  [TestCase("Class C\nPublic Sub S()\nEnd Sub\nEnd Class", "VbsProgram([VbsClassDecl(Name=C [] [VbsProcedureDecl(Sub Name=S [] [] IsPublic [])])])")]
  [TestCase("x = 1 : : y = 2", "VbsProgram([VbsAssignStmt(VbsIdentExpr(Name=x) VbsIntLit) VbsAssignStmt(VbsIdentExpr(Name=y) VbsIntLit)])")]
  [TestCase("x = 1 Else", "t.vbs(1,7): error PLY2600: VBScript syntax error: unexpected token 'Else' in expression")]
  [TestCase("Select Case x : Case 1\ny = 1\nEnd Select", "VbsProgram([VbsSelectStmt(VbsIdentExpr(Name=x) [VbsCaseClause([VbsIntLit] [VbsAssignStmt(VbsIdentExpr(Name=y) VbsIntLit)])])])")]
  public void Form_ReadsAsTheHandParserDid(string source, string outcome) => Assert.That(Outcome(source), Is.EqualTo(outcome));

}
