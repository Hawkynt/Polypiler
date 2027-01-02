using System;
using System.CommandLine;
using System.Linq;

namespace Polypiler.Cli.Checking;

/// <summary>
/// The <c>check</c> command (#4571):
/// <c>polypiler check &lt;path&gt;... --from &lt;language&gt; [--to &lt;language&gt;] [--format text|json]</c>.
/// It imports and legalizes what <c>translate</c> would with the same options, writes no file, and reports every
/// refusal by the number of functions it blocks. The exit code is the one <c>translate</c> gives.
/// </summary>
public sealed class CheckCommand : ICliCommand {

  private const string Format = "--format";

  private readonly TranslateCommand _translation = new();

  /// <inheritdoc/>
  public string Name => "check";

  /// <inheritdoc/>
  public string Description => "say which functions of source files, folders or a project translate, and what keeps the others from it; writes nothing";

  /// <inheritdoc/>
  public void Configure(Command command) {
    ArgumentNullException.ThrowIfNull(command);
    this._translation.ConfigureCheck(command);
    command.Options.Add(OptionRules.AcceptOnly(new Option<string>(Format) { Description = "the output format", HelpName = "format", DefaultValueFactory = _ => "text" }, "text", "json"));
  }

  /// <inheritdoc/>
  public int Execute(ParseResult parse, CliContext context) {
    ArgumentNullException.ThrowIfNull(parse);
    ArgumentNullException.ThrowIfNull(context);
    var report = this._translation.Check(parse, context, out var exitCode);
    if (report is not null)
      context.Output.Write(parse.GetValue((Option<string>)parse.CommandResult.Command.Options.First(option => option.Name == Format)) == "json" ? report.Json() : report.Text());

    return exitCode;
  }

}
