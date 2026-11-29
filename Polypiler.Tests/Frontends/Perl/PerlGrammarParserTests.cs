using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Frontends.Perl.Ast;
using Polypiler.Core.Frontends.Perl.Syntax;
using Polypiler.Core.Syntax;

namespace Polypiler.Tests.Frontends.Perl;

/// <summary>
/// The seed grammar of #1616 driving the runtime: the scalar, the word and the empty statement parse
/// to their nodes, a missing semicolon is a forced error, and a token no statement starts ends the
/// loop into the forced end. The hand parser stays the production path; these hold the generated half
/// until the expression grammar and the mode-keyed adapter (#1647) join.
/// </summary>
[TestFixture]
internal sealed class PerlGrammarParserTests {

  /// <summary>Scenario: a scalar alone parses to its variable statement.</summary>
  [Test]
  public void AScalarStatement_Parses() {
    var document = new PerlGrammarParser("$x;").ParseFile();
    Assert.That(document.Statements, Is.EqualTo(new PerlStatement[] {
      new PerlExpressionStatement(new PerlVariable('$', "x", null) { Line = 1 }) { Line = 1 },
    }));
  }

  /// <summary>Scenario: a bareword alone parses to its call.</summary>
  [Test]
  public void AWordStatement_Parses() {
    var document = new PerlGrammarParser("say;").ParseFile();
    Assert.That(document.Statements, Is.EqualTo(new PerlStatement[] {
      new PerlExpressionStatement(new PerlCall("say", []) { Line = 1 }) { Line = 1 },
    }));
  }

  /// <summary>Scenario: semicolons alone parse to empty statements, in order for a mixed file.</summary>
  [Test]
  public void EmptyStatements_Parse()
    => Assert.That(new PerlGrammarParser(";;").ParseFile().Statements, Has.Count.EqualTo(2));

  /// <summary>Scenario: the statements keep their order across lines.</summary>
  [Test]
  public void Statements_KeepTheirOrder() {
    var document = new PerlGrammarParser("$a;\nsay;\n;").ParseFile();
    Assert.That(document.Statements.Select(s => s.GetType().Name), Is.EqualTo(new[] {
      nameof(PerlExpressionStatement), nameof(PerlExpressionStatement), nameof(PerlEmpty),
    }));
  }

  /// <summary>Scenario: the last statement of a file needs no semicolon, as the hand EndStatement allows.</summary>
  [Test]
  public void ALastStatement_NeedsNoSemicolon()
    => Assert.That(new PerlGrammarParser("$x").ParseFile().Statements, Has.Count.EqualTo(1));

  /// <summary>Error path: a statement followed by a term it cannot end in is forced, not split into two.</summary>
  [Test]
  public void ATermAfterAStatement_IsForced() {
    var error = Assert.Throws<SyntaxErrorException>(() => new PerlGrammarParser("$x $y;").ParseFile())!;
    Assert.That(error.Error.Message, Does.Contain("operator"));
  }

  /// <summary>Error path: a token no statement starts ends the loop, and the forced end refuses it.</summary>
  [Test]
  public void AStrayToken_RefusesTheFile() {
    var error = Assert.Throws<SyntaxErrorException>(() => new PerlGrammarParser("}").ParseFile())!;
    Assert.That(error.Error.Message, Does.Contain("expected"));
  }

  /// <summary>Scenario: the expression tiers parse an addition statement to its binary node.</summary>
  [Test]
  public void AnAddition_ParsesToItsBinary() {
    var statement = (PerlExpressionStatement)new PerlGrammarParser("$x + 1;").ParseFile().Statements[0];
    var binary = (PerlBinary)statement.Expression;
    Assert.Multiple(() => {
      Assert.That(binary.Operator, Is.EqualTo("+"));
      Assert.That(binary.Left, Is.EqualTo(new PerlVariable('$', "x", null) { Line = 1 }));
      Assert.That(binary.Right, Is.TypeOf<PerlNumber>());
      Assert.That(statement.Line, Is.EqualTo(1));
    });
  }

  /// <summary>Scenario: power binds right, as ParsePower hands its operand back to the unary tier.</summary>
  [Test]
  public void Power_IsRightAssociative() {
    var statement = (PerlExpressionStatement)new PerlGrammarParser("2 ** 3 ** 2;").ParseFile().Statements[0];
    var outer = (PerlBinary)statement.Expression;
    Assert.Multiple(() => {
      Assert.That(outer.Operator, Is.EqualTo("**"));
      Assert.That(outer.Right, Is.InstanceOf<PerlBinary>().With.Property("Operator").EqualTo("**"));
    });
  }

  /// <summary>Scenario: the relational operators chain into one node, as ParseComparisons gathers them.</summary>
  [Test]
  public void Comparisons_Chain() {
    var statement = (PerlExpressionStatement)new PerlGrammarParser("1 < 2 < 3;").ParseFile().Statements[0];
    var chain = (PerlComparisonChain)statement.Expression;
    Assert.Multiple(() => {
      Assert.That(chain.Operators, Is.EqualTo(new[] { "<", "<" }));
      Assert.That(chain.Operands, Has.Count.EqualTo(3));
    });
  }

  /// <summary>Error path: an operator that does not combine with its neighbours' level refuses, not re-groups.</summary>
  [Test]
  public void ANonCombiningComparison_Refuses() {
    var error = Assert.Throws<PerlSyntaxException>(() => new PerlGrammarParser("1 <=> 2 <=> 3;").ParseFile())!;
    Assert.That(error.Message, Does.Contain("another precedence"));
  }

  /// <summary>Scenario: assignment takes the whole ternary tier as target and recurses right.</summary>
  [Test]
  public void AnAssignment_Parses() {
    var statement = (PerlExpressionStatement)new PerlGrammarParser("$x = 3;").ParseFile().Statements[0];
    var assign = (PerlAssign)statement.Expression;
    Assert.Multiple(() => {
      Assert.That(assign.Operator, Is.EqualTo("="));
      Assert.That(assign.Target, Is.EqualTo(new PerlVariable('$', "x", null) { Line = 1 }));
    });
  }

  /// <summary>Scenario: the conditional, the range, and their nodes.</summary>
  [Test]
  public void ATernaryAndARange_Parse() {
    var document = new PerlGrammarParser("1 ? 2 : 3;\n1 .. 9;").ParseFile();
    Assert.Multiple(() => {
      Assert.That(((PerlExpressionStatement)document.Statements[0]).Expression, Is.InstanceOf<PerlTernary>());
      Assert.That(((PerlExpressionStatement)document.Statements[1]).Expression, Is.InstanceOf<PerlBinary>().With.Property("Operator").EqualTo(".."));
    });
  }

  /// <summary>Error path: a second range after a range refuses rather than chaining, as ParseRange throws.</summary>
  [Test]
  public void ASecondRange_Refuses() {
    var error = Assert.Throws<SyntaxErrorException>(() => new PerlGrammarParser("1 .. 2 .. 3;").ParseFile())!;
    Assert.That(error.Error.Message, Does.Contain("expected an operator"));
  }

  /// <summary>Scenario: the sigil decides subscript from slice; a comma index makes the list.</summary>
  [Test]
  public void Subscripts_AndSlices_ParseBySigil() {
    var document = new PerlGrammarParser("$a[1];\n@x[1, 2];\n%h{key};").ParseFile();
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
    var document = new PerlGrammarParser("&foo;\n$#arr;\n[1, 2];\n{a => 1};").ParseFile();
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
    var document = new PerlGrammarParser("not 1;\n!$x;\n-foo;\n$x++;").ParseFile();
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
    var document = new PerlGrammarParser("-f;\n-f _;\n-f $x;").ParseFile();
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
    var document = new PerlGrammarParser("$r->[0];\n$r->{k};\n$r->[0][1];\n$f->(1, 2);").ParseFile();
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
    var document = new PerlGrammarParser("$r->@*;\n$r->$#*;\n$r->%{k};\n$r->@[0];").ParseFile();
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
    var document = new PerlGrammarParser("$o->foo(1);\n$o->bar;\n$o->$name(2);").ParseFile();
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
    ((PerlExpressionStatement)new PerlGrammarParser("<<>>;").ParseFile().Statements[0]).Expression,
    Is.EqualTo(new PerlReadLine("<<>>", false) { Line = 1 }));

  /// <summary>Scenario: a brace at a statement start tells the block from the anonymous hash; a trailing continue joins the block.</summary>
  [Test]
  public void ABlockAndAnonHash_Distinguish() {
    var document = new PerlGrammarParser("{ $x; } continue { }\n{a => 1};").ParseFile();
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
    var document = new PerlGrammarParser("L: $x;\nM:;").ParseFile();
    Assert.Multiple(() => {
      Assert.That(document.Statements[0].Label, Is.EqualTo("L"));
      Assert.That(document.Statements[1], Is.InstanceOf<PerlEmpty>());
      Assert.That(document.Statements[1].Label, Is.EqualTo("M"));
    });
  }

  /// <summary>Scenario: the modifier reads after the expression, and <c>foreach</c> says <c>for</c> on the statement.</summary>
  [Test]
  public void Modifiers_ReadAfterTheExpression() {
    var document = new PerlGrammarParser("$x = 1 if $y;\n$z++ foreach $v;").ParseFile();
    Assert.Multiple(() => {
      var first = (PerlExpressionStatement)document.Statements[0];
      Assert.That(first.Modifier, Is.EqualTo("if"));
      Assert.That(first.ModifierExpression, Is.EqualTo(new PerlVariable('$', "y", null) { Line = 1 }));
      Assert.That(((PerlExpressionStatement)document.Statements[1]).Modifier, Is.EqualTo("for"));
    });
  }

}
