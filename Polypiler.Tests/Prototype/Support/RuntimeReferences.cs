using System.Collections.Concurrent;
using Microsoft.CodeAnalysis;

namespace Polypiler.Prototype.Testing;

/// <summary>
/// The assemblies of the running .NET as references of a compilation, each made once per test process.
/// Roslyn reads the metadata of an assembly per reference object and shares what it read between the
/// compilations that name the same object: a fresh reference for every generated file made it decode the
/// core library thousands of times (#4121).
/// </summary>
internal static class RuntimeReferences {

  private static readonly ConcurrentDictionary<string, MetadataReference> _references = new();

  /// <summary>The reference to an assembly of the running .NET. A file a test writes is no such assembly: its reference is made anew.</summary>
  /// <param name="path">The path of the assembly.</param>
  public static MetadataReference Of(string path) => _references.GetOrAdd(path, static file => MetadataReference.CreateFromFile(file));

}
