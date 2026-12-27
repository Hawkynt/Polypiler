using System.Collections.Generic;
using System.CommandLine;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Cli;
using Polypiler.Cli.CatalogNaming;
using Polypiler.Cli.Options;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.Cli.Support;

namespace Polypiler.Tests.Cli;

/// <summary><c>--root-namespace</c>, contributed by the catalogue naming (#601) through the option contributions of #178.</summary>
[TestFixture]
public sealed class RootNamespaceOptionContributorTests {

  /// <summary>The contributor, moved onto the test-only command <c>probe</c> so that its whole path through the CLI runs.</summary>
  private sealed class OnProbe(ICommandOptionContributor inner) : ICommandOptionContributor {

    public string Owner => inner.Owner;

    public IReadOnlyList<string> Commands => ["probe"];

    public IReadOnlyList<ContributedOption> Options => inner.Options;

    public void Configure(string commandName, Command command) => inner.Configure(commandName, command);

    public bool Read(string commandName, ParseResult parse, OptionBag bag, CliContext context) => inner.Read(commandName, parse, bag, context);

    public IEnumerable<string> CanonicalArguments(OptionBag bag) => inner.CanonicalArguments(bag);

  }

  private static (int Code, string Error, ProbeCommand Probe) Invoke(params string[] args) {
    var (registry, contributions, probe) = ProbeCommand.Setup([new OnProbe(new RootNamespaceOptionContributor())]);
    using var output = new StringWriter();
    using var error = new StringWriter();
    var code = Program.Run(args, output, error, registry, contributions, PrototypeFixture.RepositoryRoot);
    return (code, error.ToString(), probe);
  }

  [TestCase(new string[0], "Hawkynt")]
  [TestCase(new[] { "--root-namespace", "Acme" }, "Acme")]
  [TestCase(new[] { "--root-namespace", "" }, "")]
  public void TheValue_IsReadAndRecorded(string[] option, string root) {
    var (code, error, probe) = Invoke(["probe", "in.txt", .. option]);
    Assert.That((code, error), Is.EqualTo((0, "")));
    Assert.That(probe.LastBag!.GetOrDefault(RootNamespaceOptionContributor.Key, "unset"), Is.EqualTo(root));
    Assert.That(probe.LastCanonical.TakeLast(2), Is.EqualTo(new[] { "--root-namespace", root }));
  }

  [TestCase("1Acme")]
  [TestCase("Ac-me")]
  public void AValueThatIsNoRoot_IsPLY0003(string root) {
    var (code, error, probe) = Invoke("probe", "in.txt", "--root-namespace", root);
    Assert.That((code, probe.Executions), Is.EqualTo((2, 0)));
    Assert.That(error, Does.Contain($"PLY0003: '{root}' is no root namespace for '--root-namespace'"));
  }

  [Test]
  public void TheShippedContributions_RegisterItForGenerate() {
    var registered = Program.CreateContributions().Describe().Single();
    Assert.That((registered.Command, registered.Option.Name, registered.Option.Kind, registered.Option.Recorded, registered.Owner),
      Is.EqualTo(("generate", "--root-namespace", OptionKind.Single, true, "CAT-NAMING")));
    Assert.That(RegisteredOptionsDocument.PlannedOwners()["--root-namespace"], Is.EqualTo(new[] { "#601" }));
  }

  [Test]
  public void AnEmptyBag_YieldsNoWords_AndNullsAreRefused() {
    var contributor = new RootNamespaceOptionContributor();
    Assert.That(contributor.CanonicalArguments(new OptionBag()), Is.Empty);
    Assert.That(() => contributor.CanonicalArguments(null!), Throws.ArgumentNullException);
    Assert.That(() => contributor.Configure("generate", null!), Throws.ArgumentNullException);
    var parse = new RootCommand().Parse([]);
    Assert.That(() => contributor.Read("generate", null!, new OptionBag(), null!), Throws.ArgumentNullException);
    Assert.That(() => contributor.Read("generate", parse, null!, null!), Throws.ArgumentNullException);
    Assert.That(() => contributor.Read("generate", parse, new OptionBag(), null!), Throws.ArgumentNullException);
  }

}
