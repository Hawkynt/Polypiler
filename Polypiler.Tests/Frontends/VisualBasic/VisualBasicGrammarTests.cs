using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Frontends.VisualBasic;
using Polypiler.Core.Frontends.VisualBasic.Parsing;
using Polypiler.Prototype.Testing;
using static Polypiler.Tests.Frontends.VisualBasic.VisualBasicFrontendTests;

namespace Polypiler.Tests.Frontends.VisualBasic;

/// <summary>
/// The classic Visual Basic parser generated from <c>vba.pgram</c> (#1612): every fixture parses to the
/// tree the hand-written parser it replaced gave, recorded in <c>golden/trees/*.tree.golden</c>; every form of
/// the grammar, and every error of a missing item, gives the tree or the message the hand-written parser
/// gave - the cases below were run on both side by side, which agreed on each; and the dialects refuse
/// what they lack.
/// </summary>
[TestFixture]
public sealed class VisualBasicGrammarTests {

  private static readonly string Fixtures = Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "visualbasic", "classic");

  private static IEnumerable<string> FixtureNames() => Directory.GetFiles(Fixtures, "*.bas").Select(Path.GetFileName).Order(StringComparer.Ordinal)!;

  /// <summary>The tree of a module on one line, or the error that refuses it: <c>line: message</c>, or <c>unsupported line: construct</c>.</summary>
  private static string Outcome(string source, string dialect = VbaParser.DefaultDialect) {
    try {
      return VbaTreeText.Shape(VbaParser.Parse(source, dialect));
    } catch (VbaSyntaxException exception) {
      return $"{exception.Line}: {exception.Message}";
    } catch (VbaUnsupportedException exception) {
      return $"unsupported {exception.Line}: {exception.Construct}";
    }
  }

  /// <summary>Scenario: every fixture parses to the same tree - the hand-written parser's, with every node, property and line.</summary>
  [TestCaseSource(nameof(FixtureNames))]
  public void EveryFixture_ParsesToTheHandParsersTree(string name) {
    var tree = VbaTreeText.Of(VbaParser.Parse(File.ReadAllText(Path.Combine(Fixtures, name))));
    var recorded = File.ReadAllText(Path.Combine(Fixtures, "golden", "trees", name + ".tree.golden")).ReplaceLineEndings("\n");
    Assert.That(tree, Is.EqualTo(recorded));
  }

  /// <summary>Test design 2: every dialect reads a module without <c>LongLong</c> to the same tree.</summary>
  [TestCaseSource(nameof(FixtureNames))]
  public void EveryDialect_ReadsAFixtureWithoutLongLong_AsVba7On64Bit(string name) {
    var text = File.ReadAllText(Path.Combine(Fixtures, name));
    if (text.Contains("LongLong", StringComparison.OrdinalIgnoreCase) || text.Contains('^', StringComparison.Ordinal))
      Assert.Ignore("the fixture uses LongLong or ^");

    var expected = Outcome(text);
    foreach (var dialect in new[] { "vb6", "vba6", "vba7" })
      Assert.That(Outcome(text, dialect), Is.EqualTo(expected), dialect);
  }

  /// <summary>Test design 2: <c>LongLong</c> is a type of VBA 7 on a 64-bit host only, and refused by name elsewhere.</summary>
  [TestCase(VisualBasicDialect.Vb6, "PLY2646", "'LongLong' is not supported")]
  [TestCase(VisualBasicDialect.Vba6, "PLY2646", "'LongLong' is not supported")]
  [TestCase(VisualBasicDialect.Vba7, "PLY2646", "'LongLong' is not supported")]
  [TestCase(VisualBasicDialect.Vba7On64Bit, null, null)]
  public void LongLong_IsATypeOfVba7On64BitOnly(VisualBasicDialect dialect, string? code, string? text) {
    var result = VisualBasicFrontend.Import("P.bas", "Public Function F(ByVal a As longlong) As Long\n    F = 1\nEnd Function\n", new VisualBasicImportOptions { Dialect = dialect });
    if (code is null)
      Assert.That(result.Diagnostics, Is.Empty);
    else
      Assert.That(string.Join("\n", result.Diagnostics), Does.Contain(code).And.Contain(text!).And.Contain("P.bas(1,1)"));
  }

  /// <summary>The type character <c>^</c> of <c>LongLong</c> is VBA 7 on a 64-bit host's alone: elsewhere <c>x^2</c> is a power.</summary>
  [Test]
  public void TheCaret_IsATypeCharacterOnVba7On64BitOnly() {
    const string Source = "Public Function F(ByVal x As Long) As Double\n    F = x^2 + 3^2\nEnd Function\n";
    Assert.That(string.Join("\n", VisualBasicFrontend.Import("P.bas", Source).Diagnostics), Does.Contain("PLY2645").And.Contain("unexpected '2'"));
    foreach (var dialect in new[] { VisualBasicDialect.Vb6, VisualBasicDialect.Vba6, VisualBasicDialect.Vba7 }) {
      var result = VisualBasicFrontend.Import("P.bas", Source, new VisualBasicImportOptions { Dialect = dialect });
      Assert.That(result.Diagnostics, Is.Empty, dialect.ToString());
      Assert.That(Run(result.Module!, "F", 4), Is.EqualTo("25"), dialect.ToString());
    }

    Assert.That(Outcome("Function F()\n    F = &HF^ + 1^\nEnd Function", "vb6"), Is.EqualTo("2: expected an expression but found '+'"));
    Assert.That(Outcome("Function F()\n    F = &HF^ + 1^\nEnd Function"), Does.StartWith("Module("));
  }

  /// <summary>Scenario: PtrSafe is refused on vba6 with the same diagnostic as today - a <c>Declare</c> is outside the subset on every dialect.</summary>
  [TestCase(VisualBasicDialect.Vba6)]
  [TestCase(VisualBasicDialect.Vba7)]
  [TestCase(VisualBasicDialect.Vba7On64Bit)]
  public void PtrSafe_IsRefusedAsTheDeclareItIsPartOf(VisualBasicDialect dialect) {
    var result = VisualBasicFrontend.Import("P.bas", "Declare PtrSafe Function F Lib \"k\" () As Long\n", new VisualBasicImportOptions { Dialect = dialect });
    Assert.That(result.Diagnostics.Select(diagnostic => diagnostic.ToString()), Is.EqualTo(new[] { "P.bas(1,1): error PLY2646: 'Declare' is not supported by the classic Visual Basic profile" }));
  }

  /// <summary>Test design 4: a line continued at the end of the module, and the empty module.</summary>
  [TestCase("", "")]
  [TestCase("Option Explicit _", "")]
  [TestCase("Public Sub S() _", "P.bas(1,1): error PLY2645: the classic Visual Basic parser reports: the block has no closing End Sub")]
  [TestCase("Public Function F() As Double\n    F = 1e+\nEnd Function", "P.bas(2,1): error PLY2645: the classic Visual Basic parser reports: unexpected 'e'")]
  public void TheEndOfTheModule_IsABoundary(string source, string diagnostics)
    => Assert.That(string.Join("\n", VisualBasicFrontend.Import("P.bas", source).Diagnostics), Is.EqualTo(diagnostics));

  /// <summary>A module nested past the parser's limit is refused with a syntax error on the frontend's stack, not a crash; one just inside parses on that stack.</summary>
  [Test]
  public void DeepNesting_IsParsedOrRefused() {
    static string Nested(int depth) => "Public Function F() As Long\n    F = " + new string('(', depth) + "1" + new string(')', depth) + "\nEnd Function\n";
    string? inside = null;
    var thread = new System.Threading.Thread(() => inside = Outcome(Nested(11000)), 64 * 1024 * 1024);
    thread.Start();
    thread.Join();
    Assert.That(inside, Does.StartWith("Module("));
    Assert.That(string.Join("\n", VisualBasicFrontend.Import("P.bas", Nested(13000)).Diagnostics),
      Is.EqualTo("P.bas(2,1): error PLY2645: the classic Visual Basic parser reports: the module nests deeper than 200000 levels"));
  }

  /// <summary>A token knows where it starts and ends: line, column and offset of the text with its line ends made LF.</summary>
  [Test]
  public void Tokens_KnowTheirExtent() {
    var tokens = VbaLexer.Tokenize("Dim x\r\n  y = 1", true);
    Assert.That((tokens[1].Start, tokens[1].End), Is.EqualTo((new Polypiler.Core.Syntax.SourcePosition(1, 5, 4), new Polypiler.Core.Syntax.SourcePosition(1, 6, 5))));
    Assert.That((tokens[3].Text, tokens[3].Start), Is.EqualTo(("y", new Polypiler.Core.Syntax.SourcePosition(2, 3, 8))));
    Assert.That((tokens[^1].Kind, tokens[^1].Describe()), Is.EqualTo((VbaTokenKind.Eof, "the end of the line")));
  }

  /// <summary>The forms of module bodies and declarations, and the error of each missing item.</summary>
  [TestCase("", "Module([])")]
  [TestCase("_", "Module([])")]
  [TestCase(" _", "Module([])")]
  [TestCase("\n\n", "Module([])")]
  [TestCase("Option Explicit", "Module([Option(Text=Explicit)])")]
  [TestCase("Option Compare Text: Option Base 1", "Module([Option(Text=Compare Text) Option(Text=Base 1)])")]
  [TestCase("Option Explicit x", "Module([Option(Text=Explicit x)])")]
  [TestCase("Attribute VB_Name = \"Mod1\"\nPublic x As Long", "Module(Name=Mod1 [VariableDeclaration(IsPublic [Variable(Name=x TypeRef(Name=Long) [])])])")]
  [TestCase("Attribute = 1", "1: expected a name but found '='")]
  [TestCase("Attribute VB_Name 1", "1: expected '=' but found '1'")]
  [TestCase("Attribute VB_Name = \"M\" x", "1: unexpected 'x'")]
  [TestCase("Attribute VB_Name = 5\nAttribute VB_Other = \"A\"\nDim x", "Module([VariableDeclaration([Variable(Name=x [])])])")]
  [TestCase("x = 1", "1: 'x' cannot start a declaration of a standard module")]
  [TestCase("Public 5", "1: expected a name but found '5'")]
  [TestCase("Dim Type", "1: expected a name but found 'Type'")]
  [TestCase("Public Dim x", "1: expected a name but found 'Dim'")]
  [TestCase("Dim x, y As Long, z%", "Module([VariableDeclaration([Variable(Name=x []) Variable(Name=y TypeRef(Name=Long) []) Variable(Name=z TypeRef(Name=Integer) [])])])")]
  [TestCase("Private WithEvents w As Foo", "Module([VariableDeclaration([Variable(Name=w TypeRef(Name=Foo) [])])])")]
  [TestCase("Global g As Long", "Module([VariableDeclaration(IsPublic [Variable(Name=g TypeRef(Name=Long) [])])])")]
  [TestCase("Dim a(), b(5), c(1 To 3, 2) As Integer", "Module([VariableDeclaration([Variable(Name=a IsDynamicArray []) Variable(Name=b [Bound(Integer(Suffix=))]) Variable(Name=c TypeRef(Name=Integer) [Bound(Integer(Suffix=) Integer(Suffix=)) Bound(Integer(Suffix=))])])])")]
  [TestCase("Dim a(1 To", "1: expected an expression but found 'the end of the line'")]
  [TestCase("Dim a(1, 2", "1: expected ')' but found 'the end of the line'")]
  [TestCase("Dim x As", "1: expected a type")]
  [TestCase("Dim x As New", "1: expected a name but found 'the end of the line'")]
  [TestCase("Dim x As New Collection", "Module([VariableDeclaration([Variable(Name=x TypeRef(Name=New Collection) [])])])")]
  [TestCase("Dim x As Scripting.Dictionary", "Module([VariableDeclaration([Variable(Name=x TypeRef(Name=Scripting.Dictionary) [])])])")]
  [TestCase("Dim x As Scripting.", "1: expected a name but found 'the end of the line'")]
  [TestCase("Dim s As String * 10", "Module([VariableDeclaration([Variable(Name=s TypeRef(Name=String * n) [])])])")]
  [TestCase("Dim s As String *", "1: expected an expression but found 'the end of the line'")]
  [TestCase("Dim x As LongLong", "Module([VariableDeclaration([Variable(Name=x TypeRef(Name=LongLong) [])])])")]
  [TestCase("Dim x As Long y", "1: unexpected 'y'")]
  [TestCase("Dim x _", "Module([VariableDeclaration([Variable(Name=x [])])])")]
  [TestCase("Public Type T\n    X As Long\n    Y(3) As Double\nEnd Type", "Module([TypeDeclaration(IsPublic Name=T [Variable(Name=X TypeRef(Name=Long) []) Variable(Name=Y TypeRef(Name=Double) [Bound(Integer(Suffix=))])])])")]
  [TestCase("Type T\n X As Long\nEnd Sub", "3: expected 'Type' but found 'Sub'")]
  [TestCase("Type T\n X As Long", "1: Type has no End Type")]
  [TestCase("Type T\n X As Long _", "1: Type has no End Type")]
  [TestCase("Type 5", "1: expected a name but found '5'")]
  [TestCase("Type T x", "1: unexpected 'x'")]
  [TestCase("Type T\n 5\nEnd Type", "2: expected a name but found '5'")]
  [TestCase("Type T\nEnd Type x", "2: unexpected 'x'")]
  [TestCase("Private Type T\n\n X As Long: Y As Long\nEnd Type", "Module([TypeDeclaration(Name=T [Variable(Name=X TypeRef(Name=Long) []) Variable(Name=Y TypeRef(Name=Long) [])])])")]
  [TestCase("Private Enum E\n A\n B = 2\nEnd Enum", "Module([EnumDeclaration(Name=E [EnumMember(Name=A) EnumMember(Name=B Integer(Suffix=))])])")]
  [TestCase("Enum E\n A = \nEnd Enum", "2: expected an expression but found 'the end of the line'")]
  [TestCase("Enum E\n A", "1: Enum has no End Enum")]
  [TestCase("Enum E\nEnd Sub", "2: expected 'Enum' but found 'Sub'")]
  [TestCase("Enum E\n A B\nEnd Enum", "2: unexpected 'B'")]
  [TestCase("Enum 5", "1: expected a name but found '5'")]
  [TestCase("Global Enum E\n A\nEnd Enum", "Module([EnumDeclaration(IsPublic Name=E [EnumMember(Name=A)])])")]
  [TestCase("Public Const C As Long = 1", "Module([ConstDeclaration(IsPublic Name=C TypeRef(Name=Long) Integer(Suffix=))])")]
  [TestCase("Private Const C = 1", "Module([ConstDeclaration(Name=C Integer(Suffix=))])")]
  [TestCase("Const C = 1, D = 2", "1: unexpected ','")]
  [TestCase("Const C As = 1", "1: expected a type")]
  [TestCase("Const C 1", "1: expected '=' but found '1'")]
  [TestCase("Const = 1", "1: expected a name but found '='")]
  [TestCase("Friend Sub S()\n x = 1\nEnd Sub\nDim y", "Module([UnsupportedDeclaration(Construct=Friend) VariableDeclaration([Variable(Name=y [])])])")]
  [TestCase("friend Sub S()\n x = 1\nEnd Sub", "2: 'x' cannot start a declaration of a standard module")]
  [TestCase("Public Property Get P()\n P = 1\nEnd Property", "Module([UnsupportedDeclaration(Construct=Property)])")]
  [TestCase("Property Let P(v)\n x: y\n\nEnd Property", "Module([UnsupportedDeclaration(Construct=Property)])")]
  [TestCase("Property Get P()\n x = 1", "Module([UnsupportedDeclaration(Construct=Property)])")]
  [TestCase("Dim Property Get P()\nEnd Property", "Module([UnsupportedDeclaration(Construct=Property)])")]
  [TestCase("Declare PtrSafe Function F Lib \"k\" () As Long", "Module([UnsupportedDeclaration(Construct=Declare)])")]
  [TestCase("Private Declare Function F Lib \"k\" () As Long", "Module([UnsupportedDeclaration(Construct=Declare)])")]
  [TestCase("Public Event Changed()", "Module([UnsupportedDeclaration(Construct=Event)])")]
  [TestCase("Implements IFoo", "Module([UnsupportedDeclaration(Construct=Implements)])")]
  [TestCase("Static Function F()\n F = 1\nEnd Function", "Module([UnsupportedDeclaration(Construct=Static procedure)])")]
  [TestCase("Public Static Sub S()\n", "Module([UnsupportedDeclaration(Construct=Static procedure)])")]
  [TestCase("Public Sub S()\n\nEnd Sub", "Module([Procedure(IsPublic Name=S [] [])])")]
  [TestCase("Private Function F%(ByVal a As Long, Optional ByRef b = 1, c() As String, d$) As Long()\nEnd Function", "Module([Procedure(IsFunction Name=F [Parameter(ByVal Name=a TypeRef(Name=Long)) Parameter(Optional Name=b Integer(Suffix=)) Parameter(Name=c TypeRef(Name=String)) Parameter(Name=d TypeRef(Name=String))] TypeRef(Name=Long) ReturnsArray [])])")]
  [TestCase("Function F() As String\nEnd Function", "Module([Procedure(IsPublic IsFunction Name=F [] TypeRef(Name=String) [])])")]
  [TestCase("Function F$()\nEnd Function", "Module([Procedure(IsPublic IsFunction Name=F [] TypeRef(Name=String) [])])")]
  [TestCase("Function F(ParamArray a())\nEnd Function", "unsupported 1: ParamArray")]
  [TestCase("Function F(Optional ParamArray a())\nEnd Function", "unsupported 1: ParamArray")]
  [TestCase("Function F(a As)\nEnd Function", "1: expected a type")]
  [TestCase("Function F(a b)\nEnd Function", "1: expected ')' but found 'b'")]
  [TestCase("Function F(ByVal ByRef a)\nEnd Function", "1: expected a name but found 'ByRef'")]
  [TestCase("Function F(a(1))\nEnd Function", "1: expected ')' but found '1'")]
  [TestCase("Function F(a = )\nEnd Function", "1: expected an expression but found ')'")]
  [TestCase("Function F( \nEnd Function", "1: expected a name but found 'the end of the line'")]
  [TestCase("Function 5()\nEnd Function", "1: expected a name but found '5'")]
  [TestCase("Function F() As\nEnd Function", "1: expected a type")]
  [TestCase("Function F() As Long(\nEnd Function", "1: expected ')' but found 'the end of the line'")]
  [TestCase("Function F() As Long x\nEnd Function", "1: unexpected 'x'")]
  [TestCase("Sub S() As Long\nEnd Sub", "1: unexpected 'As'")]
  [TestCase("Sub S()\n x = 1", "2: the block has no closing End Sub")]
  [TestCase("Function F()\n", "2: the block has no closing End Function")]
  [TestCase("Sub F() _", "1: the block has no closing End Sub")]
  [TestCase("Sub S\nEnd Sub", "Module([Procedure(IsPublic Name=S [] [])])")]
  [TestCase("Sub S(\nEnd Sub", "1: expected a name but found 'the end of the line'")]
  [TestCase("Sub S(a, b,)\nEnd Sub", "1: expected a name but found ')'")]
  [TestCase("Public Function F() As Long\n F = 1\nEnd Function\nPrivate Sub G()\nEnd Sub", "Module([Procedure(IsPublic IsFunction Name=F [] TypeRef(Name=Long) [Assign(Name(Name=F Suffix=) Integer(Suffix=))]) Procedure(Name=G [] [])])")]
  [TestCase("Function F()\nEnd Function x", "2: 'x' cannot start a declaration of a standard module")]
  [TestCase("Sub S()\nFor i = 1 To 2", "2: the block has no closing Next")]
  [TestCase("Sub S()\nFor i = 1 To 2\nEnd Next", "2: the block has no closing End Sub")]
  [TestCase("Sub S()\nDo", "2: the block has no closing Loop")]
  [TestCase("Sub S()\nDo\nEnd Loop", "2: the block has no closing End Sub")]
  [TestCase("Sub S()\nWhile a", "2: the block has no closing Wend")]
  [TestCase("Sub S()\nWhile a\nEnd Wend", "2: the block has no closing End Sub")]
  [TestCase("Sub S()\nWith o", "2: the block has no closing End With")]
  [TestCase("Sub S()\nIf a Then", "2: the block has no closing End If")]
  [TestCase("Sub S()\nIf a Then\nElseIf b Then", "3: the block has no closing End If")]
  [TestCase("Sub S()\nIf a Then\nElse", "3: the block has no closing End If")]
  [TestCase("Sub S()\nSelect Case a\nCase 1", "3: the block has no closing End Select")]
  [TestCase("Sub S()\nSelect Case a\nCase Else", "3: the block has no closing End Select")]
  [TestCase("Property Get P()\n End If\nEnd Property", "Module([UnsupportedDeclaration(Construct=Property)])")]
  [TestCase("Dim a^, b@, c!, d#, e&, f$", "Module([VariableDeclaration([Variable(Name=a TypeRef(Name=LongLong) []) Variable(Name=b TypeRef(Name=Currency) []) Variable(Name=c TypeRef(Name=Single) []) Variable(Name=d TypeRef(Name=Double) []) Variable(Name=e TypeRef(Name=Long) []) Variable(Name=f TypeRef(Name=String) [])])])")]
  public void ModuleForm_ReadsAsTheHandParserDid(string source, string outcome) => Assert.That(Outcome(source), Is.EqualTo(outcome));

  /// <summary>The forms of statements and expressions in a procedure, and the error of each missing item.</summary>
  [TestCase("L1:\n GoTo L1", "Module([Procedure(IsPublic Name=S [] [Label(Name=L1) GoTo(Label=L1)])])")]
  [TestCase("L1: x = 1", "Module([Procedure(IsPublic Name=S [] [Label(Name=L1) Assign(Name(Name=x Suffix=) Integer(Suffix=))])])")]
  [TestCase("10 x = 1", "Module([Procedure(IsPublic Name=S [] [Label(Name=10) Assign(Name(Name=x Suffix=) Integer(Suffix=))])])")]
  [TestCase("10\n x = 1", "Module([Procedure(IsPublic Name=S [] [Label(Name=10) Assign(Name(Name=x Suffix=) Integer(Suffix=))])])")]
  [TestCase("&H10 x = 1", "Module([Procedure(IsPublic Name=S [] [CallStatement(Integer(Suffix= Radix) [Binary(Name(Name=x Suffix=) Operator== Integer(Suffix=))])])])")]
  [TestCase("x = 1 2", "2: unexpected '2'")]
  [TestCase("x = 1: y = 2", "Module([Procedure(IsPublic Name=S [] [Assign(Name(Name=x Suffix=) Integer(Suffix=)) Assign(Name(Name=y Suffix=) Integer(Suffix=))])])")]
  [TestCase("x = 1 :", "Module([Procedure(IsPublic Name=S [] [Assign(Name(Name=x Suffix=) Integer(Suffix=))])])")]
  [TestCase("Dim a, b", "Module([Procedure(IsPublic Name=S [] [Dim([Variable(Name=a []) Variable(Name=b [])])])])")]
  [TestCase("Private a", "Module([Procedure(IsPublic Name=S [] [Dim([Variable(Name=a [])])])])")]
  [TestCase("Public b As Long", "Module([Procedure(IsPublic Name=S [] [Dim([Variable(Name=b TypeRef(Name=Long) [])])])])")]
  [TestCase("Dim 5", "2: expected a name but found '5'")]
  [TestCase("Static n As Long", "Module([Procedure(IsPublic Name=S [] [Unsupported(Construct=Static)])])")]
  [TestCase("Const K As Long = 2", "Module([Procedure(IsPublic Name=S [] [LocalConst(Name=K TypeRef(Name=Long) Integer(Suffix=))])])")]
  [TestCase("Const K", "2: expected '=' but found 'the end of the line'")]
  [TestCase("If a Then\n x = 1\nElseIf b Then\n x = 2\nElseIf c Then x = 3\nElse\n x = 4\nEnd If", "Module([Procedure(IsPublic Name=S [] [If([IfBranch(Name(Name=a Suffix=) [Assign(Name(Name=x Suffix=) Integer(Suffix=))]) IfBranch(Name(Name=b Suffix=) [Assign(Name(Name=x Suffix=) Integer(Suffix=))]) IfBranch(Name(Name=c Suffix=) [Assign(Name(Name=x Suffix=) Integer(Suffix=))])] [Assign(Name(Name=x Suffix=) Integer(Suffix=))])])])")]
  [TestCase("If a Then\n x = 1", "4: expected an expression but found 'End'")]
  [TestCase("If a Then\nElseIf b Then\n", "5: expected an expression but found 'End'")]
  [TestCase("If a Then\nElse\n x = 1", "5: expected an expression but found 'End'")]
  [TestCase("If a Then\nElse\nElseIf b Then\nEnd If", "4: expected an expression but found 'ElseIf'")]
  [TestCase("If a Then\nElse\nElse\nEnd If", "4: expected an expression but found 'Else'")]
  [TestCase("If a Then\nEnd If x", "3: unexpected 'x'")]
  [TestCase("If a Then\nElseIf b\nEnd If", "3: expected 'Then' but found 'the end of the line'")]
  [TestCase("If a Then\nElseIf Then\nEnd If", "3: expected an expression but found 'Then'")]
  [TestCase("If a x = 1", "2: expected 'Then' but found 'x'")]
  [TestCase("If Then", "2: expected an expression but found 'Then'")]
  [TestCase("If a Then : x = 1\nEnd If", "Module([Procedure(IsPublic Name=S [] [If([IfBranch(Name(Name=a Suffix=) [Assign(Name(Name=x Suffix=) Integer(Suffix=))])])])])")]
  [TestCase("If a Then\n\nEnd If", "Module([Procedure(IsPublic Name=S [] [If([IfBranch(Name(Name=a Suffix=) [])])])])")]
  [TestCase("If a Then x = 1", "Module([Procedure(IsPublic Name=S [] [If([IfBranch(Name(Name=a Suffix=) [Assign(Name(Name=x Suffix=) Integer(Suffix=))])])])])")]
  [TestCase("If a Then x = 1 Else y = 2", "Module([Procedure(IsPublic Name=S [] [If([IfBranch(Name(Name=a Suffix=) [Assign(Name(Name=x Suffix=) Integer(Suffix=))])] [Assign(Name(Name=y Suffix=) Integer(Suffix=))])])])")]
  [TestCase("If a Then x = 1: y = 2 Else z = 3: w = 4", "Module([Procedure(IsPublic Name=S [] [If([IfBranch(Name(Name=a Suffix=) [Assign(Name(Name=x Suffix=) Integer(Suffix=)) Assign(Name(Name=y Suffix=) Integer(Suffix=))])] [Assign(Name(Name=z Suffix=) Integer(Suffix=)) Assign(Name(Name=w Suffix=) Integer(Suffix=))])])])")]
  [TestCase("If a Then x = 1: Else y = 2", "Module([Procedure(IsPublic Name=S [] [If([IfBranch(Name(Name=a Suffix=) [Assign(Name(Name=x Suffix=) Integer(Suffix=))])] [Assign(Name(Name=y Suffix=) Integer(Suffix=))])])])")]
  [TestCase("If a Then x = 1 :", "Module([Procedure(IsPublic Name=S [] [If([IfBranch(Name(Name=a Suffix=) [Assign(Name(Name=x Suffix=) Integer(Suffix=))])])])])")]
  [TestCase("If a Then x = 1: :", "2: expected an expression but found ':'")]
  [TestCase("If a Then 10", "Module([Procedure(IsPublic Name=S [] [If([IfBranch(Name(Name=a Suffix=) [GoTo(Label=10)])])])])")]
  [TestCase("If a Then 10 Else 20", "Module([Procedure(IsPublic Name=S [] [If([IfBranch(Name(Name=a Suffix=) [GoTo(Label=10)])] [CallStatement(Integer(Suffix=) [])])])])")]
  [TestCase("If a Then F Else G", "Module([Procedure(IsPublic Name=S [] [If([IfBranch(Name(Name=a Suffix=) [CallStatement(Name(Name=F Suffix=) [])])] [CallStatement(Name(Name=G Suffix=) [])])])])")]
  [TestCase("If a Then If b Then x = 1 Else y = 2", "Module([Procedure(IsPublic Name=S [] [If([IfBranch(Name(Name=a Suffix=) [If([IfBranch(Name(Name=b Suffix=) [Assign(Name(Name=x Suffix=) Integer(Suffix=))])] [Assign(Name(Name=y Suffix=) Integer(Suffix=))])])])])])")]
  [TestCase("If a Then x = 1 Else", "2: expected an expression but found 'the end of the line'")]
  [TestCase("If a Then GoTo 10 Else Resume", "Module([Procedure(IsPublic Name=S [] [If([IfBranch(Name(Name=a Suffix=) [GoTo(Label=10)])] [Resume(Target=)])])])")]
  [TestCase("If a Then Resume Else x = 1", "Module([Procedure(IsPublic Name=S [] [If([IfBranch(Name(Name=a Suffix=) [Resume(Target=)])] [Assign(Name(Name=x Suffix=) Integer(Suffix=))])])])")]
  [TestCase("If a Then Static Else x", "Module([Procedure(IsPublic Name=S [] [If([IfBranch(Name(Name=a Suffix=) [Unsupported(Construct=Static)])] [CallStatement(Name(Name=x Suffix=) [])])])])")]
  [TestCase("If a Then If b Then\n x = 1\nEnd If", "Module([Procedure(IsPublic Name=S [] [If([IfBranch(Name(Name=a Suffix=) [If([IfBranch(Name(Name=b Suffix=) [Assign(Name(Name=x Suffix=) Integer(Suffix=))])])])])])])")]
  [TestCase("If a Then x = 1 Else y = 2 z", "2: unexpected 'z'")]
  [TestCase("Select Case x\nCase 1, 2 To 3, Is > 4\n y = 1\nCase Else\n y = 2\nEnd Select", "Module([Procedure(IsPublic Name=S [] [Select(Name(Name=x Suffix=) [Case([CaseClause(Integer(Suffix=)) CaseClause(Integer(Suffix=) Integer(Suffix=)) CaseClause(Integer(Suffix=) Is=>)] [Assign(Name(Name=y Suffix=) Integer(Suffix=))])] [Assign(Name(Name=y Suffix=) Integer(Suffix=))])])])")]
  [TestCase("Select Case x\nEnd Select", "Module([Procedure(IsPublic Name=S [] [Select(Name(Name=x Suffix=) [])])])")]
  [TestCase("Select Case x\n\nEnd Select", "Module([Procedure(IsPublic Name=S [] [Select(Name(Name=x Suffix=) [])])])")]
  [TestCase("Select Case x\nLoop", "3: expected 'End' but found 'Loop'")]
  [TestCase("Select Case x\nEnd Sub", "3: expected 'Select' but found 'Sub'")]
  [TestCase("Select x", "2: expected 'Case' but found 'x'")]
  [TestCase("Select Case x y", "2: unexpected 'y'")]
  [TestCase("Select Case x\nCase 1\n y = 1", "5: expected an expression but found 'End'")]
  [TestCase("Select Case x\nCase 1\nCase 2\n y = 1", "6: expected an expression but found 'End'")]
  [TestCase("Select Case x\nCase Else\n y = 1", "5: expected an expression but found 'End'")]
  [TestCase("Select Case x\nCase Else\nCase 1\nEnd Select", "4: expected an expression but found 'Case'")]
  [TestCase("Select Case x\nCase Is\nEnd Select", "3: expected a comparison after Is")]
  [TestCase("Select Case x\nCase Is = 1, Is <> 2, Is < 3, Is <= 4, Is >= 5\nEnd Select", "Module([Procedure(IsPublic Name=S [] [Select(Name(Name=x Suffix=) [Case([CaseClause(Integer(Suffix=) Is==) CaseClause(Integer(Suffix=) Is=<>) CaseClause(Integer(Suffix=) Is=<) CaseClause(Integer(Suffix=) Is=<=) CaseClause(Integer(Suffix=) Is=>=)] [])])])])")]
  [TestCase("Select Case x\nCase 1 To\nEnd Select", "3: expected an expression but found 'the end of the line'")]
  [TestCase("Select Case x\nCase\nEnd Select", "3: expected an expression but found 'the end of the line'")]
  [TestCase("Select Case x\nCase 1 2\nEnd Select", "Module([Procedure(IsPublic Name=S [] [Select(Name(Name=x Suffix=) [Case([CaseClause(Integer(Suffix=))] [Label(Name=2)])])])])")]
  [TestCase("Select Case\nEnd Select", "2: expected an expression but found 'the end of the line'")]
  [TestCase("For i = 1 To 10 Step 2\n x = i\nNext i", "Module([Procedure(IsPublic Name=S [] [For(Variable=i Integer(Suffix=) Integer(Suffix=) Integer(Suffix=) [Assign(Name(Name=x Suffix=) Name(Name=i Suffix=))])])])")]
  [TestCase("For i = 1 To 10\nNext", "Module([Procedure(IsPublic Name=S [] [For(Variable=i Integer(Suffix=) Integer(Suffix=) [])])])")]
  [TestCase("For i = 1 To 10\nEnd Next", "Module([Procedure(IsPublic Name=S [] [For(Variable=i Integer(Suffix=) Integer(Suffix=) [])])])")]
  [TestCase("For i = 1 To 10\nNext j", "3: Next j closes the loop of i")]
  [TestCase("For i = 1 To 10\nNext I", "Module([Procedure(IsPublic Name=S [] [For(Variable=i Integer(Suffix=) Integer(Suffix=) [])])])")]
  [TestCase("For i = 1 To 10\nNext Else", "3: expected a name but found 'Else'")]
  [TestCase("For i = 1 To 10\n x = 1", "4: expected an expression but found 'End'")]
  [TestCase("For 1 = 1 To 2\nNext", "2: expected a name but found '1'")]
  [TestCase("For i 1 To 2\nNext", "2: expected '=' but found '1'")]
  [TestCase("For i = 1 2\nNext", "2: expected 'To' but found '2'")]
  [TestCase("For i = To 2\nNext", "2: expected an expression but found 'To'")]
  [TestCase("For i = 1 To\nNext", "2: expected an expression but found 'the end of the line'")]
  [TestCase("For i = 1 To 2 Step\nNext", "2: expected an expression but found 'the end of the line'")]
  [TestCase("For Each v In c\n x = v\nNext v", "4: unexpected 'v'")]
  [TestCase("For Each v In c\n", "4: expected an expression but found 'End'")]
  [TestCase("Do While a\n x = 1\nLoop", "Module([Procedure(IsPublic Name=S [] [Do(PreTest Name(Name=a Suffix=) [Assign(Name(Name=x Suffix=) Integer(Suffix=))])])])")]
  [TestCase("Do Until a\nLoop", "Module([Procedure(IsPublic Name=S [] [Do(PreTest Until Name(Name=a Suffix=) [])])])")]
  [TestCase("Do\nLoop While a", "Module([Procedure(IsPublic Name=S [] [Do(Name(Name=a Suffix=) [])])])")]
  [TestCase("Do\nLoop Until a", "Module([Procedure(IsPublic Name=S [] [Do(Until Name(Name=a Suffix=) [])])])")]
  [TestCase("Do\nEnd Loop", "Module([Procedure(IsPublic Name=S [] [Do(PreTest [])])])")]
  [TestCase("Do\nLoop", "Module([Procedure(IsPublic Name=S [] [Do(PreTest [])])])")]
  [TestCase("Do While a\nLoop Until b", "2: a Do loop has a test at both ends")]
  [TestCase("Do\n x = 1", "4: expected an expression but found 'End'")]
  [TestCase("Do While\nLoop", "2: expected an expression but found 'the end of the line'")]
  [TestCase("Do\nLoop Until", "3: expected an expression but found 'the end of the line'")]
  [TestCase("While a\n x = 1\nWend", "Module([Procedure(IsPublic Name=S [] [Do(PreTest Name(Name=a Suffix=) [Assign(Name(Name=x Suffix=) Integer(Suffix=))])])])")]
  [TestCase("While a\nEnd Wend", "Module([Procedure(IsPublic Name=S [] [Do(PreTest Name(Name=a Suffix=) [])])])")]
  [TestCase("While a\n", "4: expected an expression but found 'End'")]
  [TestCase("While\nWend", "2: expected an expression but found 'the end of the line'")]
  [TestCase("Exit Do", "Module([Procedure(IsPublic Name=S [] [Exit(Kind=Do)])])")]
  [TestCase("Exit 1", "2: expected Do, For, Function, Sub or Property")]
  [TestCase("exit function", "Module([Procedure(IsPublic Name=S [] [Exit(Kind=Function)])])")]
  [TestCase("GoTo L1", "Module([Procedure(IsPublic Name=S [] [GoTo(Label=L1)])])")]
  [TestCase("GoTo 10", "Module([Procedure(IsPublic Name=S [] [GoTo(Label=10)])])")]
  [TestCase("GoTo", "2: expected a name but found 'the end of the line'")]
  [TestCase("GoSub L1", "Module([Procedure(IsPublic Name=S [] [Unsupported(Construct=GoSub)])])")]
  [TestCase("Return", "Module([Procedure(IsPublic Name=S [] [Unsupported(Construct=Return)])])")]
  [TestCase("Stop", "Module([Procedure(IsPublic Name=S [] [Unsupported(Construct=Stop)])])")]
  [TestCase("Set o = Nothing", "Module([Procedure(IsPublic Name=S [] [Unsupported(Construct=Set)])])")]
  [TestCase("With o\n .x = 1\nEnd With", "3: expected an expression but found '.'")]
  [TestCase("With o\n", "4: expected an expression but found 'End'")]
  [TestCase("On Error Resume Next", "Module([Procedure(IsPublic Name=S [] [OnError])])")]
  [TestCase("On Error Resume", "2: expected 'Next' but found 'the end of the line'")]
  [TestCase("On Error GoTo 0", "Module([Procedure(IsPublic Name=S [] [OnError(Label=0)])])")]
  [TestCase("On Error GoTo &H0", "Module([Procedure(IsPublic Name=S [] [OnError(Label=0)])])")]
  [TestCase("On Error GoTo -1", "Module([Procedure(IsPublic Name=S [] [Unsupported(Construct=On Error GoTo -1)])])")]
  [TestCase("On Error GoTo -", "2: expected an expression but found 'the end of the line'")]
  [TestCase("On Error GoTo H", "Module([Procedure(IsPublic Name=S [] [OnError(Label=H)])])")]
  [TestCase("On Error GoTo 10", "Module([Procedure(IsPublic Name=S [] [OnError(Label=10)])])")]
  [TestCase("On Error x", "2: expected 'GoTo' but found 'x'")]
  [TestCase("On Error GoTo", "2: expected a name but found 'the end of the line'")]
  [TestCase("On x GoTo 10, 20", "Module([Procedure(IsPublic Name=S [] [Unsupported(Construct=On … GoTo)])])")]
  [TestCase("Resume", "Module([Procedure(IsPublic Name=S [] [Resume(Target=)])])")]
  [TestCase("Resume Next", "Module([Procedure(IsPublic Name=S [] [Resume(Target=Next)])])")]
  [TestCase("Resume L1", "Module([Procedure(IsPublic Name=S [] [Resume(Target=L1)])])")]
  [TestCase("Resume 10", "Module([Procedure(IsPublic Name=S [] [Resume(Target=10)])])")]
  [TestCase("Resume (", "2: expected a name but found '('")]
  [TestCase("ReDim a(5)", "Module([Procedure(IsPublic Name=S [] [ReDim([ReDimItem(Name(Name=a Suffix=) [Bound(Integer(Suffix=))])])])])")]
  [TestCase("ReDim Preserve a(1 To 5, 3) As Long, b.c(2)", "Module([Procedure(IsPublic Name=S [] [ReDim(Preserve [ReDimItem(Name(Name=a Suffix=) [Bound(Integer(Suffix=) Integer(Suffix=)) Bound(Integer(Suffix=))] TypeRef(Name=Long)) ReDimItem(Member(Name(Name=b Suffix=) Name=c) [Bound(Integer(Suffix=))])])])])")]
  [TestCase("ReDim a", "2: expected '(' but found 'the end of the line'")]
  [TestCase("ReDim a(5", "2: expected ')' but found 'the end of the line'")]
  [TestCase("ReDim 5", "2: expected a name but found '5'")]
  [TestCase("ReDim a.(1)", "2: expected a member name")]
  [TestCase("ReDim a(5) As", "2: expected a type")]
  [TestCase("ReDim a(1 To)", "2: expected an expression but found ')'")]
  [TestCase("ReDim a(5),", "2: expected a name but found 'the end of the line'")]
  [TestCase("Erase a, b.c", "Module([Procedure(IsPublic Name=S [] [Erase([Name(Name=a Suffix=) Member(Name(Name=b Suffix=) Name=c)])])])")]
  [TestCase("Erase", "2: expected a name but found 'the end of the line'")]
  [TestCase("Erase a,", "2: expected a name but found 'the end of the line'")]
  [TestCase("Error 5", "Module([Procedure(IsPublic Name=S [] [Error(Integer(Suffix=))])])")]
  [TestCase("Error.Clear", "Module([Procedure(IsPublic Name=S [] [CallStatement(Member(Name(Name=Error Suffix=) Name=Clear) [])])])")]
  [TestCase("Error", "2: expected an expression but found 'the end of the line'")]
  [TestCase("Call F", "Module([Procedure(IsPublic Name=S [] [CallStatement(Name(Name=F Suffix=) [])])])")]
  [TestCase("Call F(1, 2)", "Module([Procedure(IsPublic Name=S [] [CallStatement(Name(Name=F Suffix=) [Integer(Suffix=) Integer(Suffix=)])])])")]
  [TestCase("Call 5", "Module([Procedure(IsPublic Name=S [] [CallStatement(Integer(Suffix=) [])])])")]
  [TestCase("Call", "2: expected an expression but found 'the end of the line'")]
  [TestCase("Let x = 1", "Module([Procedure(IsPublic Name=S [] [Assign(Name(Name=x Suffix=) Integer(Suffix=))])])")]
  [TestCase("Let F", "Module([Procedure(IsPublic Name=S [] [CallStatement(Name(Name=F Suffix=) [])])])")]
  [TestCase("F", "Module([Procedure(IsPublic Name=S [] [CallStatement(Name(Name=F Suffix=) [])])])")]
  [TestCase("F 1, 2", "Module([Procedure(IsPublic Name=S [] [CallStatement(Name(Name=F Suffix=) [Integer(Suffix=) Integer(Suffix=)])])])")]
  [TestCase("F 1,", "2: expected an expression but found 'the end of the line'")]
  [TestCase("F(1)", "Module([Procedure(IsPublic Name=S [] [CallStatement(Name(Name=F Suffix=) [Integer(Suffix=)])])])")]
  [TestCase("F (1) + 2, 3", "Module([Procedure(IsPublic Name=S [] [CallStatement(Name(Name=F Suffix=) [Binary(Parenthesized(Integer(Suffix=)) Operator=+ Integer(Suffix=)) Integer(Suffix=)])])])")]
  [TestCase("F (1) ^ 2 * 3 / 4 \\ 5 Mod 6 + 7 - 8 & 9 = 10 And 11 Or 12 Xor 13 Eqv 14 Imp 15", "Module([Procedure(IsPublic Name=S [] [CallStatement(Name(Name=F Suffix=) [Binary(Binary(Binary(Binary(Binary(Binary(Binary(Binary(Binary(Binary(Binary(Binary(Binary(Binary(Parenthesized(Integer(Suffix=)) Operator=^ Integer(Suffix=)) Operator=* Integer(Suffix=)) Operator=/ Integer(Suffix=)) Operator=\\ Integer(Suffix=)) Operator=Mod Integer(Suffix=)) Operator=+ Integer(Suffix=)) Operator=- Integer(Suffix=)) Operator=& Integer(Suffix=)) Operator== Integer(Suffix=)) Operator=And Integer(Suffix=)) Operator=Or Integer(Suffix=)) Operator=Xor Integer(Suffix=)) Operator=Eqv Integer(Suffix=)) Operator=Imp Integer(Suffix=))])])])")]
  [TestCase("F (1) < 2 Or 3", "Module([Procedure(IsPublic Name=S [] [CallStatement(Name(Name=F Suffix=) [Binary(Binary(Parenthesized(Integer(Suffix=)) Operator=< Integer(Suffix=)) Operator=Or Integer(Suffix=))])])])")]
  [TestCase("F (1) Like 2 Is 3 <> 4 <= 5 > 6 >= 7", "Module([Procedure(IsPublic Name=S [] [CallStatement(Name(Name=F Suffix=) [Binary(Binary(Binary(Binary(Binary(Binary(Parenthesized(Integer(Suffix=)) Operator=Like Integer(Suffix=)) Operator=Is Integer(Suffix=)) Operator=<> Integer(Suffix=)) Operator=<= Integer(Suffix=)) Operator=> Integer(Suffix=)) Operator=>= Integer(Suffix=))])])])")]
  [TestCase("F (1) ^", "2: expected an expression but found 'the end of the line'")]
  [TestCase("F (1),", "2: expected an expression but found 'the end of the line'")]
  [TestCase("F(1, 2)", "Module([Procedure(IsPublic Name=S [] [CallStatement(Name(Name=F Suffix=) [Integer(Suffix=) Integer(Suffix=)])])])")]
  [TestCase("F(1, 2) 3", "Module([Procedure(IsPublic Name=S [] [CallStatement(Call(Name(Name=F Suffix=) [Integer(Suffix=) Integer(Suffix=)]) [Integer(Suffix=)])])])")]
  [TestCase("F()", "Module([Procedure(IsPublic Name=S [] [CallStatement(Name(Name=F Suffix=) [])])])")]
  [TestCase("F() 1", "Module([Procedure(IsPublic Name=S [] [CallStatement(Call(Name(Name=F Suffix=) []) [Integer(Suffix=)])])])")]
  [TestCase("obj.Method 1", "Module([Procedure(IsPublic Name=S [] [CallStatement(Member(Name(Name=obj Suffix=) Name=Method) [Integer(Suffix=)])])])")]
  [TestCase("obj.Method(1).Prop = 2", "Module([Procedure(IsPublic Name=S [] [Assign(Member(Call(Member(Name(Name=obj Suffix=) Name=Method) [Integer(Suffix=)]) Name=Prop) Integer(Suffix=))])])")]
  [TestCase("x(1)(2) = 3", "Module([Procedure(IsPublic Name=S [] [Assign(Call(Call(Name(Name=x Suffix=) [Integer(Suffix=)]) [Integer(Suffix=)]) Integer(Suffix=))])])")]
  [TestCase("F (1), (2)", "Module([Procedure(IsPublic Name=S [] [CallStatement(Name(Name=F Suffix=) [Parenthesized(Integer(Suffix=)) Parenthesized(Integer(Suffix=))])])])")]
  [TestCase("x =", "2: expected an expression but found 'the end of the line'")]
  [TestCase("= 1", "2: expected an expression but found '='")]
  [TestCase("Then", "2: expected an expression but found 'Then'")]
  [TestCase("x.5 = 1", "Module([Procedure(IsPublic Name=S [] [CallStatement(Name(Name=x Suffix=) [Binary(Float(Suffix=) Operator== Integer(Suffix=))])])])")]
  [TestCase("x. = 1", "2: expected a member name")]
  [TestCase("x(1 = 2", "2: expected ')' but found 'the end of the line'")]
  [TestCase("x = F(1,", "2: expected an expression but found 'the end of the line'")]
  [TestCase("x = (1", "2: expected ')' but found 'the end of the line'")]
  [TestCase("x = Nothing", "unsupported 2: Nothing")]
  [TestCase("x = New Foo", "unsupported 2: New")]
  [TestCase("x = True Or False And Not Empty Is Null", "Module([Procedure(IsPublic Name=S [] [Assign(Name(Name=x Suffix=) Binary(Boolean(Value) Operator=Or Binary(Boolean Operator=And Unary(Operator=Not Binary(Empty Operator=Is Null)))))])])")]
  [TestCase("x = #1/2/2000# + 1.5! + 2# + \"s\" + &H1F& + &O17", "Module([Procedure(IsPublic Name=S [] [Assign(Name(Name=x Suffix=) Binary(Binary(Binary(Binary(Binary(Date Operator=+ Float(Suffix=!)) Operator=+ Float(Suffix=#)) Operator=+ String) Operator=+ Integer(Suffix=& Radix)) Operator=+ Integer(Suffix= Radix)))])])")]
  [TestCase("x = -1 - +2 ^ -3", "2: expected an expression but found '-'")]
  [TestCase("x = 2 ^ 3 ^ 4", "Module([Procedure(IsPublic Name=S [] [Assign(Name(Name=x Suffix=) Binary(Binary(Integer(Suffix=) Operator=^ Integer(Suffix=)) Operator=^ Integer(Suffix=)))])])")]
  [TestCase("x = a Like b", "Module([Procedure(IsPublic Name=S [] [Assign(Name(Name=x Suffix=) Binary(Name(Name=a Suffix=) Operator=Like Name(Name=b Suffix=)))])])")]
  [TestCase("x = a =< b Or a => c Or a >< d", "Module([Procedure(IsPublic Name=S [] [Assign(Name(Name=x Suffix=) Binary(Binary(Binary(Name(Name=a Suffix=) Operator=<= Name(Name=b Suffix=)) Operator=Or Binary(Name(Name=a Suffix=) Operator=>= Name(Name=c Suffix=))) Operator=Or Binary(Name(Name=a Suffix=) Operator=<> Name(Name=d Suffix=))))])])")]
  [TestCase("x = Not Not a", "Module([Procedure(IsPublic Name=S [] [Assign(Name(Name=x Suffix=) Unary(Operator=Not Unary(Operator=Not Name(Name=a Suffix=))))])])")]
  [TestCase("x = - - a", "Module([Procedure(IsPublic Name=S [] [Assign(Name(Name=x Suffix=) Unary(Operator=- Unary(Operator=- Name(Name=a Suffix=))))])])")]
  [TestCase("x = 1 Mod", "2: expected an expression but found 'the end of the line'")]
  [TestCase("x = 1 Imp", "2: expected an expression but found 'the end of the line'")]
  [TestCase("x = 1 Eqv 2 Xor 3", "Module([Procedure(IsPublic Name=S [] [Assign(Name(Name=x Suffix=) Binary(Integer(Suffix=) Operator=Eqv Binary(Integer(Suffix=) Operator=Xor Integer(Suffix=))))])])")]
  [TestCase("x = 1 And", "2: expected an expression but found 'the end of the line'")]
  [TestCase("x = Not", "2: expected an expression but found 'the end of the line'")]
  [TestCase("x = a.b.c(1).d", "Module([Procedure(IsPublic Name=S [] [Assign(Name(Name=x Suffix=) Member(Call(Member(Member(Name(Name=a Suffix=) Name=b) Name=c) [Integer(Suffix=)]) Name=d))])])")]
  [TestCase("Debug.Print x", "Module([Procedure(IsPublic Name=S [] [CallStatement(Member(Name(Name=Debug Suffix=) Name=Print) [Name(Name=x Suffix=)])])])")]
  [TestCase("x = 1 _\n + 2", "Module([Procedure(IsPublic Name=S [] [Assign(Name(Name=x Suffix=) Binary(Integer(Suffix=) Operator=+ Integer(Suffix=)))])])")]
  [TestCase("x = Err.Number", "Module([Procedure(IsPublic Name=S [] [Assign(Name(Name=x Suffix=) Member(Name(Name=Err Suffix=) Name=Number))])])")]
  [TestCase("x = Error(5)", "Module([Procedure(IsPublic Name=S [] [Assign(Name(Name=x Suffix=) Call(Name(Name=Error Suffix=) [Integer(Suffix=)]))])])")]
  [TestCase("x = 1e+", "2: unexpected 'e'")]
  [TestCase("x = 2.5E-3 + 1D2 + 1e", "2: unexpected 'e'")]
  [TestCase("x = 9999999999999999999", "Module([Procedure(IsPublic Name=S [] [Assign(Name(Name=x Suffix=) Float(Suffix=))])])")]
  [TestCase("x = &H", "2: a hexadecimal or octal literal has no digits")]
  [TestCase("x = \"open", "2: a string is not closed on its line")]
  [TestCase("x = ~", "2: unexpected character '~'")]
  [TestCase("x = #13/1/2000#", "2: the date literal #13/1/2000# names no date")]
  [TestCase("x = #1:00 PM# + #13:00 PM#", "2: the date literal #13:00 PM# has no hour of the 12-hour clock")]
  [TestCase("With o\n x = 1\nEnd With", "Module([Procedure(IsPublic Name=S [] [Unsupported(Construct=With)])])")]
  [TestCase("x = #", "2: expected an expression but found '#'")]
  [TestCase("x = #2000-13-01#", "2: the date literal #2000-13-01# names no date")]
  [TestCase("x = #1/1/2000 25:00#", "2: the date literal #1/1/2000 25:00# names no date")]
  [TestCase("x = #13:00 PM#", "2: the date literal #13:00 PM# has no hour of the 12-hour clock")]
  [TestCase("x = a!b", "2: unexpected character '!'")]
  [TestCase("x = 1& + 2! + 3@ + 4^ + &HF% + &O7^", "Module([Procedure(IsPublic Name=S [] [Assign(Name(Name=x Suffix=) Binary(Binary(Binary(Binary(Binary(Integer(Suffix=&) Operator=+ Float(Suffix=!)) Operator=+ Float(Suffix=@)) Operator=+ Integer(Suffix=^)) Operator=+ Integer(Suffix=% Radix)) Operator=+ Integer(Suffix=^ Radix)))])])")]
  [TestCase("Rem\n x = 1", "Module([Procedure(IsPublic Name=S [] [Assign(Name(Name=x Suffix=) Integer(Suffix=))])])")]
  [TestCase("x = 1 Rem note", "Module([Procedure(IsPublic Name=S [] [Assign(Name(Name=x Suffix=) Integer(Suffix=))])])")]
  [TestCase("x = 1 _ y", "2: unexpected character '_'")]
  [TestCase("x = &O", "2: a hexadecimal or octal literal has no digits")]
  [TestCase("x = &HFFFFFFFFFFFFFFFF1", "2: the literal &HFFFFFFFFFFFFFFFF1 does not fit 64 bits")]
  [TestCase("x = 1E5 + 1D+2 + 1E-", "2: unexpected 'E'")]
  [TestCase("x = a_b + _", "3: expected an expression but found 'End'")]
  public void StatementForm_ReadsAsTheHandParserDid(string source, string outcome) => Assert.That(Outcome("Sub S()\n" + source + "\nEnd Sub"), Is.EqualTo(outcome));

}
