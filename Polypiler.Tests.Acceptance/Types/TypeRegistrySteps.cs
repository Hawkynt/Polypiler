using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.Types;
using Polypiler.Tests.Types.Support;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Types;

/// <summary>The steps of <c>tests/features/ir/type-registry.feature</c>: the semantic type registry (#133).</summary>
[Binding, Scope(Feature = "Semantic type registry")]
public sealed class TypeRegistrySteps {

  private TypeRegistry _registry = TypeRegistry.CreateDefault();
  private TypeDescriptor? _resolved;
  private List<TypeDescriptor?> _aliases = [];
  private ConversionContract? _contract;
  private (TypeId From, TypeId To) _pair;
  private TypeRegistryException? _failure;
  private RepresentationBinding? _binding;
  private IReadOnlyList<BitBenchRow> _table = [];
  private List<(BitBenchRow Row, TypeDescriptor? Type)> _rows = [];

  private void Attempt(Action action) {
    try {
      action();
    } catch (TypeRegistryException exception) {
      this._failure = exception;
    }
  }

  /// <summary>Resolves a spelling, keeping the refusal of one that names no type.</summary>
  [When("^\"([^\"]*)\" is resolved$")]
  public void Resolve(string spelling) => this.Attempt(() => this._resolved = this._registry.Require(spelling));

  /// <summary>The family, the storage and the signedness of the resolved type.</summary>
  [Then("^the family is (\\w+), the storage is ([0-9]+) bits and the signedness parameter is (true|false)$")]
  public void Described(string family, int bits, string signed) {
    Assert.Multiple(() => {
      Assert.That(this._resolved!.Family.ToString(), Is.EqualTo(family));
      Assert.That(this._resolved.StorageBits, Is.EqualTo(bits));
      Assert.That(this._resolved.Parameter(TypeDescriptor.Signed), Is.EqualTo(signed));
    });
  }

  /// <summary>Resolves qualified aliases.</summary>
  [When("^\"([^\"]*)\", \"([^\"]*)\", \"([^\"]*)\" and \"([^\"]*)\" are resolved as aliases$")]
  public void ResolveAliases(string first, string second, string third, string fourth)
    => this._aliases = [.. new[] { first, second, third, fourth }.Select(alias => alias.Split(':', 2)).Select(parts => this._registry.ResolveAlias(parts[0], parts[1]))];

  /// <summary>Every alias resolved to the one descriptor of a spelling.</summary>
  [Then("^all four return the descriptor of \"([^\"]*)\"$")]
  public void AllAre(string spelling) => Assert.That(this._aliases, Has.Count.EqualTo(4).And.All.SameAs(this._registry.Require(spelling)));

  /// <summary>Registers a test type of the storage of a registered one.</summary>
  [Given("^the registered types \"([^\"]*)\" and a test type \"([^\"]*)\" of ([0-9]+) storage bits$")]
  public void TestType(string registered, string test, int bits) {
    Assert.That(this._registry.Require(registered).StorageBits, Is.EqualTo(bits));
    this._registry.Register(new(new(test), TypeFamily.Opaque, bits, bits, false, ComputeClass.Opaque, ImmutableDictionary<string, string>.Empty));
  }

  /// <summary>Looks a conversion up.</summary>
  [When("^the conversion from \"([^\"]*)\" to \"([^\"]*)\" is looked up$")]
  public void LookUp(string from, string to) {
    this._pair = (new(from), new(to));
    this._contract = this._registry.Conversion(this._pair.From, this._pair.To);
  }

  /// <summary>No contract was found.</summary>
  [Then("^no contract is returned$")]
  public void NoContract() => Assert.That(this._contract, Is.Null);

  /// <summary>Requiring the conversion is refused.</summary>
  [Then("^requiring it reports (PLY[0-9]{4})$")]
  public void RequiringFails(string code) {
    this.Attempt(() => this._registry.RequireConversion(this._pair.From, this._pair.To));
    this.Fails(code);
  }

  /// <summary>Registers two aliases of the same name in a registry of the integers alone.</summary>
  [Given("^the aliases \"(\\w+):(\\w+)\" for (\\w+) and \"(\\w+):(\\w+)\" for (\\w+)$")]
  public void Aliases(string firstNamespace, string firstName, string firstTarget, string secondNamespace, string secondName, string secondTarget) {
    this._registry = new TypeRegistry();
    this._registry.RegisterFamily(IntegerFamily.Instance);
    this._registry.RegisterAlias(firstNamespace, firstName, new(firstTarget));
    this._registry.RegisterAlias(secondNamespace, secondName, new(secondTarget));
  }

  /// <summary>Resolves a name in every namespace.</summary>
  [When("^\"([^\"]*)\" is resolved without a namespace$")]
  public void ResolveUnqualified(string name) => this.Attempt(() => this._resolved = this._registry.ResolveAlias(null, name));

  /// <summary>The refusal of the last step.</summary>
  [Then("^resolution fails with (PLY[0-9]{4})$")]
  public void Fails(string code) => Assert.That(this._failure?.Diagnostic.Code, Is.EqualTo(code));

  /// <summary>The refusal of the last step, with the namespaces it lists.</summary>
  [Then("^resolution fails with (PLY[0-9]{4}) listing \"([^\"]*)\"$")]
  public void FailsListing(string code, string listed) {
    this.Fails(code);
    Assert.That(this._failure!.Diagnostic.Message, Does.EndWith(": " + listed));
  }

  /// <summary>Registers a descriptor whose identity already resolves.</summary>
  [Then("^registering a second descriptor with the id \"([^\"]*)\" fails with (PLY[0-9]{4})$")]
  public void Duplicate(string spelling, string code) {
    this._failure = null;
    this.Attempt(() => this._registry.Register(this._registry.Require(spelling) with { }));
    this.Fails(code);
  }

  /// <summary>Makes the binding no pass has changed.</summary>
  [When("^a RepresentationBinding is created for \"([^\"]*)\"$")]
  public void Bind(string spelling) => this._binding = RepresentationBinding.Of(this._registry.Require(spelling));

  /// <summary>The binding is the semantic type on every layer.</summary>
  [Then("^MinimumBits is ([0-9]+) and Storage, Execution and Abi are \"([^\"]*)\"$")]
  public void Bound(int bits, string spelling) {
    Assert.Multiple(() => {
      Assert.That(this._binding!.MinimumBits, Is.EqualTo(bits));
      Assert.That(new[] { this._binding.Semantic, this._binding.Storage, this._binding.Execution, this._binding.Abi }, Is.All.EqualTo(new TypeId(spelling)));
    });
  }

  /// <summary>Reads a table of the pinned ReadMe, after checking the pin.</summary>
  [Given("^the \"([^\"]*)\" table of the pinned BitBench ReadMe.md$")]
  public void Table(string table) {
    Assert.That(TypeOracles.ReadMeHash(), Is.EqualTo(TypeOracles.ReadMeSha256));
    this._table = TypeOracles.Table(table);
  }

  /// <summary>Resolves the lower-cased name of every row of an available family.</summary>
  [When("^every name and alias is resolved in the namespace \"([^\"]*)\"$")]
  public void ResolveTable(string ns) {
    this._rows = [.. this._table.Where(row => TypeOracles.FamilyOf(row.Format).Available).Select(row => (row, this._registry.ResolveAlias(ns, row.Name.ToLowerInvariant())))];
    foreach (var row in this._table.Where(row => TypeOracles.FamilyOf(row.Format).Available))
      foreach (var (language, name) in row.Aliases)
        this._rows.Add((row, this._registry.ResolveAlias(language, name)));
  }

  /// <summary>Every name resolved to an integer of its row's bits.</summary>
  [Then("^each resolves to an Integer type with the listed bit count$")]
  public void TableResolved() {
    Assert.That(this._rows, Has.Count.EqualTo(62));
    Assert.Multiple(() => {
      foreach (var (row, type) in this._rows) {
        Assert.That(type?.Family, Is.EqualTo(TypeFamily.Integer), row.Name);
        Assert.That(type?.StorageBits, Is.EqualTo(row.Bits), row.Name);
        Assert.That(type?.IsSigned, Is.EqualTo(row.Signed), row.Name);
      }
    });
  }

}
