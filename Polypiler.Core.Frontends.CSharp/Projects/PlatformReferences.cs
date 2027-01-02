using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Metadata;
using Microsoft.CodeAnalysis;

namespace Polypiler.Core.Frontends.CSharp;

/// <summary>
/// The assemblies of .NET a source is compiled with: the core library and the collections, and those whose
/// namespace or types a text names (#5031). What the import does not support is then refused where it is used, and
/// is no unknown name, which would say nothing about the rest of the source.
/// </summary>
internal static class PlatformReferences {

  /// <summary>What every source has: the core library, and the collections outside of it, such as <c>SortedDictionary</c>.</summary>
  private static readonly string[] _always = ["System.Private.CoreLib", "System.Collections"];

  /// <summary>The facade through which the other assemblies name the types of the core library.</summary>
  private const string Runtime = "System.Runtime";

  /// <summary>The words that name a part of .NET in a text, and the assemblies its types are in.</summary>
  private static readonly (string Word, string[] Assemblies)[] _parts = [
    ("AccessControl", ["System.Security.AccessControl", "System.IO.FileSystem.AccessControl"]),
    ("ArrayBufferWriter", ["System.Memory"]),
    ("Asn1", ["System.Formats.Asn1"]),
    ("CodePages", ["System.Text.Encoding.CodePages"]),
    ("ComponentModel", ["System.ObjectModel", "System.ComponentModel.Primitives"]),
    ("Compression", ["System.IO.Compression", "System.IO.Compression.Brotli"]),
    ("Concurrent", ["System.Collections.Concurrent"]),
    ("Console", ["System.Console"]),
    ("Cryptography", ["System.Security.Cryptography"]),
    ("Drawing", ["System.Drawing.Primitives"]),
    ("DriveInfo", ["System.IO.FileSystem.DriveInfo"]),
    ("Immutable", ["System.Collections.Immutable"]),
    ("InteropServices.JavaScript", ["System.Runtime.InteropServices.JavaScript"]),
    ("Json", ["System.Text.Json"]),
    ("Linq", ["System.Linq", "System.Linq.Parallel", "System.Linq.Queryable"]),
    ("Numerics", ["System.Runtime.Numerics"]),
    ("ObjectModel", ["System.ObjectModel"]),
    ("Parallel", ["System.Threading.Tasks.Parallel"]),
    ("Principal", ["System.Security.Principal.Windows"]),
    ("Process", ["System.Diagnostics.Process"]),
    ("ReadOnlySequence", ["System.Memory"]),
    ("RegularExpressions", ["System.Text.RegularExpressions"]),
    ("System.Net", ["System.Net.Primitives"]),
    ("System.Net.Http", ["System.Net.Http"]),
    ("Uri", ["System.Private.Uri"]),
    ("Win32", ["Microsoft.Win32.Registry"]),
    ("Xml", ["System.Private.Xml", "System.Private.Xml.Linq"])
  ];

  /// <summary>
  /// The assemblies whose types the base types and the signatures of another one name. Without them the compiler
  /// reports a type it does not know where such a member is used.
  /// </summary>
  private static readonly Dictionary<string, string[]> _needs = new() {
    ["Microsoft.Win32.Registry"] = ["System.Security.AccessControl", "System.Security.Principal.Windows"],
    ["System.ComponentModel.Primitives"] = ["System.Collections.NonGeneric", "System.ComponentModel"],
    ["System.Diagnostics.Process"] = ["Microsoft.Win32.Primitives", "System.Collections.NonGeneric", "System.Collections.Specialized", "System.ComponentModel.Primitives", "System.Diagnostics.FileVersionInfo", "System.Runtime.InteropServices"],
    ["System.Drawing.Primitives"] = ["System.Numerics.Vectors"],
    ["System.Formats.Asn1"] = ["System.Runtime.Numerics"],
    ["System.IO.Compression.Brotli"] = ["System.IO.Compression"],
    ["System.IO.FileSystem.AccessControl"] = ["System.Security.AccessControl", "System.Security.Principal.Windows"],
    ["System.Linq.Expressions"] = ["System.ObjectModel"],
    ["System.Linq.Parallel"] = ["System.Collections.Concurrent", "System.Linq"],
    ["System.Linq.Queryable"] = ["System.Linq", "System.Linq.Expressions"],
    ["System.Net.Http"] = ["System.Diagnostics.DiagnosticSource", "System.Net.Primitives", "System.Net.Security", "System.Private.Uri", "System.Security.Cryptography"],
    ["System.Net.Primitives"] = ["Microsoft.Win32.Primitives", "System.Private.Uri", "System.Runtime.InteropServices"],
    ["System.Net.Security"] = ["Microsoft.Win32.Primitives", "System.Memory", "System.Net.Primitives", "System.Security.Cryptography"],
    ["System.Private.Xml"] = ["System.Collections.NonGeneric", "System.Collections.Specialized", "System.Net.Primitives", "System.Private.Uri"],
    ["System.Private.Xml.Linq"] = ["System.Private.Xml"],
    ["System.Security.AccessControl"] = ["System.Collections.NonGeneric", "System.Security.Principal.Windows"],
    ["System.Security.Cryptography"] = ["System.Collections.NonGeneric", "System.Formats.Asn1", "System.Net.Primitives", "System.Private.Uri", "System.Runtime.InteropServices", "System.Runtime.Numerics"],
    ["System.Security.Principal.Windows"] = ["System.Security.Claims"],
    ["System.Text.Json"] = ["System.IO.Pipelines", "System.Memory", "System.Private.Uri", "System.Text.Encodings.Web"],
    ["System.Text.RegularExpressions"] = ["System.Reflection.Emit.ILGeneration"],
    ["System.Threading.Tasks.Parallel"] = ["System.Collections.Concurrent"]
  };

  private static readonly ConcurrentDictionary<string, MetadataReference> _loaded = new();

  /// <summary>Every assembly a source may be compiled with; a trimmed publish has to keep each of them whole.</summary>
  internal static IReadOnlyCollection<string> Assemblies { get; } = WithNeeds([.. _always, Runtime, .. _parts.SelectMany(part => part.Assemblies)]);

  /// <summary>The words that name a part of .NET.</summary>
  internal static IEnumerable<string> Words => _parts.Select(part => part.Word);

  /// <summary>The references of sources with these texts and the usings beside them.</summary>
  internal static IReadOnlyList<MetadataReference> Of(IEnumerable<string> texts, IEnumerable<string> usings) {
    string[] all = [.. texts, .. usings];
    var named = _parts.Where(part => all.Any(text => text.Contains(part.Word, StringComparison.Ordinal))).SelectMany(part => part.Assemblies).ToList();
    if (named.Count > 0)
      named.Add(Runtime);
    return [.. _always.Concat(WithNeeds(named)).Select(name => _loaded.GetOrAdd(name, Loaded))];
  }

  /// <summary>The assemblies with all those they need, and those these need.</summary>
  private static HashSet<string> WithNeeds(IEnumerable<string> assemblies) {
    var found = new HashSet<string>();
    var open = new Stack<string>(assemblies);
    while (open.TryPop(out var name))
      if (found.Add(name))
        foreach (var needed in _needs.GetValueOrDefault(name, []))
          open.Push(needed);
    return found;
  }

  /// <summary>
  /// An assembly of the running process as a compiler reference. It is read from memory rather than
  /// from a file, so it is also there in a single-file executable.
  /// </summary>
  private static unsafe MetadataReference Loaded(string name) {
    Assembly.Load(name).TryGetRawMetadata(out var blob, out var length);
    return AssemblyMetadata.Create(ModuleMetadata.CreateFromMetadata((nint)blob, length)).GetReference();
  }

}
