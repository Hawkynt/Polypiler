using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Backends.Rust.Naming;
using Polypiler.Core.Backends.Rust.Syntax;

namespace Polypiler.Core.Backends.Rust;

/// <content>
/// The names of types beside the library's (#4974): a class <c>Cell</c> of the source is <c>Cell2</c> in a crate that writes
/// <c>Cell&lt;i32&gt;</c> of the library, and keeps its name in any other.
/// </content>
public static partial class RustEmitter {

  private sealed partial class Writer {

    /// <summary>The library names no type of the module takes, from the build before (<see cref="Written"/>).</summary>
    private readonly IReadOnlySet<string> _reserved = RustNames.LibraryTypes;

    /// <summary>The library names a type of the module would have had.</summary>
    private readonly HashSet<string> _avoided = new(StringComparer.Ordinal);

    /// <summary>The library names a type gave way to that the crate does not write.</summary>
    public IReadOnlyList<string> NeedlesslyAvoided { get; private set; } = [];

    /// <summary>The Rust names of types, none of them taken or reserved.</summary>
    private IReadOnlyList<string> TypeNames(IReadOnlyList<string> names, HashSet<string> taken) {
      this._avoided.UnionWith(names.Select(name => RustNames.UpperCamel(name, this.Edition)).Where(this._reserved.Contains));
      return RustNames.UniqueTypes(names, this.Edition, this._reserved, taken);
    }

    /// <summary>
    /// Finds the names types gave way to that the items of the crate do not write. A derive names a macro: a type of the
    /// same name takes nothing from it.
    /// </summary>
    private void FindNeedlesslyAvoided(IReadOnlyList<RsItem> items) {
      if (this._avoided.Count == 0)
        return;

      var written = Named([.. items.Select(item => item with { Attributes = [.. item.Attributes.Where(attribute => !attribute.StartsWith("derive(", StringComparison.Ordinal))] })]);
      written.UnionWith(this._uses.Select(path => path[(path.LastIndexOf(':') + 1)..]));
      this.NeedlesslyAvoided = [.. this._avoided.Where(name => !written.Contains(name))];
    }

  }

}
