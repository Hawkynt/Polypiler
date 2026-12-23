using System;
using System.Collections.Generic;

namespace Polypiler.Core.DataFlow;

/// <summary>A named set of DIR functions, which the calls of its functions resolve against by name.</summary>
public sealed class DirModule {

  private readonly Dictionary<string, DirFunction> _byName;

  /// <summary>A module of functions.</summary>
  /// <param name="name">The name of the module.</param>
  /// <param name="functions">The functions, each with a name of its own.</param>
  /// <exception cref="ArgumentException"><paramref name="name"/> is empty, or two functions have the same name.</exception>
  public DirModule(string name, IEnumerable<DirFunction> functions) {
    ArgumentException.ThrowIfNullOrEmpty(name);
    ArgumentNullException.ThrowIfNull(functions);
    this.Name = name;
    this.Functions = [.. functions];
    this._byName = new Dictionary<string, DirFunction>(StringComparer.Ordinal);
    foreach (var function in this.Functions)
      if (!this._byName.TryAdd(function.Name, function))
        throw new ArgumentException($"The module '{name}' has two functions named '{function.Name}'.", nameof(functions));
  }

  /// <summary>The name of the module.</summary>
  public string Name { get; }

  /// <summary>The functions, in the order given.</summary>
  public IReadOnlyList<DirFunction> Functions { get; }

  /// <summary>The function of a name.</summary>
  /// <param name="name">The name.</param>
  /// <returns>The function, or <see langword="null"/> when the module has none of the name.</returns>
  public DirFunction? Find(string name) => this._byName.GetValueOrDefault(name);

}
