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

  /// <summary>Error path: a statement whose semicolon is missing is forced, not tried as the next form.</summary>
  [Test]
  public void AMissingSemicolon_IsForced() {
    var error = Assert.Throws<SyntaxErrorException>(() => new PerlGrammarParser("$x").ParseFile())!;
    Assert.That(error.Error.Message, Does.Contain("expected"));
  }

  /// <summary>Error path: a token no statement starts ends the loop, and the forced end refuses it.</summary>
  [Test]
  public void AStrayToken_RefusesTheFile() {
    var error = Assert.Throws<SyntaxErrorException>(() => new PerlGrammarParser("}").ParseFile())!;
    Assert.That(error.Error.Message, Does.Contain("expected"));
  }

}
