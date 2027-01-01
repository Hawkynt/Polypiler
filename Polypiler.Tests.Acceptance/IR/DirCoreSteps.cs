using NUnit.Framework;
using Polypiler.Core.DataFlow;
using Polypiler.Tests.Acceptance.Support;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.IR;

/// <summary>
/// The steps of <c>tests/features/ir/ir-dir-core.feature</c> (#2206): a DIR function printed and parsed
/// by <see cref="DirText"/>, written and read by <see cref="DirFormat"/>, the bytes of DIR in the manner of
/// <c>IrModuleFormat</c>.
/// </summary>
[Binding, Scope(Feature = "DIR functions")]
public sealed class DirCoreSteps {

  private string _text = "";
  private string _printed = "";
  private DirFunction? _function;
  private DirException? _error;

  /// <summary>The text, given as a block.</summary>
  [Given("^the DIR text$")]
  public void TextBlock(string text) => this._text = text;

  /// <summary>The text, given on one line.</summary>
  [Given("^the DIR text " + StepText.Quoted + "$")]
  public void TextLine(string text) => this._text = text;

  /// <summary>A function whose one block ends in the terminator, after the value it jumps through.</summary>
  [Given("^a DIR block ending in " + StepText.Quoted + "$")]
  public void BlockEndingIn(string terminator)
    => this._function = DirText.Parse($"fn f(t: u64) {{\nentry: {terminator}\n}}");

  /// <summary>Parses and prints the text.</summary>
  [When("^it is parsed and printed$")]
  public void ParseAndPrint() => this._printed = DirText.Print(DirText.Parse(this._text));

  /// <summary>Writes the function as bytes and reads it back.</summary>
  [When("^the function is serialized with IrModuleFormat and read back$")]
  public void RoundTrip() => this._function = DirFormat.Read(DirFormat.Write(this._function!));

  /// <summary>Parses the text, keeping the diagnostic it is refused with.</summary>
  [When("^it is parsed$")]
  public void Parse() => this._error = Assert.Throws<DirException>(() => DirText.Parse(this._text));

  /// <summary>The text printed is the text given.</summary>
  [Then("^the printed text equals the input$")]
  public void PrintedEqualsInput() => Assert.That(this._printed, Is.EqualTo(this._text.ReplaceLineEndings("\n")));

  /// <summary>The terminator of the entry block reads back as an indirect jump whose targets are not known.</summary>
  [Then("^the terminator is IndirectJump with no known targets$")]
  public void UnresolvedIndirectJump() {
    var terminator = this._function!.TerminatorOf(this._function.Entry);
    Assert.That(terminator, Is.TypeOf<DirIndirectJump>());
    var indirect = (DirIndirectJump)terminator!;
    Assert.Multiple(() => {
      Assert.That(indirect.IsUnresolved, Is.True);
      Assert.That(indirect.Edges, Is.Empty);
      Assert.That(indirect.Target, Is.EqualTo(this._function.Parameters[0]));
    });
  }

  /// <summary>The diagnostic has the code and names the line, in its position and its message.</summary>
  [Then("^(PLY\\d{4}) is reported for line (\\d+)$")]
  public void Reported(string code, int line) => Assert.Multiple(() => {
    Assert.That(this._error!.Diagnostic.Code, Is.EqualTo(code));
    Assert.That(this._error.Diagnostic.Line, Is.EqualTo(line));
    Assert.That(this._error.Diagnostic.Message, Does.StartWith($"DIR text line {line}: "));
  });

}
