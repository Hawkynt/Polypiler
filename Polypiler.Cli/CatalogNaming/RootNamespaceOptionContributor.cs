using System;
using System.Collections.Generic;
using System.CommandLine;
using Polypiler.Catalog.Naming;
using Polypiler.Cli.Options;
using Polypiler.Core;

namespace Polypiler.Cli.CatalogNaming;

/// <summary>
/// <c>--root-namespace &lt;name&gt;</c> on <c>polypiler generate</c> (#601): the root segment of every name
/// <see cref="TargetNameMapper"/> gives a catalogue entry, default <see cref="TargetNameMapper.DefaultRoot"/>, the
/// empty string for none. A single value, recorded, spelled as typed; a value that is no root is <c>PLY0003</c>.
/// </summary>
public sealed class RootNamespaceOptionContributor : ICommandOptionContributor {

  /// <summary>The option.</summary>
  public const string OptionName = "--root-namespace";

  /// <summary>The key the value is read into.</summary>
  public static OptionKey<string> Key { get; } = new("root-namespace");

  /// <inheritdoc/>
  public string Owner => "CAT-NAMING";

  /// <inheritdoc/>
  public IReadOnlyList<string> Commands { get; } = ["generate"];

  /// <inheritdoc/>
  public IReadOnlyList<ContributedOption> Options { get; } = [new(OptionName, OptionKind.Single, ListOrder.None, true, ContributedOption.Identity)];

  /// <inheritdoc/>
  public void Configure(string commandName, Command command) {
    ArgumentNullException.ThrowIfNull(command);
    command.Options.Add(new Option<string>(OptionName) {
      Description = $"root segment of catalogue namespaces (default {TargetNameMapper.DefaultRoot}; empty for none)",
      HelpName = "name",
      DefaultValueFactory = _ => TargetNameMapper.DefaultRoot
    });
  }

  /// <inheritdoc/>
  public bool Read(string commandName, ParseResult parse, OptionBag bag, CliContext context) {
    ArgumentNullException.ThrowIfNull(parse);
    ArgumentNullException.ThrowIfNull(bag);
    ArgumentNullException.ThrowIfNull(context);
    var value = parse.GetValue<string>(OptionName);
    if (!TargetNameMapper.IsRoot(value)) {
      context.Report(Diagnostic.Create(CliDiagnostics.CommandLine, null, $"'{value}' is no root namespace for '{OptionName}': empty, or an ASCII letter followed by ASCII letters and digits"));
      return false;
    }

    bag.Set(Key, value);
    return true;
  }

  /// <inheritdoc/>
  public IEnumerable<string> CanonicalArguments(OptionBag bag) {
    ArgumentNullException.ThrowIfNull(bag);
    return bag.TryGet(Key, out var value) ? [OptionName, value] : [];
  }

}
