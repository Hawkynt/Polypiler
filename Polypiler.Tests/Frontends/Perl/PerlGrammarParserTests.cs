using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Frontends.Perl.Ast;
using Polypiler.Core.Frontends.Perl.Syntax;
using Polypiler.Core.Syntax;

namespace Polypiler.Tests.Frontends.Perl;

/// <summary>
/// The parser generated from <c>perl.pgram</c> (#1616), now the production path: the scalar, the word
/// and the empty statement parse to their nodes, a missing semicolon is a forced error, and a token no
/// statement starts is refused. The oracle corpus of the migration's benchmark holds the breadth.
/// </summary>
[TestFixture]
internal sealed class PerlGrammarParserTests {

  /// <summary>Scenario: a scalar alone parses to its variable statement.</summary>
  [Test]
  public void AScalarStatement_Parses() {
    var document = PerlGrammarParser.Parse("test.pl", "$x;");
    Assert.That(document.Statements, Is.EqualTo(new PerlStatement[] {
      new PerlExpressionStatement(new PerlVariable('$', "x", null) { Line = 1 }) { Line = 1 },
    }));
  }

  /// <summary>Scenario: a bareword alone is the string its name says, as the bareword decision reads it.</summary>
  [Test]
  public void AWordStatement_Parses() {
    var document = PerlGrammarParser.Parse("test.pl", "say;");
    Assert.That(document.Statements, Is.EqualTo(new PerlStatement[] {
      new PerlExpressionStatement(new PerlString("say") { Line = 1, Bareword = true }) { Line = 1 },
    }));
  }

  /// <summary>Scenario: semicolons alone parse to empty statements, in order for a mixed file.</summary>
  [Test]
  public void EmptyStatements_Parse()
    => Assert.That(PerlGrammarParser.Parse("test.pl", ";;").Statements, Has.Count.EqualTo(2));

  /// <summary>Scenario: the statements keep their order across lines.</summary>
  [Test]
  public void Statements_KeepTheirOrder() {
    var document = PerlGrammarParser.Parse("test.pl", "$a;\nsay;\n;");
    Assert.That(document.Statements.Select(s => s.GetType().Name), Is.EqualTo(new[] {
      nameof(PerlExpressionStatement), nameof(PerlExpressionStatement), nameof(PerlEmpty),
    }));
  }

  /// <summary>Scenario: the last statement of a file needs no semicolon, as perl allows.</summary>
  [Test]
  public void ALastStatement_NeedsNoSemicolon()
    => Assert.That(PerlGrammarParser.Parse("test.pl", "$x").Statements, Has.Count.EqualTo(1));

  /// <summary>Error path: a statement followed by a term it cannot end in is forced, not split into two.</summary>
  [Test]
  public void ATermAfterAStatement_IsForced() {
    var error = Assert.Throws<PerlSyntaxException>(() => PerlGrammarParser.Parse("test.pl", "$x $y;"))!;
    Assert.That(error.Message, Does.Contain("operator"));
  }

  /// <summary>Error path: a token no statement starts ends the loop, and the forced end refuses it.</summary>
  [Test]
  public void AStrayToken_RefusesTheFile() {
    var error = Assert.Throws<PerlSyntaxException>(() => PerlGrammarParser.Parse("test.pl", "}"))!;
    Assert.That(error.Message, Does.Contain("unmatched right curly bracket"));
  }

  /// <summary>Scenario: the expression tiers parse an addition statement to its binary node.</summary>
  [Test]
  public void AnAddition_ParsesToItsBinary() {
    var statement = (PerlExpressionStatement)PerlGrammarParser.Parse("test.pl", "$x + 1;").Statements[0];
    var binary = (PerlBinary)statement.Expression;
    Assert.Multiple(() => {
      Assert.That(binary.Operator, Is.EqualTo("+"));
      Assert.That(binary.Left, Is.EqualTo(new PerlVariable('$', "x", null) { Line = 1 }));
      Assert.That(binary.Right, Is.TypeOf<PerlNumber>());
      Assert.That(statement.Line, Is.EqualTo(1));
    });
  }

  /// <summary>Scenario: power binds right, as the power tier hands its operand back to the unary tier.</summary>
  [Test]
  public void Power_IsRightAssociative() {
    var statement = (PerlExpressionStatement)PerlGrammarParser.Parse("test.pl", "2 ** 3 ** 2;").Statements[0];
    var outer = (PerlBinary)statement.Expression;
    Assert.Multiple(() => {
      Assert.That(outer.Operator, Is.EqualTo("**"));
      Assert.That(outer.Right, Is.InstanceOf<PerlBinary>().With.Property("Operator").EqualTo("**"));
    });
  }

  /// <summary>Scenario: the relational operators chain into one node, as ParseComparisons gathers them.</summary>
  [Test]
  public void Comparisons_Chain() {
    var statement = (PerlExpressionStatement)PerlGrammarParser.Parse("test.pl", "1 < 2 < 3;").Statements[0];
    var chain = (PerlComparisonChain)statement.Expression;
    Assert.Multiple(() => {
      Assert.That(chain.Operators, Is.EqualTo(new[] { "<", "<" }));
      Assert.That(chain.Operands, Has.Count.EqualTo(3));
    });
  }

  /// <summary>Error path: an operator that does not combine with its neighbours' level refuses, not re-groups.</summary>
  [Test]
  public void ANonCombiningComparison_Refuses() {
    var error = Assert.Throws<PerlSyntaxException>(() => PerlGrammarParser.Parse("test.pl", "1 <=> 2 <=> 3;"))!;
    Assert.That(error.Message, Does.Contain("another precedence"));
  }

  /// <summary>Scenario: assignment takes the whole ternary tier as target and recurses right.</summary>
  [Test]
  public void AnAssignment_Parses() {
    var statement = (PerlExpressionStatement)PerlGrammarParser.Parse("test.pl", "$x = 3;").Statements[0];
    var assign = (PerlAssign)statement.Expression;
    Assert.Multiple(() => {
      Assert.That(assign.Operator, Is.EqualTo("="));
      Assert.That(assign.Target, Is.EqualTo(new PerlVariable('$', "x", null) { Line = 1 }));
    });
  }

  /// <summary>Scenario: the conditional, the range, and their nodes.</summary>
  [Test]
  public void ATernaryAndARange_Parse() {
    var document = PerlGrammarParser.Parse("test.pl", "1 ? 2 : 3;\n1 .. 9;");
    Assert.Multiple(() => {
      Assert.That(((PerlExpressionStatement)document.Statements[0]).Expression, Is.InstanceOf<PerlTernary>());
      Assert.That(((PerlExpressionStatement)document.Statements[1]).Expression, Is.InstanceOf<PerlBinary>().With.Property("Operator").EqualTo(".."));
    });
  }

  /// <summary>Error path: a second range after a range refuses rather than chaining, as ParseRange throws.</summary>
  [Test]
  public void ASecondRange_Refuses() {
    var error = Assert.Throws<PerlSyntaxException>(() => PerlGrammarParser.Parse("test.pl", "1 .. 2 .. 3;"))!;
    Assert.That(error.Message, Does.Contain("expected an operator"));
  }

  /// <summary>Scenario: the sigil decides subscript from slice; a comma index makes the list.</summary>
  [Test]
  public void Subscripts_AndSlices_ParseBySigil() {
    var document = PerlGrammarParser.Parse("test.pl", "$a[1];\n@x[1, 2];\n%h{key};");
    Assert.Multiple(() => {
      Assert.That(((PerlExpressionStatement)document.Statements[0]).Expression, Is.InstanceOf<PerlElement>());
      var slice = (PerlSlice)((PerlExpressionStatement)document.Statements[1]).Expression;
      Assert.That(((PerlList)slice.Indexes).Items, Has.Count.EqualTo(2));
      var hash = (PerlSlice)((PerlExpressionStatement)document.Statements[2]).Expression;
      Assert.That(hash.Hash, Is.True);
      Assert.That(hash.KeyValue, Is.True);
      Assert.That(hash.Indexes, Is.EqualTo(new PerlString("key") { Line = 3, Bareword = true }));
    });
  }

  /// <summary>Scenario: the ampersand call without a list, the last index, and the anonymous aggregates.</summary>
  [Test]
  public void TheSmallerPrimaries_Parse() {
    var document = PerlGrammarParser.Parse("test.pl", "&foo;\n$#arr;\n[1, 2];\n{a => 1};");
    Assert.Multiple(() => {
      Assert.That(((PerlExpressionStatement)document.Statements[0]).Expression,
        Is.EqualTo(new PerlCall("foo", null) { Line = 1, Ampersand = true }).With.Property("Parenthesized").False);
      Assert.That(((PerlExpressionStatement)document.Statements[1]).Expression, Is.InstanceOf<PerlLastIndex>());
      Assert.That(((PerlAnonArray)((PerlExpressionStatement)document.Statements[2]).Expression).Items, Has.Count.EqualTo(2));
      var hash = (PerlAnonHash)((PerlExpressionStatement)document.Statements[3]).Expression;
      Assert.That(hash.Items[0], Is.EqualTo(new PerlString("a") { Line = 4, Bareword = true }));
    });
  }

  /// <summary>Scenario: the named low operators, the symbolic unaries, the minus bareword and the postfix step.</summary>
  [Test]
  public void TheOperatorsAroundTerms_Parse() {
    var document = PerlGrammarParser.Parse("test.pl", "not 1;\n!$x;\n-foo;\n$x++;");
    Assert.Multiple(() => {
      Assert.That(((PerlExpressionStatement)document.Statements[0]).Expression, Is.InstanceOf<PerlUnary>().With.Property("Operator").EqualTo("not"));
      Assert.That(((PerlExpressionStatement)document.Statements[1]).Expression, Is.InstanceOf<PerlUnary>().With.Property("Operator").EqualTo("!"));
      Assert.That(((PerlExpressionStatement)document.Statements[2]).Expression, Is.EqualTo(new PerlString("-foo") { Line = 3, Bareword = true }));
      Assert.That(((PerlExpressionStatement)document.Statements[3]).Expression, Is.InstanceOf<PerlStep>());
    });
  }


  /// <summary>Scenario: the file test stands alone, takes the underscore, or takes a shift-level operand.</summary>
  [Test]
  public void TheFileTests_Parse() {
    var document = PerlGrammarParser.Parse("test.pl", "-f;\n-f _;\n-f $x;");
    Assert.Multiple(() => {
      Assert.That(((PerlExpressionStatement)document.Statements[0]).Expression,
        Is.EqualTo(new PerlUnary("-f", null) { Line = 1 }));
      Assert.That(((PerlExpressionStatement)document.Statements[1]).Expression,
        Is.EqualTo(new PerlUnary("-f", new PerlString("_") { Line = 2, Bareword = true }) { Line = 2 }));
      Assert.That(((PerlExpressionStatement)document.Statements[2]).Expression,
        Is.EqualTo(new PerlUnary("-f", new PerlVariable('$', "x", null) { Line = 3 }) { Line = 3 }));
    });
  }

  /// <summary>Scenario: the arrow chains subscripts, dereferences them, and calls the reference.</summary>
  [Test]
  public void TheArrowChain_Parses() {
    var document = PerlGrammarParser.Parse("test.pl", "$r->[0];\n$r->{k};\n$r->[0][1];\n$f->(1, 2);");
    Assert.Multiple(() => {
      var element = (PerlElement)((PerlExpressionStatement)document.Statements[0]).Expression;
      Assert.That(((PerlDeref)element.Aggregate).Sigil, Is.EqualTo('@'));
      var keyed = (PerlElement)((PerlExpressionStatement)document.Statements[1]).Expression;
      Assert.That(keyed.Hash, Is.True);
      var chained = (PerlElement)((PerlExpressionStatement)document.Statements[2]).Expression;
      Assert.That(((PerlDeref)chained.Aggregate).Reference, Is.InstanceOf<PerlElement>());
      var call = (PerlCallReference)((PerlExpressionStatement)document.Statements[3]).Expression;
      Assert.That(call.Arguments, Has.Count.EqualTo(2));
    });
  }

  /// <summary>Scenario: the postfix dereferences, the last index, and the dereferenced slices.</summary>
  [Test]
  public void TheArrowDerefs_Parse() {
    var document = PerlGrammarParser.Parse("test.pl", "$r->@*;\n$r->$#*;\n$r->%{k};\n$r->@[0];");
    Assert.Multiple(() => {
      Assert.That(((PerlExpressionStatement)document.Statements[0]).Expression,
        Is.EqualTo(new PerlDeref('@', new PerlVariable('$', "r", null) { Line = 1 }) { Line = 1 }));
      Assert.That(((PerlExpressionStatement)document.Statements[1]).Expression, Is.InstanceOf<PerlLastIndex>());
      var keyed = (PerlSlice)((PerlExpressionStatement)document.Statements[2]).Expression;
      Assert.That(keyed.Hash, Is.True);
      Assert.That(keyed.KeyValue, Is.True);
      Assert.That(((PerlSlice)((PerlExpressionStatement)document.Statements[3]).Expression).Hash, Is.False);
    });
  }

  /// <summary>Scenario: named and dynamic methods, with and without the parenthesized list.</summary>
  [Test]
  public void TheMethodCalls_Parse() {
    var document = PerlGrammarParser.Parse("test.pl", "$o->foo(1);\n$o->bar;\n$o->$name(2);");
    Assert.Multiple(() => {
      var call = (PerlMethodCall)((PerlExpressionStatement)document.Statements[0]).Expression;
      Assert.That(call.Name, Is.EqualTo("foo"));
      Assert.That(call.Parenthesized, Is.True);
      var bare = (PerlMethodCall)((PerlExpressionStatement)document.Statements[1]).Expression;
      Assert.That(bare.Arguments, Has.Count.EqualTo(0));
      Assert.That(bare.Parenthesized, Is.False);
      var dynamic = (PerlMethodCall)((PerlExpressionStatement)document.Statements[2]).Expression;
      Assert.That(dynamic.DynamicName, Is.EqualTo(new PerlVariable('$', "name", null) { Line = 3 }));
    });
  }

  /// <summary>Scenario: the empty-angle file handle reads as the readline of no file.</summary>
  [Test]
  public void TheDiamondReadline_Parses() => Assert.That(
    ((PerlExpressionStatement)PerlGrammarParser.Parse("test.pl", "<<>>;").Statements[0]).Expression,
    Is.EqualTo(new PerlReadLine("<<>>", false) { Line = 1 }));

  /// <summary>Scenario: a brace at a statement start tells the block from the anonymous hash; a trailing continue joins the block.</summary>
  [Test]
  public void ABlockAndAnonHash_Distinguish() {
    var document = PerlGrammarParser.Parse("test.pl", "{ $x; } continue { }\n{a => 1};");
    Assert.Multiple(() => {
      var block = (PerlBareBlock)document.Statements[0];
      Assert.That(block.Body.Statements, Has.Count.EqualTo(1));
      Assert.That(block.Continue, Is.Not.Null);
      Assert.That(((PerlExpressionStatement)document.Statements[1]).Expression, Is.InstanceOf<PerlAnonHash>());
    });
  }

  /// <summary>Scenario: a label carries its statement; a label alone is the empty statement under the name.</summary>
  [Test]
  public void Labels_AttachToTheirStatement() {
    var document = PerlGrammarParser.Parse("test.pl", "L: $x;\nM:;");
    Assert.Multiple(() => {
      Assert.That(document.Statements[0].Label, Is.EqualTo("L"));
      Assert.That(document.Statements[1], Is.InstanceOf<PerlEmpty>());
      Assert.That(document.Statements[1].Label, Is.EqualTo("M"));
    });
  }

  /// <summary>Scenario: the modifier reads after the expression, and <c>foreach</c> says <c>for</c> on the statement.</summary>
  [Test]
  public void Modifiers_ReadAfterTheExpression() {
    var document = PerlGrammarParser.Parse("test.pl", "$x = 1 if $y;\n$z++ foreach $v;");
    Assert.Multiple(() => {
      var first = (PerlExpressionStatement)document.Statements[0];
      Assert.That(first.Modifier, Is.EqualTo("if"));
      Assert.That(first.ModifierExpression, Is.EqualTo(new PerlVariable('$', "y", null) { Line = 1 }));
      Assert.That(((PerlExpressionStatement)document.Statements[1]).Modifier, Is.EqualTo("for"));
    });
  }

  /// <summary>Scenario: the declaration keeps its kind and the parenthesized shape; <c>local</c> wraps a plain unary operand.</summary>
  [Test]
  public void TheDeclarations_Parse() {
    var document = PerlGrammarParser.Parse("test.pl", "my $x = 1;\nour ($a, $b);\nlocal $_ = 3;");
    Assert.Multiple(() => {
      var my = (PerlDeclaration)((PerlAssign)((PerlExpressionStatement)document.Statements[0]).Expression).Target;
      Assert.That(my.Kind, Is.EqualTo(PerlDeclarator.My));
      Assert.That(my.Parenthesized, Is.False);
      Assert.That(my.Variables, Has.Count.EqualTo(1));
      var our = (PerlDeclaration)((PerlExpressionStatement)document.Statements[1]).Expression;
      Assert.That(our.Kind, Is.EqualTo(PerlDeclarator.Our));
      Assert.That(our.Parenthesized, Is.True);
      Assert.That(our.Variables, Has.Count.EqualTo(2));
      var local = (PerlLocal)((PerlAssign)((PerlExpressionStatement)document.Statements[2]).Expression).Target;
      Assert.That(local.Target, Is.EqualTo(new PerlVariable('$', "_", null) { Line = 3 }));
    });
  }

  /// <summary>Scenario: a declared variable is visible to the statements after the one that declares it.</summary>
  [Test]
  public void DeclaredVariables_BecomeVisible() {
    var document = PerlGrammarParser.Parse("test.pl", "my $x;\n$x = 1;");
    var declared = (PerlVariable)((PerlDeclaration)((PerlExpressionStatement)document.Statements[0]).Expression).Variables[0];
    var later = (PerlVariable)((PerlAssign)((PerlExpressionStatement)document.Statements[1]).Expression).Target;
    Assert.Multiple(() => {
      Assert.That(declared.Lexical, Is.Not.Null);
      Assert.That(later.Lexical, Is.SameAs(declared.Lexical));
    });
  }

  /// <summary>Scenario: <c>undef</c> holds a place in a declaration list, and the separators may pile up.</summary>
  [Test]
  public void AnUndefItem_KeepsItsPlace() {
    var declaration = (PerlDeclaration)((PerlExpressionStatement)PerlGrammarParser.Parse("test.pl", "my ($x, , undef => $y);").Statements[0]).Expression;
    Assert.Multiple(() => {
      Assert.That(declaration.Variables, Has.Count.EqualTo(3));
      Assert.That(declaration.Variables[0].Lexical, Is.Not.Null);
      Assert.That(declaration.Variables[1], Is.EqualTo(new PerlVariable('$', "", null) { Line = 1 }));
      Assert.That(declaration.Variables[2].Name, Is.EqualTo("y"));
      Assert.That(declaration.Variables[2].Lexical, Is.Not.Null);
    });
  }

  /// <summary>Scenario: the declaration attributes are consumed raw and kept nowhere on the node.</summary>
  [Test]
  public void DeclarationAttributes_AreConsumed() {
    var declaration = (PerlDeclaration)((PerlExpressionStatement)PerlGrammarParser.Parse("test.pl", "my ($x) :legacy;").Statements[0]).Expression;
    Assert.That(declaration.Variables, Has.Count.EqualTo(1));
  }

  /// <summary>Error path: what a declaration declares must be a variable.</summary>
  [Test]
  public void ADeclaration_NeedsAVariable() {
    var error = Assert.Throws<PerlSyntaxException>(() => PerlGrammarParser.Parse("test.pl", "my 1;"))!;
    Assert.That(error.Message, Does.Contain("variable"));
  }

  /// <summary>Error path: a lexical sub and a declared reference are refused with the parser's wording.</summary>
  [Test]
  public void TheRefusedDeclarations_Throw() {
    var sub = Assert.Throws<PerlUnsupportedException>(() => PerlGrammarParser.Parse("test.pl", "my sub foo { }"))!;
    var reference = Assert.Throws<PerlUnsupportedException>(() => PerlGrammarParser.Parse("test.pl", "my \\$x;"))!;
    Assert.Multiple(() => {
      Assert.That(sub.Message, Does.Contain("lexical subs"));
      Assert.That(reference.Message, Does.Contain("declared references"));
    });
  }

  /// <summary>Error path: a declaration may not declare a global.</summary>
  [Test]
  public void AGlobal_IsNotDeclaraable() {
    var error = Assert.Throws<PerlSyntaxException>(() => PerlGrammarParser.Parse("test.pl", "my $Foo::x;"))!;
    Assert.That(error.Message, Does.Contain("Can't use global $Foo::x"));
  }

  /// <summary>
  /// Scenario: <c>state</c> without its feature declares nothing; the word is a word of its own, and
  /// the variable after it its indirect object — which is how perl reads a keyword it has not been
  /// given, and what the bareword decision answers.
  /// </summary>
  [Test]
  public void AStateWord_WithoutItsFeature_IsAnIndirectCall() {
    var call = (PerlMethodCall)((PerlExpressionStatement)PerlGrammarParser.Parse("test.pl", "state $x;").Statements[0]).Expression;
    Assert.Multiple(() => {
      Assert.That(call.Name, Is.EqualTo("state"));
      Assert.That(call.Invocant, Is.EqualTo(new PerlVariable('$', "x", null) { Line = 1 }));
      Assert.That(call.Arguments, Has.Count.EqualTo(0));
    });
  }

  /// <summary>Scenario: the context literals say the package, the parsed file and the line.</summary>
  [Test]
  public void TheContextLiterals_Parse() {
    var document = PerlGrammarParser.Parse("t.pl", "__PACKAGE__;\n__FILE__;\n__LINE__;");
    Assert.Multiple(() => {
      Assert.That(((PerlExpressionStatement)document.Statements[0]).Expression, Is.EqualTo(new PerlString("main") { Line = 1 }));
      Assert.That(((PerlExpressionStatement)document.Statements[1]).Expression, Is.EqualTo(new PerlString("t.pl") { Line = 2 }));
      Assert.That(((PerlExpressionStatement)document.Statements[2]).Expression, Is.EqualTo(new PerlNumber(PerlNumeric.Of(3L)) { Line = 3 }));
    });
  }

  /// <summary>Scenario: the loop jumps take a label, an expression, or nothing.</summary>
  [Test]
  public void TheLoopJumps_Parse() {
    var document = PerlGrammarParser.Parse("test.pl", "last;\nnext LINE;\nredo $n;");
    Assert.Multiple(() => {
      Assert.That(((PerlExpressionStatement)document.Statements[0]).Expression, Is.EqualTo(new PerlJump("last", null, null) { Line = 1 }));
      Assert.That(((PerlExpressionStatement)document.Statements[1]).Expression, Is.EqualTo(new PerlJump("next", "LINE", null) { Line = 2 }));
      Assert.That(((PerlExpressionStatement)document.Statements[2]).Expression,
        Is.EqualTo(new PerlJump("redo", null, new PerlVariable('$', "n", null) { Line = 3 }) { Line = 3 }));
    });
  }

  /// <summary>Scenario: <c>goto</c> names a bareword label, takes an expression, or stands alone.</summary>
  [Test]
  public void TheGotos_Parse() {
    var document = PerlGrammarParser.Parse("test.pl", "goto done;\ngoto $target;");
    Assert.Multiple(() => {
      Assert.That(((PerlExpressionStatement)document.Statements[0]).Expression,
        Is.EqualTo(new PerlJump("goto", null, new PerlString("done") { Line = 1, Bareword = true }) { Line = 1 }));
      Assert.That(((PerlExpressionStatement)document.Statements[1]).Expression,
        Is.EqualTo(new PerlJump("goto", null, new PerlVariable('$', "target", null) { Line = 2 }) { Line = 2 }));
    });
  }

  /// <summary>Scenario: <c>return</c> stands alone or carries the comma list.</summary>
  [Test]
  public void TheReturns_Parse() {
    var document = PerlGrammarParser.Parse("test.pl", "return;\nreturn 1, 2;");
    Assert.Multiple(() => {
      Assert.That(((PerlExpressionStatement)document.Statements[0]).Expression, Is.EqualTo(new PerlJump("return", null, null) { Line = 1 }));
      var withList = (PerlJump)((PerlExpressionStatement)document.Statements[1]).Expression;
      Assert.That(((PerlList)withList.Value!).Items, Has.Count.EqualTo(2));
    });
  }

  /// <summary>Scenario: the print-like call takes its list in the command form or the parenthesized one.</summary>
  [Test]
  public void ThePrintLikes_Parse() {
    var document = PerlGrammarParser.Parse("test.pl", "print $a, $b;\nprint($c);\nCORE::say $d;");
    Assert.Multiple(() => {
      var command = (PerlCall)((PerlExpressionStatement)document.Statements[0]).Expression;
      Assert.That(command.Builtin, Is.True);
      Assert.That(command.Arguments, Has.Count.EqualTo(2));
      Assert.That(command.Parenthesized, Is.False);
      Assert.That(((PerlCall)((PerlExpressionStatement)document.Statements[1]).Expression).Parenthesized, Is.True);
      Assert.That(((PerlCall)((PerlExpressionStatement)document.Statements[2]).Expression).Name, Is.EqualTo("say"));
    });
  }

  /// <summary>Scenario: the bareword, variable and block filehandles stand before the list.</summary>
  [Test]
  public void PrintHandles_Parse() {
    var document = PerlGrammarParser.Parse("test.pl", "print FH $x;\nprint $fh @list;\nprint { $h } $y;\nprint;");
    Assert.Multiple(() => {
      var bare = (PerlCall)((PerlExpressionStatement)document.Statements[0]).Expression;
      Assert.That(bare.Handle, Is.EqualTo(new PerlString("FH") { Line = 1, Bareword = true }));
      Assert.That(bare.Arguments, Has.Count.EqualTo(1));
      var variable = (PerlCall)((PerlExpressionStatement)document.Statements[1]).Expression;
      Assert.That(variable.Handle, Is.EqualTo(new PerlVariable('$', "fh", null) { Line = 2 }));
      var block = (PerlCall)((PerlExpressionStatement)document.Statements[2]).Expression;
      Assert.That(block.Handle, Is.InstanceOf<PerlDoBlock>());
      Assert.That(((PerlCall)((PerlExpressionStatement)document.Statements[3]).Expression).Handle, Is.Null);
    });
  }

  /// <summary>Error path: perl's checkcomma refuses the comma after a plain word that stands for its filehandle.</summary>
  [Test]
  public void ACommaAfterTheFilehandle_Refuses() {
    var error = Assert.Throws<PerlSyntaxException>(() => PerlGrammarParser.Parse("test.pl", "print foo, 1;"))!;
    Assert.That(error.Message, Does.Contain("No comma allowed after filehandle"));
  }

  /// <summary>Scenario: the named unaries take one operand, the parentheses or nothing; <c>shift // x</c> keeps the operator.</summary>
  [Test]
  public void TheUnaryBuiltins_Parse() {
    var document = PerlGrammarParser.Parse("test.pl", "defined $x;\nscalar @a;\ndefined();\nshift // 2;");
    Assert.Multiple(() => {
      var defined = (PerlCall)((PerlExpressionStatement)document.Statements[0]).Expression;
      Assert.That(defined.Builtin, Is.True);
      Assert.That(defined.Arguments, Has.Count.EqualTo(1));
      Assert.That(defined.Parenthesized, Is.False);
      var parens = (PerlCall)((PerlExpressionStatement)document.Statements[2]).Expression;
      Assert.That(parens.Arguments, Has.Count.EqualTo(0));
      Assert.That(parens.Parenthesized, Is.True);
      var shifted = (PerlBinary)((PerlExpressionStatement)document.Statements[3]).Expression;
      Assert.That(shifted.Operator, Is.EqualTo("//"));
      Assert.That(((PerlCall)shifted.Left).Arguments, Has.Count.EqualTo(0));
    });
  }

  /// <summary>Scenario: the list operators flatten what follows them; the term builtins wear their empty parentheses.</summary>
  [Test]
  public void TheListAndTermBuiltins_Parse() {
    var document = PerlGrammarParser.Parse("test.pl", "join $s, $a;\nlength $x;\ntime;\ntime();");
    Assert.Multiple(() => {
      var join = (PerlCall)((PerlExpressionStatement)document.Statements[0]).Expression;
      Assert.That(join.Name, Is.EqualTo("join"));
      Assert.That(join.Arguments, Has.Count.EqualTo(2));
      var length = (PerlCall)((PerlExpressionStatement)document.Statements[1]).Expression;
      Assert.That(length.Builtin, Is.True);
      Assert.That(length.Arguments, Has.Count.EqualTo(1));
      var bare = (PerlCall)((PerlExpressionStatement)document.Statements[2]).Expression;
      Assert.That(bare.Arguments, Has.Count.EqualTo(0));
      var called = (PerlCall)((PerlExpressionStatement)document.Statements[3]).Expression;
      Assert.That(called.Arguments, Has.Count.EqualTo(0));
      Assert.That(called.Parenthesized, Is.False);
    });
  }

  /// <summary>Scenario: <c>require</c> names a module bareword or takes an operand.</summary>
  [Test]
  public void TheRequires_Parse() {
    var document = PerlGrammarParser.Parse("test.pl", "require Foo::Bar;\nrequire $module;");
    Assert.Multiple(() => {
      var named = (PerlCall)((PerlExpressionStatement)document.Statements[0]).Expression;
      Assert.That(named.Builtin, Is.True);
      Assert.That(named.Arguments![0], Is.EqualTo(new PerlString("Foo::Bar") { Line = 1, Bareword = true }));
      Assert.That(((PerlCall)((PerlExpressionStatement)document.Statements[1]).Expression).Arguments, Has.Count.EqualTo(1));
    });
  }

  /// <summary>Error path: a reserved operation in operand position refuses with the parser's words.</summary>
  [Test]
  public void ARefusedOperation_Throws() {
    var error = Assert.Throws<PerlSyntaxException>(() => PerlGrammarParser.Parse("test.pl", "print format;"))!;
    Assert.That(error.Message, Does.Contain("unexpected 'format'"));
  }

  /// <summary>Scenario: <c>sort</c> takes a block, a sub name or just the list; <c>map</c>/<c>grep</c> take a head expression.</summary>
  [Test]
  public void TheListBlockBuiltins_Parse() {
    var document = PerlGrammarParser.Parse("test.pl", "sort { $a } @x;\nmap { $_ } @y;\ngrep $f, @z;\nsort SUB @w;\nsort($c);");
    Assert.Multiple(() => {
      var sort = (PerlCall)((PerlExpressionStatement)document.Statements[0]).Expression;
      Assert.That(sort.Block, Is.Not.Null);
      Assert.That(sort.Arguments, Has.Count.EqualTo(1));
      var map = (PerlCall)((PerlExpressionStatement)document.Statements[1]).Expression;
      Assert.That(map.Block, Is.Not.Null);
      Assert.That(map.Arguments, Has.Count.EqualTo(1));
      var grep = (PerlCall)((PerlExpressionStatement)document.Statements[2]).Expression;
      Assert.That(grep.Block, Is.Null);
      Assert.That(grep.Arguments, Has.Count.EqualTo(2));
      var named = (PerlCall)((PerlExpressionStatement)document.Statements[3]).Expression;
      Assert.That(named.Handle, Is.EqualTo(new PerlString("SUB") { Line = 4, Bareword = true }));
      Assert.That(named.Arguments, Has.Count.EqualTo(1));
      var parenthesized = (PerlCall)((PerlExpressionStatement)document.Statements[4]).Expression;
      Assert.That(parenthesized.Parenthesized, Is.True);
      Assert.That(parenthesized.Arguments, Has.Count.EqualTo(1));
    });
  }

  /// <summary>Error path: a comma after a <c>sort</c> sub name is perl's refused <c>checkcomma</c>.</summary>
  [Test]
  public void ACommaAfterTheSortSub_Refuses() {
    var error = Assert.Throws<PerlSyntaxException>(() => PerlGrammarParser.Parse("test.pl", "sort foo, @x;"))!;
    Assert.That(error.Message, Does.Contain("No comma allowed after subroutine name"));
  }

  /// <summary>Scenario: a word of its own before the parentheses calls it; the call is no builtin.</summary>
  [Test]
  public void TheBarewordCalls_Parse() {
    var document = PerlGrammarParser.Parse("test.pl", "foo(1, 2);\nFoo::Bar();");
    Assert.Multiple(() => {
      var call = (PerlCall)((PerlExpressionStatement)document.Statements[0]).Expression;
      Assert.That(call.Builtin, Is.False);
      Assert.That(call.Parenthesized, Is.True);
      Assert.That(call.Arguments, Is.EqualTo(new PerlExpr[] {
        new PerlNumber(PerlNumeric.Of(1L)) { Line = 1 },
        new PerlNumber(PerlNumeric.Of(2L)) { Line = 1 },
      }));
      Assert.That(((PerlCall)((PerlExpressionStatement)document.Statements[1]).Expression).Name, Is.EqualTo("Foo::Bar"));
    });
  }

  /// <summary>Scenario: a class name before the arrow is its string, and the chain calls the method on it.</summary>
  [Test]
  public void AClassNameBeforeTheArrow_IsItsString() {
    var document = PerlGrammarParser.Parse("test.pl", "Foo::Bar->new(1);");
    var call = (PerlMethodCall)((PerlExpressionStatement)document.Statements[0]).Expression;
    Assert.Multiple(() => {
      Assert.That(call.Invocant, Is.EqualTo(new PerlString("Foo::Bar") { Line = 1, Bareword = true }));
      Assert.That(call.Name, Is.EqualTo("new"));
      Assert.That(call.Arguments, Has.Count.EqualTo(1));
    });
  }

  /// <summary>Scenario: the fat arrow autoquotes the word before it, and a qualified word is a string key too.</summary>
  [Test]
  public void TheAutoquotedKeys_AreStrings() {
    var document = PerlGrammarParser.Parse("test.pl", "my %h = (foo => 1, Foo::Bar => 2);");
    var assign = (PerlAssign)((PerlExpressionStatement)document.Statements[0]).Expression;
    Assert.That(((PerlList)assign.Value).Items, Is.EqualTo(new PerlExpr[] {
      new PerlString("foo") { Line = 1, Bareword = true },
      new PerlNumber(PerlNumeric.Of(1L)) { Line = 1 },
      new PerlString("Foo::Bar") { Line = 1, Bareword = true },
      new PerlNumber(PerlNumeric.Of(2L)) { Line = 1 },
    }));
  }

  /// <summary>Scenario: an ambiguous operator after a plain word leaves the word a string.</summary>
  [Test]
  public void AnOperatorAfterABareword_KeepsItAString() {
    var document = PerlGrammarParser.Parse("test.pl", "$x = foo + 1;");
    var sum = (PerlBinary)((PerlAssign)((PerlExpressionStatement)document.Statements[0]).Expression).Value;
    Assert.Multiple(() => {
      Assert.That(sum.Operator, Is.EqualTo("+"));
      Assert.That(sum.Left, Is.EqualTo(new PerlString("foo") { Line = 1, Bareword = true }));
    });
  }

  /// <summary>Scenario: the indirect object forms call on the class bareword or on the variable.</summary>
  [Test]
  public void TheIndirectCalls_Parse() {
    var document = PerlGrammarParser.Parse("test.pl", "new Foo(1);\nnew Bar 1, 2;\nmunge $x;\nmunge $y 3;");
    Assert.Multiple(() => {
      var parenthesized = (PerlMethodCall)((PerlExpressionStatement)document.Statements[0]).Expression;
      Assert.That(parenthesized.Invocant, Is.EqualTo(new PerlString("Foo") { Line = 1, Bareword = true }));
      Assert.That(parenthesized.Name, Is.EqualTo("new"));
      Assert.That(parenthesized.Parenthesized, Is.True);
      Assert.That(parenthesized.Arguments, Has.Count.EqualTo(1));
      var command = (PerlMethodCall)((PerlExpressionStatement)document.Statements[1]).Expression;
      Assert.That(command.Invocant, Is.EqualTo(new PerlString("Bar") { Line = 2, Bareword = true }));
      Assert.That(command.Arguments, Has.Count.EqualTo(2));
      Assert.That(command.Parenthesized, Is.False);
      var bare = (PerlMethodCall)((PerlExpressionStatement)document.Statements[2]).Expression;
      Assert.That(bare.Invocant, Is.EqualTo(new PerlVariable('$', "x", null) { Line = 3 }));
      Assert.That(bare.Arguments, Has.Count.EqualTo(0));
      var listed = (PerlMethodCall)((PerlExpressionStatement)document.Statements[3]).Expression;
      Assert.That(listed.Arguments, Has.Count.EqualTo(1));
    });
  }

  /// <summary>Scenario: the phase and subroutine words are barewords where no statement starts them.</summary>
  [Test]
  public void APhaseWord_IsABareword() {
    var document = PerlGrammarParser.Parse("test.pl", "BEGIN;\nEND;");
    Assert.Multiple(() => {
      Assert.That(((PerlExpressionStatement)document.Statements[0]).Expression,
        Is.EqualTo(new PerlString("BEGIN") { Line = 1, Bareword = true }));
      Assert.That(((PerlExpressionStatement)document.Statements[1]).Expression,
        Is.EqualTo(new PerlString("END") { Line = 2, Bareword = true }));
    });
  }

  /// <summary>Scenario: a builtin whose feature is off is a word like any other, and its call a plain call.</summary>
  [Test]
  public void AWordOfAnOffFeature_IsACall() {
    var call = (PerlCall)((PerlExpressionStatement)PerlGrammarParser.Parse("test.pl", "given(1);").Statements[0]).Expression;
    Assert.Multiple(() => {
      Assert.That(call.Builtin, Is.False);
      Assert.That(call.Arguments, Has.Count.EqualTo(1));
    });
  }

  /// <summary>Scenario: <c>CORE::dump</c> is the builtin the bare word no longer is.</summary>
  [Test]
  public void ACoreDump_Parses() {
    var call = (PerlCall)((PerlExpressionStatement)PerlGrammarParser.Parse("test.pl", "CORE::dump;").Statements[0]).Expression;
    Assert.Multiple(() => {
      Assert.That(call.Name, Is.EqualTo("dump"));
      Assert.That(call.Builtin, Is.True);
    });
  }

  /// <summary>Error paths: the words perl refuses at an operand refuse with the parser's own words.</summary>
  [Test]
  public void TheRefusedWords_Throw() {
    Assert.Multiple(() => {
      Assert.That(Assert.Throws<PerlSyntaxException>(() => PerlGrammarParser.Parse("test.pl", "dump;"))!.Message,
        Does.Contain("dump() must be written as CORE::dump()"));
      Assert.That(Assert.Throws<PerlSyntaxException>(() => PerlGrammarParser.Parse("test.pl", "CORE::foo(1);"))!.Message,
        Does.Contain("CORE::foo is not a keyword"));
      Assert.That(Assert.Throws<PerlUnsupportedException>(() => PerlGrammarParser.Parse("test.pl", "CORE::given(1);"))!.Message,
        Does.Contain("the switch feature (CORE::given)"));
      Assert.That(Assert.Throws<PerlSyntaxException>(() => PerlGrammarParser.Parse("test.pl", "$x = while;"))!.Message,
        Does.Contain("unexpected 'while'"));
    });
  }

  /// <summary>Error path: a bareword a term follows is the ambiguity perl refuses, not a call.</summary>
  [Test]
  public void ABarewordBeforeATerm_Refuses() {
    var error = Assert.Throws<PerlSyntaxException>(() => PerlGrammarParser.Parse("test.pl", "$x = foo 42;"))!;
    Assert.That(error.Message, Does.Contain("bareword \"foo\" followed by a term"));
  }

  /// <summary>Error path: a qualified word before an ambiguous operator needs the module answer perl cannot give.</summary>
  [Test]
  public void AQualifiedBareword_BeforeAnAmbiguousOperator_Refuses() {
    var error = Assert.Throws<PerlUnsupportedException>(() => PerlGrammarParser.Parse("test.pl", "$x = Foo::bar + 1;"))!;
    Assert.That(error.Message, Does.Contain("whose parse depends on"));
  }

  /// <summary>Error path: <c>sub</c> has its own rule; the list word leaves it alone.</summary>
  [Test]
  public void ThePendingKeyword_Sub_IsNoListBuiltin() {
    var error = Assert.Throws<PerlSyntaxException>(() => PerlGrammarParser.Parse("test.pl", "sub;"))!;
    Assert.That(error.Message, Does.Contain("expected a sub body"));
  }

  /// <summary>Scenario: the rooted spelling, the word wearing its trailing colon pair, and the list an indirect object takes.</summary>
  [Test]
  public void TheRootedAndTrailingWords_Parse() {
    var document = PerlGrammarParser.Parse("test.pl", "::foo(1);\n$x = Foo::;\nnew Foo::(2);\nmunge $x sum;");
    Assert.Multiple(() => {
      Assert.That(((PerlCall)((PerlExpressionStatement)document.Statements[0]).Expression).Name, Is.EqualTo("main::foo"));
      Assert.That(((PerlAssign)((PerlExpressionStatement)document.Statements[1]).Expression).Value,
        Is.EqualTo(new PerlString("Foo") { Line = 2, Bareword = true }));
      var trailing = (PerlMethodCall)((PerlExpressionStatement)document.Statements[2]).Expression;
      Assert.That(trailing.Invocant, Is.EqualTo(new PerlString("Foo") { Line = 3, Bareword = true }));
      Assert.That(trailing.Arguments, Has.Count.EqualTo(1));
      var listed = (PerlMethodCall)((PerlExpressionStatement)document.Statements[3]).Expression;
      Assert.That(listed.Arguments, Is.EqualTo(new PerlExpr[] { new PerlString("sum") { Line = 4, Bareword = true } }));
    });
  }

  /// <summary>Scenario: an operator word after the invocant ends the indirect call, leaving the operator to its own tier.</summary>
  [Test]
  public void AnOperatorWord_EndsTheIndirectCall() {
    var binary = (PerlBinary)((PerlExpressionStatement)PerlGrammarParser.Parse("test.pl", "munge $x and 1;").Statements[0]).Expression;
    Assert.Multiple(() => {
      Assert.That(binary.Operator, Is.EqualTo("and"));
      Assert.That(((PerlMethodCall)binary.Left).Arguments, Has.Count.EqualTo(0));
    });
  }

  /// <summary>Scenario: the package statement names the package and switches what the rest of the file says.</summary>
  [Test]
  public void APackage_SwitchesThePackageOfWhatFollows() {
    var document = PerlGrammarParser.Parse("test.pl", "package Foo;\n__PACKAGE__;");
    Assert.Multiple(() => {
      Assert.That(document.Statements[0], Is.EqualTo(new PerlPackage("Foo", null, null) { Line = 1, Package = "main", Integer = false }));
      Assert.That(((PerlExpressionStatement)document.Statements[1]).Expression, Is.EqualTo(new PerlString("Foo") { Line = 2 }));
      Assert.That(document.Statements[1].Package, Is.EqualTo("Foo"));
    });
  }

  /// <summary>Scenario: the block form names its package inside the block and gives it back outside.</summary>
  [Test]
  public void APackageBlock_ScopesItsName() {
    var document = PerlGrammarParser.Parse("test.pl", "__PACKAGE__;\npackage Bar { __PACKAGE__; }\n__PACKAGE__;");
    Assert.Multiple(() => {
      Assert.That(((PerlExpressionStatement)document.Statements[0]).Expression, Is.EqualTo(new PerlString("main") { Line = 1 }));
      var block = (PerlPackage)document.Statements[1];
      Assert.That(block.Name, Is.EqualTo("Bar"));
      Assert.That(block.Body!.Statements, Has.Count.EqualTo(1));
      Assert.That(((PerlExpressionStatement)block.Body.Statements[0]).Expression, Is.EqualTo(new PerlString("Bar") { Line = 2 }));
      Assert.That(block.Body.Statements[0].Package, Is.EqualTo("Bar"));
      Assert.That(document.Statements[2].Package, Is.EqualTo("main"));
    });
  }

  /// <summary>Scenario: the version rides the package statement, in the number and in the v-string spelling.</summary>
  [Test]
  public void APackage_CarriesItsVersion() {
    var document = PerlGrammarParser.Parse("test.pl", "package Foo 1.2;\npackage Baz v2.3;");
    Assert.Multiple(() => {
      Assert.That(((PerlPackage)document.Statements[0]).Version, Is.EqualTo("1.2"));
      Assert.That(((PerlPackage)document.Statements[1]).Version, Is.EqualTo("v2.3"));
    });
  }

  /// <summary>Scenario: the name reads raw, in the apostrophe spelling and rooted at the global package.</summary>
  [Test]
  public void APackage_ReadsItsNameRaw() {
    var document = PerlGrammarParser.Parse("test.pl", "package Foo'Bar;\npackage ::Zork;\npackage 'Deep;");
    Assert.Multiple(() => {
      Assert.That(((PerlPackage)document.Statements[0]).Name, Is.EqualTo("Foo::Bar"));
      Assert.That(((PerlPackage)document.Statements[1]).Name, Is.EqualTo("main::Zork"));
      Assert.That(((PerlPackage)document.Statements[2]).Name, Is.EqualTo("main::Deep"));
    });
  }

  /// <summary>Error path: a package statement without a name refuses with the parser's words.</summary>
  [Test]
  public void APackageNeedsItsName() {
    var error = Assert.Throws<PerlSyntaxException>(() => PerlGrammarParser.Parse("test.pl", "package;"))!;
    Assert.That(error.Message, Does.Contain("package name expected"));
  }

  /// <summary>Scenario: every statement wears the package current at its head and the line of its first token.</summary>
  [Test]
  public void AStatement_WearsItsHead() {
    var document = PerlGrammarParser.Parse("test.pl", "package Foo;\n$x\n= 1;");
    Assert.Multiple(() => {
      Assert.That(document.Statements[0].Package, Is.EqualTo("main"));
      Assert.That(document.Statements[0].Integer, Is.False);
      Assert.That(document.Statements[1].Package, Is.EqualTo("Foo"));
      Assert.That(document.Statements[1].Line, Is.EqualTo(2));
    });
  }

  /// <summary>Error paths: the refusals the bareword decision answers where no call form fits the word.</summary>
  [Test]
  public void TheBarewordRefusals_Throw() {
    Assert.Multiple(() => {
      Assert.That(Assert.Throws<PerlUnsupportedException>(() => PerlGrammarParser.Parse("test.pl", "$x = Foo::bar 42;"))!.Message,
        Does.Contain("followed by a term: a call only if a module"));
      Assert.That(Assert.Throws<PerlUnsupportedException>(() => PerlGrammarParser.Parse("test.pl", "$x = foo { 1 };"))!.Message,
        Does.Contain("the bareword foo followed by '{'"));
      Assert.That(Assert.Throws<PerlSyntaxException>(() => PerlGrammarParser.Parse("test.pl", "$x = foo$bar;"))!.Message,
        Does.Contain("operator"));
    });
  }

  /// <summary>Scenario: the use and no statements, the module named or the perl demanded.</summary>
  [Test]
  public void TheUseStatements_Parse() {
    var document = PerlGrammarParser.Parse("test.pl", "use Foo;\nno Bar;\nuse v5.36;\nuse 5.010;");
    Assert.Multiple(() => {
      Assert.That(document.Statements[0], Is.EqualTo(new PerlUse(false, "Foo", null, null) { Line = 1 }));
      Assert.That(document.Statements[1], Is.EqualTo(new PerlUse(true, "Bar", null, null) { Line = 2 }));
      Assert.That(document.Statements[2], Is.EqualTo(new PerlUse(false, null, "v5.36", null) { Line = 3 }));
      Assert.That(document.Statements[3], Is.EqualTo(new PerlUse(false, null, "5.010", null) { Line = 4 }));
    });
  }

  /// <summary>Scenario: the version after a module rides with it, and a version a comma follows opens the import list instead.</summary>
  [Test]
  public void AModuleVersion_RidesUnlessACommaFollows() {
    var document = PerlGrammarParser.Parse("test.pl", "use Foo 1.2;\nuse Bar v2.3;\nuse Baz 1.4, 3;");
    Assert.Multiple(() => {
      Assert.That(((PerlUse)document.Statements[0]).Version, Is.EqualTo("1.2"));
      Assert.That(((PerlUse)document.Statements[1]).Version, Is.EqualTo("v2.3"));
      Assert.That(((PerlUse)document.Statements[2]).Version, Is.Null);
      Assert.That(((PerlUse)document.Statements[2]).Imports, Is.InstanceOf<PerlList>());
    });
  }

  /// <summary>Scenario: an import list of nothing is the empty import; one item more is not.</summary>
  [Test]
  public void TheEmptyImportList_IsEmpty() {
    var document = PerlGrammarParser.Parse("test.pl", "use Foo ();\nuse Bar (1);");
    Assert.Multiple(() => {
      Assert.That(((PerlUse)document.Statements[0]).EmptyImports, Is.True);
      Assert.That(((PerlUse)document.Statements[1]).EmptyImports, Is.False);
    });
  }

  /// <summary>Scenario: the features the pragmas turn on reach the statements after them, and <c>no feature</c> gives the defaults back.</summary>
  [Test]
  public void TheFeaturePragmas_TurnTheirFeaturesOn() {
    var named = PerlGrammarParser.Parse("test.pl", "use feature say;\nsay;");
    var bundled = PerlGrammarParser.Parse("test.pl", "use v5.10;\nsay;");
    var givenBack = PerlGrammarParser.Parse("test.pl", "use v5.36;\nno feature;\nsay;");
    Assert.Multiple(() => {
      Assert.That(((PerlExpressionStatement)named.Statements[1]).Expression, Is.InstanceOf<PerlCall>());
      Assert.That(((PerlExpressionStatement)bundled.Statements[1]).Expression, Is.InstanceOf<PerlCall>());
      Assert.That(((PerlExpressionStatement)givenBack.Statements[2]).Expression,
        Is.EqualTo(new PerlString("say") { Line = 3, Bareword = true }));
    });
  }

  /// <summary>Error paths: a name the feature list does not carry refuses, save where experimental keeps it out instead.</summary>
  [Test]
  public void TheFeatureNames_RefuseUnknownOnes() {
    Assert.Multiple(() => {
      Assert.That(Assert.Throws<PerlSyntaxException>(() => PerlGrammarParser.Parse("test.pl", "use feature nosuch;"))!.Message,
        Does.Contain("Feature \"nosuch\" is not supported"));
      Assert.DoesNotThrow(() => PerlGrammarParser.Parse("test.pl", "use experimental nosuch;"));
    });
  }

  /// <summary>Scenario: the integer pragma rides the statements between its use and its no.</summary>
  [Test]
  public void APragma_RidesTheStatementsAfterIt() {
    var document = PerlGrammarParser.Parse("test.pl", "use integer;\n$x = 1;\nno integer;\n$y = 2;");
    Assert.Multiple(() => {
      Assert.That(document.Statements[1].Integer, Is.True);
      Assert.That(document.Statements[3].Integer, Is.False);
    });
  }

  /// <summary>Scenario: use constant declares its name and its value, the pair or the hash of pairs.</summary>
  [Test]
  public void AConstantImport_DeclaresItsNames() {
    var (_, constants) = PerlGrammarParser.ParseWithConstants("test.pl", "use constant FOO => 1;\nuse constant { BAR => 2, BAZ => 3 };");
    Assert.That(constants.Keys, Is.EquivalentTo(new[] { "main::FOO", "main::BAR", "main::BAZ" }));
  }

  /// <summary>Error paths: a grammar-changing module refuses, and so does a statement that trails past its version.</summary>
  [Test]
  public void TheUseStatements_Refuse() {
    Assert.Multiple(() => {
      Assert.That(Assert.Throws<PerlUnsupportedException>(() => PerlGrammarParser.Parse("test.pl", "use Switch;"))!.Message,
        Does.Contain("the module Switch, which changes the grammar of the file"));
      Assert.That(Assert.Throws<PerlSyntaxException>(() => PerlGrammarParser.Parse("test.pl", "use;"))!.Message,
        Does.Contain("expected a module name or version"));
      Assert.That(Assert.Throws<PerlSyntaxException>(() => PerlGrammarParser.Parse("test.pl", "use 5.10 trailing;"))!.Message,
        Does.Contain("expected an operator or ';'"));
    });
  }

  /// <summary>Error paths: an unknown import stops every reading whose call hinges on a sub the parser cannot see.</summary>
  [Test]
  public void AnUnknownImport_StopsTheIndirectReadings() {
    Assert.Multiple(() => {
      Assert.That(Assert.Throws<PerlUnsupportedException>(() => PerlGrammarParser.Parse("test.pl", "use Foo;\nmunge $x;"))!.Message,
        Does.Contain("a call only if a module"));
      Assert.That(Assert.Throws<PerlUnsupportedException>(() => PerlGrammarParser.Parse("test.pl", "use Foo;\nmunge - 1;"))!.Message,
        Does.Contain("whose parse depends on whether a module"));
      Assert.That(Assert.Throws<PerlUnsupportedException>(() => PerlGrammarParser.Parse("test.pl", "use Foo;\nnew Bar;"))!.Message,
        Does.Contain("a call only if a module"));
    });
  }

  /// <summary>Scenario: the if statement grows its clauses, and the unless head negates the first test.</summary>
  [Test]
  public void TheIfStatement_GrowsItsClauses() {
    var document = PerlGrammarParser.Parse("test.pl", "if ($x) { 1 } elsif ($y) { 2 } else { 3 }\nunless ($z) { 4 }");
    Assert.Multiple(() => {
      var iff = (PerlIf)document.Statements[0];
      Assert.That(iff.Clauses, Has.Count.EqualTo(2));
      Assert.That(iff.Else, Is.Not.Null);
      Assert.That(iff.Unless, Is.False);
      var unless = (PerlIf)document.Statements[1];
      Assert.That(unless.Clauses, Has.Count.EqualTo(1));
      Assert.That(unless.Else, Is.Null);
      Assert.That(unless.Unless, Is.True);
    });
  }

  /// <summary>Scenario: the loop statement takes its continue block beside the body, and until negates the test.</summary>
  [Test]
  public void TheWhileStatement_TakesItsContinueBlock() {
    var document = PerlGrammarParser.Parse("test.pl", "while ($x) { 1 } continue { 2 }\nuntil ($y) { 3 }");
    Assert.Multiple(() => {
      var loop = (PerlWhile)document.Statements[0];
      Assert.That(loop.Condition, Is.Not.Null);
      Assert.That(loop.Continue, Is.Not.Null);
      Assert.That(loop.Until, Is.False);
      var until = (PerlWhile)document.Statements[1];
      Assert.That(until.Continue, Is.Null);
      Assert.That(until.Until, Is.True);
    });
  }

  /// <summary>Scenario: a condition introduces its lexical, and the lexical lives through the body and the clauses alike.</summary>
  [Test]
  public void ACondition_IntroducesItsLexicals() {
    var document = PerlGrammarParser.Parse("test.pl", "if (my $x = 1) { $x } elsif ($x) { $x }");
    var clause = ((PerlIf)document.Statements[0]).Clauses[0];
    var declared = ((PerlDeclaration)((PerlAssign)clause.Condition).Target).Variables[0];
    var inBody = (PerlVariable)((PerlExpressionStatement)clause.Body.Statements[0]).Expression;
    var inTail = (PerlVariable)((PerlIf)document.Statements[0]).Clauses[1].Condition;
    Assert.Multiple(() => {
      Assert.That(declared.Lexical, Is.Not.Null);
      Assert.That(inBody.Lexical, Is.SameAs(declared.Lexical));
      Assert.That(inTail.Lexical, Is.SameAs(declared.Lexical));
    });
  }

  /// <summary>Error path: a clause word after the else is no longer a clause, and the keyword refuses where a term belongs.</summary>
  [Test]
  public void ATrailingClauseWord_Refuses() {
    var error = Assert.Throws<PerlSyntaxException>(() => PerlGrammarParser.Parse("test.pl", "if (1) { } else { } elsif (2) { }"))!;
    Assert.That(error.Message, Does.Contain("unexpected 'elsif'"));
  }

  /// <summary>Scenario: a foreach binds its loop spec, declarator or plain scalar, and takes its continue block.</summary>
  [Test]
  public void TheForeachLoop_BindsItsLoopVariables() {
    var document = PerlGrammarParser.Parse("test.pl",
      "for my $x (@a) { $x }\nforeach my ($a, $b) (@pairs) { }\nfor $i (1..3) { } continue { }");
    var one = (PerlForeach)document.Statements[0];
    var pair = (PerlForeach)document.Statements[1];
    var plain = (PerlForeach)document.Statements[2];
    Assert.Multiple(() => {
      Assert.That(one.Declarator, Is.EqualTo(PerlDeclarator.My));
      Assert.That(one.Variables, Has.Count.EqualTo(1));
      Assert.That(one.Variables[0].Lexical, Is.Not.Null);
      var inBody = (PerlVariable)((PerlExpressionStatement)one.Body.Statements[0]).Expression;
      Assert.That(inBody.Lexical, Is.SameAs(one.Variables[0].Lexical));
      Assert.That(pair.Declarator, Is.EqualTo(PerlDeclarator.My));
      Assert.That(pair.Variables, Has.Count.EqualTo(2));
      Assert.That(plain.Declarator, Is.Null);
      Assert.That(plain.Variables, Has.Count.EqualTo(1));
      Assert.That(plain.Variables[0].Lexical, Is.Null);
      Assert.That(plain.Continue, Is.Not.Null);
    });
  }

  /// <summary>Scenario: the C-style loop reads its three parts, and each separator introduces what ran before it.</summary>
  [Test]
  public void TheCStyleLoop_RunsItsThreeParts() {
    var document = PerlGrammarParser.Parse("test.pl", "for (my $i = 0; $i < 3; $i) { $i }\nfor (;;) { }");
    var cfor = (PerlCFor)document.Statements[0];
    var open = (PerlCFor)document.Statements[1];
    var declared = ((PerlDeclaration)((PerlAssign)cfor.Init!).Target).Variables[0];
    Assert.Multiple(() => {
      Assert.That(((PerlVariable)((PerlBinary)cfor.Condition!).Left).Lexical, Is.SameAs(declared.Lexical));
      Assert.That(((PerlVariable)cfor.Step!).Lexical, Is.SameAs(declared.Lexical));
      var inBody = (PerlVariable)((PerlExpressionStatement)cfor.Body.Statements[0]).Expression;
      Assert.That(inBody.Lexical, Is.SameAs(declared.Lexical));
      Assert.That(open.Init, Is.Null);
      Assert.That(open.Condition, Is.Null);
      Assert.That(open.Step, Is.Null);
      Assert.That(open.Body.Statements, Is.Empty);
    });
  }

  /// <summary>Scenario: a list with no loop spec is the implicit-topic foreach, the empty list and all.</summary>
  [Test]
  public void TheImplicitTopicForeach_RunsOnTheList() {
    var document = PerlGrammarParser.Parse("test.pl", "for (1..10) { }\nfor () { }");
    var range = (PerlForeach)document.Statements[0];
    var empty = (PerlForeach)document.Statements[1];
    Assert.Multiple(() => {
      Assert.That(range.Variables, Is.Empty);
      Assert.That(range.Declarator, Is.Null);
      Assert.That(range.List, Is.InstanceOf<PerlBinary>());
      Assert.That(((PerlList)empty.List).Parenthesized, Is.True);
      Assert.That(((PerlList)empty.List).Items, Is.Empty);
    });
  }

  /// <summary>Scenario: the loop variable list piles its separators, and an empty list runs the loop zero times.</summary>
  [Test]
  public void TheLoopList_PilesItsSeparators() {
    var document = PerlGrammarParser.Parse("test.pl", "for my (, $a ,, $b ,) (@x) { }\nfor my $x () { }");
    var piled = (PerlForeach)document.Statements[0];
    var zero = (PerlForeach)document.Statements[1];
    Assert.Multiple(() => {
      Assert.That(piled.Variables, Has.Count.EqualTo(2));
      Assert.That(zero.Variables, Has.Count.EqualTo(1));
      Assert.That(zero.List, Is.InstanceOf<PerlList>());
      Assert.That(((PerlList)zero.List).Items, Is.Empty);
    });
  }

  /// <summary>Error paths: refaliasing, a non-scalar loop variable and a header without its paren all refuse.</summary>
  [Test]
  public void TheLoop_RefusesWhatPerlRefuses() {
    Assert.Multiple(() => {
      Assert.That(Assert.Throws<PerlUnsupportedException>(() => PerlGrammarParser.Parse("test.pl", "for \\(my ($x, $y)) (%h) { }"))!.Message,
        Does.Contain("foreach with a reference alias (refaliasing)"));
      Assert.That(Assert.Throws<PerlSyntaxException>(() => PerlGrammarParser.Parse("test.pl", "for my $1 (@x) { }"))!.Message,
        Does.Contain("a scalar loop variable"));
      Assert.That(Assert.Throws<PerlSyntaxException>(() => PerlGrammarParser.Parse("test.pl", "for foo;"))!.Message,
        Does.Contain("expected '('"));
    });
  }

  /// <summary>Scenario: every phase name opens a block that declares in a unit of its own.</summary>
  [Test]
  public void ThePhaseBlocks_WrapTheirUnits() {
    var document = PerlGrammarParser.Parse("test.pl", "BEGIN { 1 }\nEND { }\nINIT { }\nCHECK { }\nUNITCHECK { }");
    Assert.Multiple(() => {
      Assert.That(((PerlPhaseBlock)document.Statements[0]).Phase, Is.EqualTo("BEGIN"));
      Assert.That(((PerlPhaseBlock)document.Statements[0]).Body.Statements, Has.Count.EqualTo(1));
      Assert.That(((PerlPhaseBlock)document.Statements[1]).Phase, Is.EqualTo("END"));
      Assert.That(((PerlPhaseBlock)document.Statements[2]).Phase, Is.EqualTo("INIT"));
      Assert.That(((PerlPhaseBlock)document.Statements[3]).Phase, Is.EqualTo("CHECK"));
      Assert.That(((PerlPhaseBlock)document.Statements[4]).Phase, Is.EqualTo("UNITCHECK"));
    });
  }

  /// <summary>
  /// Scenario: a BEGIN that loads code defines subs the parse cannot see, and the readings that hinge
  /// on them stop; a BEGIN that only calls the harness harmless defines nothing, and they ride.
  /// </summary>
  [Test]
  public void ABeginBlock_WeighsWhatItLeavesBehind() {
    Assert.Multiple(() => {
      Assert.That(Assert.Throws<PerlUnsupportedException>(() => PerlGrammarParser.Parse("test.pl", "BEGIN { require($path); }\nmunge $x;"))!.Message,
        Does.Contain("a call only if a module"));
      Assert.That(PerlGrammarParser.Parse("test.pl", "BEGIN { plan(1); }\nmunge $x;").Statements, Has.Count.EqualTo(2));
    });
  }

  /// <summary>Scenario: the try statement binds its catch variable in the catch's own scope and takes its finally.</summary>
  [Test]
  public void TheTryStatement_TakesCatchAndFinally() {
    var document = PerlGrammarParser.Parse("test.pl", "use feature try;\ntry { 1 } catch ($e) { $e } finally { 2 }\ntry { 3 } finally { 4 }");
    var both = (PerlTry)document.Statements[1];
    var onlyFinally = (PerlTry)document.Statements[2];
    Assert.Multiple(() => {
      Assert.That(both.CatchVariable!.Lexical, Is.Not.Null);
      var inCatch = (PerlVariable)((PerlExpressionStatement)both.Catch!.Statements[0]).Expression;
      Assert.That(inCatch.Lexical, Is.SameAs(both.CatchVariable.Lexical));
      Assert.That(both.Finally, Is.Not.Null);
      Assert.That(onlyFinally.CatchVariable, Is.Null);
      Assert.That(onlyFinally.Finally, Is.Not.Null);
    });
  }

  /// <summary>Error paths: a try with no handler and a catch variable that is no scalar refuse with the parser's words.</summary>
  [Test]
  public void TheTry_RefusesWhatPerlRefuses() {
    Assert.Multiple(() => {
      Assert.That(Assert.Throws<PerlSyntaxException>(() => PerlGrammarParser.Parse("test.pl", "use feature try;\ntry { 1 }"))!.Message,
        Does.Contain("try requires catch or finally"));
      Assert.That(Assert.Throws<PerlSyntaxException>(() => PerlGrammarParser.Parse("test.pl", "use feature try;\ntry { } catch (foo) { }"))!.Message,
        Does.Contain("a scalar variable"));
    });
  }

  /// <summary>Scenario: defer rides with its feature.</summary>
  [Test]
  public void ADeferBlock_DefersWithItsFeature() {
    var defer = (PerlDefer)PerlGrammarParser.Parse("test.pl", "use feature defer;\ndefer { 1 }").Statements[1];
    Assert.That(defer.Body.Statements, Has.Count.EqualTo(1));
  }

  /// <summary>Scenario: a constant sub is a known sub, and its word calls with nothing wherever it stands.</summary>
  [Test]
  public void AConstantSub_CallsWithoutArguments() {
    var document = PerlGrammarParser.Parse("test.pl", "use constant SIX => 6;\nmy $x = SIX + 1;\nSIX;");
    var assign = (PerlAssign)((PerlExpressionStatement)document.Statements[1]).Expression;
    var call = (PerlCall)((PerlBinary)assign.Value).Left;
    var bare = (PerlCall)((PerlExpressionStatement)document.Statements[2]).Expression;
    Assert.Multiple(() => {
      Assert.That(call.Name, Is.EqualTo("SIX"));
      Assert.That(call.Arguments, Has.Count.EqualTo(0));
      Assert.That(bare.Name, Is.EqualTo("SIX"));
    });
  }

  /// <summary>Scenario: an exported sub without a prototype takes the command list perl would hand it.</summary>
  [Test]
  public void AnExportedSub_TakesItsCommandList() {
    var call = (PerlCall)((PerlExpressionStatement)PerlGrammarParser.Parse("test.pl", "use Cwd;\ncwd $path, $flags;").Statements[1]).Expression;
    Assert.Multiple(() => {
      Assert.That(call.Name, Is.EqualTo("cwd"));
      Assert.That(call.Arguments, Has.Count.EqualTo(2));
    });
  }

  /// <summary>Scenario: the <c>&amp;</c> at a prototype's head turns the brace into a block argument, the list behind it.</summary>
  [Test]
  public void APrototypedExport_TakesItsBlockArgument() {
    var document = PerlGrammarParser.Parse("test.pl", "use List::Util reduce;\nreduce { $a + $b } @x;\nreduce { $a };");
    var blocky = (PerlCall)((PerlExpressionStatement)document.Statements[1]).Expression;
    var alone = (PerlCall)((PerlExpressionStatement)document.Statements[2]).Expression;
    Assert.Multiple(() => {
      Assert.That(blocky.Name, Is.EqualTo("reduce"));
      Assert.That(blocky.Arguments, Has.Count.EqualTo(2));
      Assert.That(blocky.Arguments![0], Is.InstanceOf<PerlAnonSub>());
      Assert.That(alone.Arguments, Has.Count.EqualTo(1));
    });
  }

  /// <summary>
  /// Error path and shapes: an export of unknown prototype refuses a block call, a spaceless arrow makes
  /// the prototyped word the class name it calls, and a word before a comma stays a bareword.
  /// </summary>
  [Test]
  public void TheKnownWord_RefusesTheUnknownBlockAndYieldsToTheArrow() {
    Assert.Multiple(() => {
      Assert.That(Assert.Throws<PerlUnsupportedException>(() => PerlGrammarParser.Parse("test.pl", "use Storable;\nstore { };"))!.Message,
        Does.Contain("whose prototype is not known"));
      var chain = (PerlMethodCall)((PerlExpressionStatement)PerlGrammarParser.Parse("test.pl", "use List::Util reduce;\nreduce->file;").Statements[1]).Expression;
      Assert.That(((PerlString)chain.Invocant).Bareword, Is.True);
      Assert.That(((PerlString)chain.Invocant).Value, Is.EqualTo("reduce"));
    });
  }

  /// <summary>
  /// Scenario: once the builtins arrive as subs, the word stops being an indirect method and takes
  /// the unary call its prototype says; before them the only reading there is the invocant one.
  /// </summary>
  [Test]
  public void ARegisteredBuiltin_CallsAsASub() {
    var indirect = (PerlMethodCall)((PerlExpressionStatement)PerlGrammarParser.Parse("test.pl", "weaken $y;").Statements[0]).Expression;
    var known = (PerlCall)((PerlExpressionStatement)PerlGrammarParser.Parse("test.pl", "use v5.42;\nweaken $y;").Statements[1]).Expression;
    Assert.Multiple(() => {
      Assert.That(indirect.Name, Is.EqualTo("weaken"));
      Assert.That(known.Builtin, Is.False);
      Assert.That(known.Name, Is.EqualTo("weaken"));
      Assert.That(known.Arguments, Has.Count.EqualTo(1));
    });
  }

  /// <summary>Error paths: the switch and class feature words and format refuse at the statement head.</summary>
  [Test]
  public void TheFeatureWords_Refuse() {
    Assert.Multiple(() => {
      Assert.That(Assert.Throws<PerlUnsupportedException>(() => PerlGrammarParser.Parse("test.pl", "use feature switch;\ngiven ($x) { }"))!.Message,
        Does.Contain("the switch feature (given)"));
      Assert.That(Assert.Throws<PerlUnsupportedException>(() => PerlGrammarParser.Parse("test.pl", "use feature switch;\nwhen ($x) { }"))!.Message,
        Does.Contain("the switch feature (when)"));
      Assert.That(Assert.Throws<PerlUnsupportedException>(() => PerlGrammarParser.Parse("test.pl", "use feature class;\nfield $x;"))!.Message,
        Does.Contain("the class feature (field)"));
      Assert.That(Assert.Throws<PerlUnsupportedException>(() => PerlGrammarParser.Parse("test.pl", "format;\n"))!.Message,
        Does.Contain("format"));
    });
  }

  /// <summary>Scenario: a named sub declares in a unit of its own and rides the document's definitions.</summary>
  [Test]
  public void ANamedSub_DeclaresItsUnit() {
    var document = PerlGrammarParser.Parse("test.pl", "sub foo { 1 }\nsub bar;");
    var named = (PerlSubDeclaration)document.Statements[0];
    var forward = (PerlSubDeclaration)document.Statements[1];
    Assert.Multiple(() => {
      Assert.That(named.Name, Is.EqualTo("main::foo"));
      Assert.That(named.Sub.Body, Is.Not.Null);
      Assert.That(named.Sub.Unit.Name, Is.EqualTo("main::foo"));
      Assert.That(named.Sub.Unit.Outer, Is.SameAs(document.Program));
      Assert.That(forward.Sub.Body, Is.Null);
      Assert.That(document.Subs, Has.Count.EqualTo(1));
      Assert.That(document.Subs[0].Name, Is.EqualTo("main::foo"));
    });
  }

  /// <summary>Scenario: the head's attributes keep their order, and a prototype attribute outranks the paren.</summary>
  [Test]
  public void ANamedSub_WearsItsAttributes() {
    var sub = ((PerlSubDeclaration)PerlGrammarParser.Parse("test.pl", "sub foo :const :prototype($$) { 1 }").Statements[0]).Sub;
    Assert.Multiple(() => {
      Assert.That(sub.Attributes, Is.EqualTo(new[] { "const", "prototype($$)" }));
      Assert.That(sub.Prototype, Is.EqualTo("$$"));
    });
  }

  /// <summary>
  /// Scenario: an empty prototype over a body of one constant expression folds the sub into a constant —
  /// out of the definitions and into the constants, where its word calls it.
  /// </summary>
  [Test]
  public void AConstantSub_FoldsToItsValue() {
    var (document, constants) = PerlGrammarParser.ParseWithConstants("test.pl", "sub SIX :prototype() { 6 }\nmy $x = SIX;");
    var call = (PerlCall)((PerlAssign)((PerlExpressionStatement)document.Statements[1]).Expression).Value;
    Assert.Multiple(() => {
      Assert.That(constants.Keys, Does.Contain("main::SIX"));
      Assert.That(document.Subs, Is.Empty);
      Assert.That(call.Arguments, Has.Count.EqualTo(0));
    });
  }

  /// <summary>Scenario: the registry entry lands before the body reads, so the definition answers its own call.</summary>
  [Test]
  public void ANamedSub_RecursesThroughItsOwnName() {
    var body = ((PerlSubDeclaration)PerlGrammarParser.Parse("test.pl", "sub fact { fact $n }").Statements[0]).Sub.Body!;
    var inner = (PerlCall)((PerlExpressionStatement)body.Statements[0]).Expression;
    Assert.Multiple(() => {
      Assert.That(inner.Name, Is.EqualTo("fact"));
      Assert.That(inner.Arguments, Has.Count.EqualTo(1));
    });
  }

  /// <summary>Scenario: the anonymous sub takes its unit's place in the outer pad; Error path: without a body it is no sub.</summary>
  [Test]
  public void AnAnonSub_RidesTheOuterPad() {
    var document = PerlGrammarParser.Parse("test.pl", "my $f = sub { 1 };");
    var anon = (PerlAnonSub)((PerlAssign)((PerlExpressionStatement)document.Statements[0]).Expression).Value;
    Assert.Multiple(() => {
      Assert.That(anon.Sub.Unit.Name, Is.Empty);
      Assert.That(document.Program.Pad, Has.Some.InstanceOf<PerlUnit>());
      Assert.That(Assert.Throws<PerlSyntaxException>(() => PerlGrammarParser.Parse("test.pl", "my $f = sub 1;"))!.Message,
        Does.Contain("a sub body"));
    });
  }

  /// <summary>Scenario: the old phase handler is a phase block, not a sub; AUTOLOAD and DESTROY are subs of their own name.</summary>
  [Test]
  public void ThePhaseHandler_AndTheSpecialNames() {
    var document = PerlGrammarParser.Parse("test.pl", "sub BEGIN { 1 }\nAUTOLOAD { 1 }\nDESTROY { }");
    Assert.Multiple(() => {
      Assert.That(((PerlPhaseBlock)document.Statements[0]).Phase, Is.EqualTo("BEGIN"));
      Assert.That(((PerlSubDeclaration)document.Statements[1]).Name, Is.EqualTo("main::AUTOLOAD"));
      Assert.That(((PerlSubDeclaration)document.Statements[2]).Name, Is.EqualTo("main::DESTROY"));
    });
  }

  /// <summary>
  /// Scenario: under the feature the paren reads as a signature — named lexicals visible in the body,
  /// defaults kept, the slurpy last. Error paths: perl's two orders it will not accept.
  /// </summary>
  [Test]
  public void TheSignature_ParametersItsSub() {
    var document = PerlGrammarParser.Parse("test.pl", "use v5.36;\nsub f ($x, $y = 2, @rest) { $x }");
    var sub = ((PerlSubDeclaration)document.Statements[1]).Sub;
    var inBody = (PerlVariable)((PerlExpressionStatement)sub.Body!.Statements[0]).Expression;
    Assert.Multiple(() => {
      Assert.That(sub.Signature, Has.Count.EqualTo(3));
      Assert.That(sub.Signature![0].Variable, Is.Not.Null);
      Assert.That(sub.Signature[1].DefaultOperator, Is.EqualTo("="));
      Assert.That(sub.Signature[2].Variable!.Name, Is.EqualTo("rest"));
      Assert.That(inBody.Lexical, Is.Not.Null);
      Assert.That(Assert.Throws<PerlSyntaxException>(() => PerlGrammarParser.Parse("test.pl", "use v5.36;\nsub f (@x, $y) { }"))!.Message,
        Does.Contain("Slurpy parameter not last"));
      Assert.That(Assert.Throws<PerlSyntaxException>(() => PerlGrammarParser.Parse("test.pl", "use v5.36;\nsub f ($x = 1, $y) { }"))!.Message,
        Does.Contain("Mandatory parameter follows optional parameter"));
    });
  }

  /// <summary>
  /// Scenario: a name already rooted keeps its package, a prototype with slots keeps the sub out of the
  /// constants, and the anonymous form takes the signature too.
  /// </summary>
  [Test]
  public void TheSub_KeepsRootedNamesAndPrototypedConstants() {
    var document = PerlGrammarParser.Parse("test.pl", "use v5.36;\nsub P::q { 1 }\nsub SEVEN :prototype($) { 7 }\nmy $f = sub ($x) { $x };");
    var anon = (PerlAnonSub)((PerlAssign)((PerlExpressionStatement)document.Statements[3]).Expression).Value;
    Assert.Multiple(() => {
      Assert.That(((PerlSubDeclaration)document.Statements[1]).Name, Is.EqualTo("P::q"));
      Assert.That(document.Subs, Has.Count.EqualTo(2));
      Assert.That(anon.Sub.Signature, Has.Count.EqualTo(1));
    });
  }

  /// <summary>Scenario: the single-quoted string keeps what it reads; only the backslash and the delimiter lose theirs.</summary>
  [Test]
  public void ASingleQuotedString_StandsAsItReads() {
    var document = PerlGrammarParser.Parse("test.pl", "my $s = 'abc';\nmy $t = 'a\\nb';\nmy $u = q(x y);\nmy $v = 'don\\'t';");
    PerlExpr Value(int index) => ((PerlAssign)((PerlExpressionStatement)document.Statements[index]).Expression).Value;
    Assert.Multiple(() => {
      Assert.That(((PerlString)Value(0)).Value, Is.EqualTo("abc"));
      Assert.That(((PerlString)Value(1)).Value, Is.EqualTo("a\\nb"));
      Assert.That(((PerlString)Value(2)).Value, Is.EqualTo("x y"));
      Assert.That(((PerlString)Value(3)).Value, Is.EqualTo("don't"));
    });
  }

  /// <summary>Scenario: the double-quoted string processes its escapes, numeric and control alike.</summary>
  [Test]
  public void ADoubleQuotedString_ProcessesItsEscapes() {
    var document = PerlGrammarParser.Parse("test.pl", """
      my $s = "a\nb";
      my $t = "\x41\o{101}\N{U+41}";
      my $u = "\101\cA";
      my $v = "\q";
      """);
    PerlExpr Value(int index) => ((PerlAssign)((PerlExpressionStatement)document.Statements[index]).Expression).Value;
    Assert.Multiple(() => {
      Assert.That(((PerlString)Value(0)).Value, Is.EqualTo("a\nb"));
      Assert.That(((PerlString)Value(1)).Value, Is.EqualTo("AAA"));
      Assert.That(((PerlString)Value(2)).Value, Is.EqualTo("A\u0001"));
      Assert.That(((PerlString)Value(3)).Value, Is.EqualTo("q"));
    });
  }

  /// <summary>Scenario: the double-quoted string interpolates its variables, resolving the lexicals declared before it.</summary>
  [Test]
  public void ADoubleQuotedString_InterpolatesItsVariables() {
    var document = PerlGrammarParser.Parse("test.pl", "my $n = 1;\nmy $s = \"x$n\";\nmy $d = \"$1$|\";");
    var interpolated = (PerlInterpolation)((PerlAssign)((PerlExpressionStatement)document.Statements[1]).Expression).Value;
    var specials = (PerlInterpolation)((PerlAssign)((PerlExpressionStatement)document.Statements[2]).Expression).Value;
    var named = (PerlVariable)interpolated.Parts[1];
    Assert.Multiple(() => {
      Assert.That(interpolated.Parts, Has.Count.EqualTo(2));
      Assert.That(((PerlString)interpolated.Parts[0]).Value, Is.EqualTo("x"));
      Assert.That(named.Name, Is.EqualTo("n"));
      Assert.That(named.Lexical, Is.Not.Null);
      Assert.That(((PerlVariable)specials.Parts[0]).Name, Is.EqualTo("1"));
      Assert.That(((PerlVariable)specials.Parts[1]).Name, Is.EqualTo("|"));
    });
  }

  /// <summary>Scenario: the case escapes group their runs; the upper one becomes a call, the upper-first one the letter itself.</summary>
  [Test]
  public void TheCaseEscapes_GroupTheirRuns() {
    var grouped = (PerlInterpolation)((PerlAssign)((PerlExpressionStatement)
      PerlGrammarParser.Parse("test.pl", "my $s = \"a\\Ub\\Ec\";").Statements[0]).Expression).Value;
    var upperFirst = (PerlString)((PerlAssign)((PerlExpressionStatement)
      PerlGrammarParser.Parse("test.pl", "my $s = \"\\uab\";").Statements[0]).Expression).Value;
    Assert.Multiple(() => {
      Assert.That(grouped.Parts, Has.Count.EqualTo(3));
      Assert.That(((PerlCall)grouped.Parts[1]).Name, Is.EqualTo("uc"));
      Assert.That(((PerlString)grouped.Parts[2]).Value, Is.EqualTo("c"));
      Assert.That(upperFirst.Value, Is.EqualTo("Ab"));
    });
  }

  /// <summary>Scenario: an interpolated array rides the join of the list separator.</summary>
  [Test]
  public void AnArrayInterpolation_JoinsIt() {
    var interpolated = (PerlInterpolation)((PerlAssign)((PerlExpressionStatement)
      PerlGrammarParser.Parse("test.pl", "my @a;\nmy $s = \"v@a\";").Statements[1]).Expression).Value;
    var join = (PerlCall)interpolated.Parts[1];
    Assert.Multiple(() => {
      Assert.That(join.Name, Is.EqualTo("join"));
      Assert.That(join.Arguments![1], Is.InstanceOf<PerlVariable>());
    });
  }

  /// <summary>Scenario: the word list quotes its words, and a subscript slices it — perl's one list literal.</summary>
  [Test]
  public void AQuotedWords_ListsItsWords() {
    var document = PerlGrammarParser.Parse("test.pl", "my @w = qw(a b c);\nmy $s = qw(a b)[1];\nmy @e = qw()[];");
    var slice = (PerlSlice)((PerlAssign)((PerlExpressionStatement)document.Statements[1]).Expression).Value;
    var empty = (PerlSlice)((PerlAssign)((PerlExpressionStatement)document.Statements[2]).Expression).Value;
    Assert.Multiple(() => {
      Assert.That(((PerlWords)((PerlAssign)((PerlExpressionStatement)document.Statements[0]).Expression).Value).Words,
        Is.EqualTo(new[] { "a", "b", "c" }));
      Assert.That(slice.Aggregate, Is.InstanceOf<PerlWords>());
      Assert.That(slice.Indexes, Is.InstanceOf<PerlNumber>());
      Assert.That(((PerlList)empty.Indexes).Items, Is.Empty);
    });
  }

  /// <summary>Scenario: the backquote and qx command, single-quoted delimiters keeping their text plain.</summary>
  [Test]
  public void AQuotedCommand_BackquotesIt() {
    var document = PerlGrammarParser.Parse("test.pl", "my $o = `ls`;\nmy $p = qx'ls';");
    var interpolated = (PerlCommand)((PerlAssign)((PerlExpressionStatement)document.Statements[0]).Expression).Value;
    var plain = (PerlCommand)((PerlAssign)((PerlExpressionStatement)document.Statements[1]).Expression).Value;
    Assert.Multiple(() => {
      Assert.That(interpolated.Command, Is.InstanceOf<PerlString>());
      Assert.That(plain.Command, Is.InstanceOf<PerlString>());
    });
  }

  /// <summary>Scenario: the quote-like patterns keep their keyword and flags; the bare forms ride a statement.</summary>
  [Test]
  public void APatternQuoted_MatchesIt() {
    var document = PerlGrammarParser.Parse("test.pl", "my $m = m/foo/i;\nmy $r = qr/a/;\nm/bar/;");
    var match = (PerlPattern)((PerlAssign)((PerlExpressionStatement)document.Statements[0]).Expression).Value;
    var compiled = (PerlPattern)((PerlAssign)((PerlExpressionStatement)document.Statements[1]).Expression).Value;
    Assert.Multiple(() => {
      Assert.That(match.Kind, Is.EqualTo("m"));
      Assert.That(match.Flags, Is.EqualTo("i"));
      Assert.That(((PerlString)match.Pattern).Value, Is.EqualTo("foo"));
      Assert.That(compiled.Kind, Is.EqualTo("qr"));
      Assert.That(document.Statements[2] switch { PerlExpressionStatement { Expression: PerlPattern } => true, _ => false }, Is.True);
    });
  }

  /// <summary>Scenario: the substitution carries its replacement, and the e flag re-parses it as code.</summary>
  [Test]
  public void ASubstitution_ReplacesItsMatch() {
    var plain = (PerlPattern)((PerlAssign)((PerlExpressionStatement)
      PerlGrammarParser.Parse("test.pl", "my $b = s/a/b/;").Statements[0]).Expression).Value;
    var evaluated = (PerlPattern)((PerlAssign)((PerlExpressionStatement)
      PerlGrammarParser.Parse("test.pl", "my $c = s/a/b/e;").Statements[0]).Expression).Value;
    Assert.Multiple(() => {
      Assert.That(plain.Kind, Is.EqualTo("s"));
      Assert.That(((PerlString)plain.Replacement!).Value, Is.EqualTo("b"));
      Assert.That(evaluated.Replacement, Is.InstanceOf<PerlDoBlock>());
      Assert.That(((PerlDoBlock)evaluated.Replacement!).Body.Statements, Has.Count.EqualTo(1));
    });
  }

  /// <summary>Scenario: the transliteration is all plain text on both sides.</summary>
  [Test]
  public void ATransliteration_TranslatesItsRanges() {
    var transliteration = (PerlPattern)((PerlAssign)((PerlExpressionStatement)
      PerlGrammarParser.Parse("test.pl", "my $t = tr/a-z/A-Z/;").Statements[0]).Expression).Value;
    Assert.Multiple(() => {
      Assert.That(transliteration.Kind, Is.EqualTo("tr"));
      Assert.That(((PerlString)transliteration.Pattern).Value, Is.EqualTo("a-z"));
      Assert.That(((PerlString)transliteration.Replacement!).Value, Is.EqualTo("A-Z"));
    });
  }

  /// <summary>Scenario: the heredoc runs to its terminator and interpolates unless the terminator was quoted.</summary>
  [Test]
  public void AHereDocument_RunsToItsTerminator() {
    var document = PerlGrammarParser.Parse("test.pl", "my $n = 2;\nmy $s = <<EOT;\nhello $n\nEOT\nmy $x = <<'RAW';\nno $interp\nRAW\n");
    var interpolated = (PerlInterpolation)((PerlAssign)((PerlExpressionStatement)document.Statements[1]).Expression).Value;
    var raw = (PerlString)((PerlAssign)((PerlExpressionStatement)document.Statements[2]).Expression).Value;
    Assert.Multiple(() => {
      Assert.That(((PerlString)interpolated.Parts[0]).Value, Is.EqualTo("hello "));
      Assert.That(((PerlVariable)interpolated.Parts[1]).Lexical, Is.Not.Null);
      Assert.That(raw.Value, Is.EqualTo("no $interp\n"));
    });
  }

  /// <summary>Scenario: the subscripted and dereferenced interpolations build elements, slices and dereferences.</summary>
  [Test]
  public void AnInterpolatedSubscript_TakesItsBrackets() {
    var document = PerlGrammarParser.Parse("test.pl", "my %h;\nmy @a;\nmy $r;\nmy $e = \"$h{k}\";\nmy $s = \"@a[0]\";\nmy $d = \"$$r\";");
    var element = (PerlElement)((PerlInterpolation)((PerlAssign)((PerlExpressionStatement)document.Statements[3]).Expression).Value).Parts[0];
    var sliceInterpolated = (PerlInterpolation)((PerlAssign)((PerlExpressionStatement)document.Statements[4]).Expression).Value;
    var slice = (PerlSlice)((PerlCall)sliceInterpolated.Parts[0]).Arguments![1];
    var deref = (PerlDeref)((PerlInterpolation)((PerlAssign)((PerlExpressionStatement)document.Statements[5]).Expression).Value).Parts[0];
    Assert.Multiple(() => {
      Assert.That(((PerlString)element.Index).Bareword, Is.True);
      Assert.That(slice.Indexes, Is.InstanceOf<PerlNumber>());
      Assert.That(deref.Reference, Is.InstanceOf<PerlVariable>());
    });
  }

  /// <summary>Scenario: the quoted word rides a use import list, no longer blocked behind the strings.</summary>
  [Test]
  public void AQuotedImport_RidesTheUse() {
    var use = (PerlUse)PerlGrammarParser.Parse("test.pl", "use List::Util 'reduce';").Statements[0];
    Assert.Multiple(() => {
      Assert.That(use.Module, Is.EqualTo("List::Util"));
      Assert.That(((PerlString)use.Imports!).Value, Is.EqualTo("reduce"));
    });
  }

  /// <summary>Error paths: what perl refuses about its strings, refused at the same point with the same words.</summary>
  [Test]
  public void TheStrings_Refuse() {
    Assert.Multiple(() => {
      Assert.That(Assert.Throws<PerlSyntaxException>(() => PerlGrammarParser.Parse("test.pl", "my $s = \"abc;"))!.Message,
        Does.Contain("terminator"));
      Assert.That(Assert.Throws<PerlSyntaxException>(() => PerlGrammarParser.Parse("test.pl", "my $s = \"abc$\";"))!.Message,
        Does.Contain("Final $"));
      Assert.That(Assert.Throws<PerlUnsupportedException>(() => PerlGrammarParser.Parse("test.pl", """my $s = "\N{ALBATROSS}";"""))!.Message,
        Does.Contain("named character"));
      Assert.That(Assert.Throws<PerlUnsupportedException>(() => PerlGrammarParser.Parse("test.pl", "my $s = s/a/b/ee;"))!.Message,
        Does.Contain("s///ee"));
      Assert.That(Assert.Throws<PerlSyntaxException>(() => PerlGrammarParser.Parse("test.pl", """my $s = "${";"""))!.Message,
        Does.Contain("Missing right curly"));
      Assert.That(Assert.Throws<PerlSyntaxException>(() => PerlGrammarParser.Parse("test.pl", "my $s = \"str\"[0];"))!.Message,
        Does.Contain("expected an operator or ';'"));
    });
  }

  /// <summary>Scenario: the plain cast — the sigil over the scalar it dereferences, at its own line.</summary>
  [Test]
  public void ASimpleCast_DereferencesItsScalar() {
    var document = PerlGrammarParser.Parse("test.pl", "$$r;");
    Assert.That(document.Statements, Is.EqualTo(new PerlStatement[] {
      new PerlExpressionStatement(new PerlDeref('$', new PerlVariable('$', "r", null) { Line = 1 }) { Line = 1 }) { Line = 1 },
    }));
  }

  /// <summary>Scenario: the block operand of a cast collapses to its lone expression, as <c>ParseDerefBlock</c> collapses it.</summary>
  [Test]
  public void ABlockCast_TakesItsBlockAsOperand() {
    var document = PerlGrammarParser.Parse("test.pl", "@{$x};");
    Assert.That(document.Statements, Is.EqualTo(new PerlStatement[] {
      new PerlExpressionStatement(new PerlDeref('@', new PerlVariable('$', "x", null) { Line = 1 }) { Line = 1 }) { Line = 1 },
    }));
  }

  /// <summary>Scenario: a multi-statement block operand stays a block — the reference is its last value.</summary>
  [Test]
  public void ABlockCast_KeepsItsMultipleStatements() {
    var document = PerlGrammarParser.Parse("test.pl", "@{ 1; $x };");
    var deref = (PerlDeref)((PerlExpressionStatement)document.Statements[0]).Expression;
    Assert.That(deref.Reference, Is.InstanceOf<PerlDoBlock>());
  }

  /// <summary>Scenario: a scalar cast subscripted with brackets reads as an element of the dereferenced array.</summary>
  [Test]
  public void ASubscriptedCast_TakesItsElement() {
    var document = PerlGrammarParser.Parse("test.pl", "$$r[0];");
    Assert.That(document.Statements, Is.EqualTo(new PerlStatement[] {
      new PerlExpressionStatement(new PerlElement(
        new PerlDeref('@', new PerlVariable('$', "r", null) { Line = 1 }) { Line = 1 },
        new PerlNumber(PerlNumeric.Of(0L)) { Line = 1 }, false) { Line = 1 }) { Line = 1 },
    }));
  }

  /// <summary>Scenario: the hash slice of a percent cast — tight brace, key-value slice of the dereferenced hash.</summary>
  [Test]
  public void AHashCast_SlicesItsKeys() {
    var document = PerlGrammarParser.Parse("test.pl", "%$h{k};");
    Assert.That(document.Statements, Is.EqualTo(new PerlStatement[] {
      new PerlExpressionStatement(new PerlSlice(
        new PerlDeref('%', new PerlVariable('$', "h", null) { Line = 1 }) { Line = 1 },
        new PerlString("k") { Line = 1, Bareword = true }, true, true) { Line = 1 }) { Line = 1 },
    }));
  }

  /// <summary>Error path: a loose brace after a percent cast is no slice — what follows owns no place in the expression.</summary>
  [Test]
  public void AHashCast_RefusesItsLooseBrace() {
    var error = Assert.Throws<PerlSyntaxException>(() => PerlGrammarParser.Parse("test.pl", "%$h {k};"))!;
    Assert.That(error.Message, Does.Contain("expected an operator or ';'"));
  }

  /// <summary>Scenario: the ampersand cast calls through its operand, with its argument list or without one.</summary>
  [Test]
  public void AnAmpersandCast_CallsThroughItsOperand() {
    var document = PerlGrammarParser.Parse("test.pl", "&$r(1);\n&$r;");
    var calls = document.Statements.Cast<PerlExpressionStatement>().Select(static s => (PerlCallReference)s.Expression).ToArray();
    Assert.Multiple(() => {
      Assert.That(calls[0].Code, Is.EqualTo(new PerlDeref('&', new PerlVariable('$', "r", null) { Line = 1 }) { Line = 1 }));
      Assert.That(calls[0].Arguments, Is.EqualTo(new PerlExpr[] { new PerlNumber(PerlNumeric.Of(1L)) { Line = 1 } }));
      Assert.That(calls[1].Code, Is.EqualTo(new PerlDeref('&', new PerlVariable('$', "r", null) { Line = 2 }) { Line = 2 }));
      Assert.That(calls[1].Arguments, Is.Null);
    });
  }

  /// <summary>Scenario: the last index of a dereferenced array, its operand a block.</summary>
  [Test]
  public void ALastIndexCast_CountsItsArray() {
    var document = PerlGrammarParser.Parse("test.pl", "$#{$r};");
    Assert.That(document.Statements, Is.EqualTo(new PerlStatement[] {
      new PerlExpressionStatement(new PerlLastIndex(
        new PerlDeref('@', new PerlVariable('$', "r", null) { Line = 1 }) { Line = 1 }) { Line = 1 }) { Line = 1 },
    }));
  }

  /// <summary>Scenario: the glob cast takes its tight hash slot, as in <c>*${...}{IO}</c>.</summary>
  [Test]
  public void AGlobCast_TakesItsSlot() {
    var document = PerlGrammarParser.Parse("test.pl", "*{$f}{IO};");
    Assert.That(document.Statements, Is.EqualTo(new PerlStatement[] {
      new PerlExpressionStatement(new PerlElement(
        new PerlDeref('*', new PerlVariable('$', "f", null) { Line = 1 }) { Line = 1 },
        new PerlString("IO") { Line = 1, Bareword = true }, true) { Line = 1 }) { Line = 1 },
    }));
  }

  /// <summary>Scenario: the nested scalar cast — the plain inner form keeps its deref, and the outer sigil keeps that.</summary>
  [Test]
  public void ANestedCast_DereferencesTwice() {
    var document = PerlGrammarParser.Parse("test.pl", "@$$r;\n$$$r;");
    Assert.That(document.Statements, Is.EqualTo(new PerlStatement[] {
      new PerlExpressionStatement(new PerlDeref('@',
        new PerlDeref('$', new PerlVariable('$', "r", null) { Line = 1 }) { Line = 1 }) { Line = 1 }) { Line = 1 },
      new PerlExpressionStatement(new PerlDeref('$',
        new PerlDeref('$', new PerlVariable('$', "r", null) { Line = 2 }) { Line = 2 }) { Line = 2 }) { Line = 2 },
    }));
  }

  /// <summary>Error paths: the nested scalar cast whose operand took a subscript is no scalar — both spellings refuse.</summary>
  [Test]
  public void ANestedCast_RefusesItsNonScalar() {
    foreach (var source in new[] { "@$$r[1];", "@$$r{a};" }) {
      var error = Assert.Throws<PerlSyntaxException>(() => PerlGrammarParser.Parse("test.pl", source))!;
      Assert.That(error.Message, Does.Contain("expected a scalar"));
    }
  }

  /// <summary>Error paths: an operand that is neither block, scalar nor nested cast refuses by name.</summary>
  [Test]
  public void ACast_RefusesItsOperand() {
    foreach (var source in new[] { "@$#x;", "%$#x;", "&$#x;" }) {
      var error = Assert.Throws<PerlSyntaxException>(() => PerlGrammarParser.Parse("test.pl", source))!;
      Assert.That(error.Message, Does.Contain("a variable or block after the sigil"));
    }
  }

  /// <summary>Scenario: <c>do</c> with a block, and its value the block's last statement.</summary>
  [Test]
  public void ADoBlock_Parses() {
    var statement = (PerlExpressionStatement)PerlGrammarParser.Parse("test.pl", "do { 1 };").Statements[0];
    var block = ((PerlDoBlock)statement.Expression).Body;
    Assert.Multiple(() => {
      Assert.That(block.Line, Is.EqualTo(1));
      Assert.That(block.Statements, Is.EqualTo(new PerlStatement[] {
        new PerlExpressionStatement(new PerlNumber(PerlNumeric.Of(1L)) { Line = 1 }) { Line = 1 },
      }));
    });
  }

  /// <summary>Scenario: <c>do</c> with a file names the builtin call perl builds, parenthesized or not.</summary>
  [Test]
  public void ADoFile_CallsWithItsName() {
    var document = PerlGrammarParser.Parse("test.pl", "do \"file.pl\";\ndo(\"file.pl\");");
    var calls = document.Statements.Cast<PerlExpressionStatement>().Select(static s => (PerlCall)s.Expression).ToArray();
    Assert.Multiple(() => {
      Assert.That(calls[0].Name, Is.EqualTo("do"));
      Assert.That(calls[0].Builtin, Is.True);
      Assert.That(calls[0].Parenthesized, Is.False);
      Assert.That(calls[0].Arguments, Is.EqualTo(new PerlExpr[] { new PerlString("file.pl") { Line = 1 } }));
      Assert.That(calls[1].Name, Is.EqualTo("do"));
      Assert.That(calls[1].Builtin, Is.True);
      Assert.That(calls[1].Parenthesized, Is.False);
      Assert.That(calls[1].Arguments, Is.EqualTo(new PerlExpr[] { new PerlString("file.pl") { Line = 2 } }));
    });
  }

  /// <summary>Error paths: <c>do</c> alone and <c>do()</c> refuse — neither a block nor a file follows them.</summary>
  [Test]
  public void ADoAlone_Refuses() {
    foreach (var source in new[] { "do;", "do();" }) {
      var error = Assert.Throws<PerlSyntaxException>(() => PerlGrammarParser.Parse("test.pl", source))!;
      Assert.That(error.Message, Does.Contain("a block or a file after do"));
    }
  }

  /// <summary>Scenario: <c>eval</c> takes its block whole.</summary>
  [Test]
  public void AnEvalBlock_Parses() {
    var statement = (PerlExpressionStatement)PerlGrammarParser.Parse("test.pl", "eval { 1 };").Statements[0];
    var block = ((PerlEvalBlock)statement.Expression).Body;
    Assert.Multiple(() => {
      Assert.That(block.Line, Is.EqualTo(1));
      Assert.That(block.Statements, Is.EqualTo(new PerlStatement[] {
        new PerlExpressionStatement(new PerlNumber(PerlNumeric.Of(1L)) { Line = 1 }) { Line = 1 },
      }));
    });
  }

  /// <summary>Scenario: <c>eval</c> with an expression, with a parenthesized list, and with nothing at all.</summary>
  [Test]
  public void AnEvalExpression_CallsWithItsOperand() {
    var document = PerlGrammarParser.Parse("test.pl", "eval $code;\neval(\"code\", 2);\neval;");
    var calls = document.Statements.Cast<PerlExpressionStatement>().Select(static s => (PerlCall)s.Expression).ToArray();
    Assert.Multiple(() => {
      Assert.That(calls[0].Arguments, Is.EqualTo(new PerlExpr[] { new PerlVariable('$', "code", null) { Line = 1 } }));
      Assert.That(calls[0].Builtin, Is.True);
      Assert.That(calls[1].Arguments, Is.EqualTo(new PerlExpr[] {
        new PerlString("code") { Line = 2 },
        new PerlNumber(PerlNumeric.Of(2L)) { Line = 2 },
      }));
      Assert.That(calls[2].Arguments, Has.Count.EqualTo(0));
      Assert.That(calls[2].Builtin, Is.True);
    });
  }

  /// <summary>Scenario: a word only spelled like <c>eval</c> stays its bareword, never an eval call.</summary>
  [Test]
  public void AnEvalLikeWord_StaysItsOwn()
    => Assert.That(PerlGrammarParser.Parse("test.pl", "evalbytes;").Statements, Is.EqualTo(new PerlStatement[] {
      new PerlExpressionStatement(new PerlString("evalbytes") { Line = 1, Bareword = true }) { Line = 1 },
    }));

  /// <summary>Scenario: an autoquoted <c>do</c> behind a fat comma is the bareword string, not the keyword.</summary>
  [Test]
  public void AnAutoquotedDo_StaysItsBareword() {
    var document = PerlGrammarParser.Parse("test.pl", "$h = { do => 1 };");
    var hash = (PerlAnonHash)((PerlAssign)((PerlExpressionStatement)document.Statements[0]).Expression).Value;
    Assert.That(hash.Items[0], Is.EqualTo(new PerlString("do") { Line = 1, Bareword = true }));
  }

  /// <summary>
  /// Regression: a term read that consumes what the blind operator reading lexes as the end of the
  /// program (<c>__END__</c> inside <c>//</c>) must not end it: the stale marker the blind reading
  /// made drops, and the reading resumes at the raw where the term span ends.
  /// </summary>
  [Test]
  public void ARegexHoldingAnEndMarker_KeepsTheProgramAlive() {
    var document = PerlGrammarParser.Parse("test.pl", "while (<DATA>) {\n  last if /^__END__/;\n}\n__DATA__\nnoise\n");
    Assert.That(document.Statements, Has.Count.EqualTo(1));
  }

  /// <summary>Scenario: the same in an ordinary statement, with the real end marker after it.</summary>
  [Test]
  public void ARegexHoldingAnEndMarker_ParsesBeforeTheMarker() {
    var document = PerlGrammarParser.Parse("test.pl", "my $x = /^__DATA__/;\nprint $x;\n__END__\n");
    Assert.That(document.Statements, Has.Count.EqualTo(2));
  }

  /// <summary>Error path: statements after the real end marker are data, and a stray token behind them is never read.</summary>
  [Test]
  public void StatementsBehindTheEndMarker_AreData() {
    var document = PerlGrammarParser.Parse("test.pl", "$x;\n__END__\n}{ bad syntax {{{\n");
    Assert.That(document.Statements, Has.Count.EqualTo(1));
  }

  /// <summary>
  /// Regression: an operator-shaped term at a statement start after a block's closing brace. A blind
  /// reading of the head lexes the <c>%</c> as modulo, since the brace closed a term; a statement
  /// always begins in term context, so the head reads as the variable it is.
  /// </summary>
  [Test]
  public void AHashAssignmentAfterABlock_ReadsAsATerm() {
    var document = PerlGrammarParser.Parse("test.pl", "if (1) { }\n%h = (a=>1);\n");
    Assert.That(document.Statements, Has.Count.EqualTo(2));
    var assign = (PerlAssign)((PerlExpressionStatement)document.Statements[1]).Expression;
    Assert.Multiple(() => {
      Assert.That(assign.Operator, Is.EqualTo("="));
      Assert.That(assign.Target, Is.EqualTo(new PerlVariable('%', "h", null) { Line = 2 }));
    });
  }

  /// <summary>Scenario: the same for a file test, whose <c>-</c> the blind reading lexes as subtraction.</summary>
  [Test]
  public void AFileTestAfterABlock_ReadsAsATerm() {
    var document = PerlGrammarParser.Parse("test.pl", "if (1) { }\n-f $x;\n");
    Assert.That(document.Statements, Has.Count.EqualTo(2));
  }

  /// <summary>
  /// Regression: a double complement at a statement start. The operator reading lexes the two tildes
  /// as one smartmatch and the term reading as two, so the mark between the readings stands inside the
  /// smartmatch token; the reading must resume past the spent token, or the unary rule reads the first
  /// tilde forever.
  /// </summary>
  [Test]
  public void ADoubleComplementAtAStatementStart_ReadsAsTwoComplements() {
    var document = PerlGrammarParser.Parse("test.pl", "~~$a;\n");
    var expression = ((PerlExpressionStatement)document.Statements[0]).Expression;
    Assert.That(expression, Is.EqualTo(
      new PerlUnary("~", new PerlUnary("~", new PerlVariable('$', "a", null) { Line = 1 }) { Line = 1 }) { Line = 1 }));
  }

  /// <summary>Boundary: three tildes — the smartmatch skip and the plain tilde resume at the same seam.</summary>
  [Test]
  public void ATripleComplement_ReadsAsThreeComplements() {
    var document = PerlGrammarParser.Parse("test.pl", "~~~$a;\n");
    var expression = ((PerlExpressionStatement)document.Statements[0]).Expression;
    Assert.That(expression, Is.EqualTo(
      new PerlUnary("~",
        new PerlUnary("~",
          new PerlUnary("~", new PerlVariable('$', "a", null) { Line = 1 }) { Line = 1 }) { Line = 1 }) { Line = 1 }));
  }

  /// <summary>
  /// The other side of the same seam: a binary smartmatch read whole in operator mode — the term
  /// reading of its operand must resume after the token, not on the tilde split inside it.
  /// </summary>
  [Test]
  public void ABinarySmartmatch_ReadsAsSmartmatch() {
    var document = PerlGrammarParser.Parse("test.pl", "$x = $a ~~ $b;\n");
    var expression = ((PerlExpressionStatement)document.Statements[0]).Expression;
    Assert.That(expression, Is.EqualTo(
      new PerlAssign("=", new PerlVariable('$', "x", null) { Line = 1 },
        new PerlBinary("~~", new PerlVariable('$', "a", null) { Line = 1 }, new PerlVariable('$', "b", null) { Line = 1 }) { Line = 1 }) { Line = 1 }));
  }

}
