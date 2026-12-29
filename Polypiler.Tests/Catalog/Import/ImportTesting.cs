using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Polypiler.Catalog;
using Polypiler.Catalog.Import;
using Polypiler.Core;

namespace Polypiler.Tests.Catalog.Import;

/// <summary>A temporary tree for the import tests, removed on dispose.</summary>
internal sealed class TempTree : IDisposable {

  public TempTree() {
    this.Root = Path.Combine(Path.GetTempPath(), "polypiler-import-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(this.Root);
  }

  public string Root { get; }

  public string PathOf(string relative) => Path.Combine(this.Root, relative.Replace('/', Path.DirectorySeparatorChar));

  public string Write(string relative, string text) {
    var file = this.PathOf(relative);
    Directory.CreateDirectory(Path.GetDirectoryName(file)!);
    File.WriteAllText(file, text);
    return file;
  }

  public string Read(string relative) => File.ReadAllText(this.PathOf(relative));

  public bool Exists(string relative) => File.Exists(this.PathOf(relative));

  public void Dispose() {
    try {
      Directory.Delete(this.Root, true);
    } catch (IOException) {
      // A process of the test still holds a file; the temporary folder is left to the system.
    }
  }

}

/// <summary>Source files by path: every file exists under the tree root, with the licence given.</summary>
internal sealed class FakeSources(string root) : ISourceFiles {

  public Dictionary<string, string?> Licences { get; } = new(StringComparer.Ordinal);

  public HashSet<string> Missing { get; } = new(StringComparer.Ordinal);

  public string Commit { get; set; } = "b3a8a8e92cbca83475986391c3cac56f0b185d29";

  public SourceLocation Locate(string repository, string path)
    => this.Missing.Contains(path)
      ? new(null, null, Diagnostic.Create(new DiagnosticDescriptor("PLY0025", DiagnosticSeverity.Error, ExitCode.EnvironmentError, "{0}", "corpus.path"), null, $"'{path}' does not exist in {repository} at {this.Commit}"))
      : new(Path.Combine(root, path), this.Commit, null) { Notice = path.EndsWith(".c", StringComparison.Ordinal) ? null : "LICENSE" };

  public SourceLicence Licence(string repository, string path)
    => this.Licences.TryGetValue(path, out var licence) ? new(licence, licence is null ? "no licence was found" : null) : new("LGPL-3.0-or-later", null);

}

/// <summary>The standings of the import tests: GPL-2.0-only is reference-only, PROPRIETARY denied, '(' unparsable, the rest allowed.</summary>
internal sealed class FakeRules : ILicenceRules {

  public LicenceStanding Standing(string expression) => expression switch {
    "GPL-2.0-only" => LicenceStanding.ReferenceOnly,
    "PROPRIETARY" => LicenceStanding.Denied,
    "(" => LicenceStanding.Unparsable,
    _ => LicenceStanding.Allowed
  };

  public bool RequiresGpl(string expression) => expression is "GPL-3.0-only" or "GPL-3.0-or-later" or "GPL-2.0-or-later";

}

/// <summary>A runner that answers every process with a function of its toolchain and arguments, and records them.</summary>
internal sealed class FakeRunner(Func<string, IReadOnlyList<string>, ExtractorRun> answer) : IExtractorRunner {

  public List<(string Toolchain, IReadOnlyList<string> Arguments, TimeSpan Timeout)> Runs { get; } = [];

  public ExtractorRun Run(string toolchain, IReadOnlyList<string> arguments, TimeSpan timeout) {
    this.Runs.Add((toolchain, arguments, timeout));
    return answer(toolchain, arguments);
  }

  /// <summary>Prints the lines given.</summary>
  public static FakeRunner Printing(params string[] lines) => new((_, _) => new(ExtractorEnd.Exited, 0, string.Concat(lines.Select(line => line + "\n")), ""));

  /// <summary>Prints, for a reference run, the result of a function of the input hex.</summary>
  public static FakeRunner Computing(Func<string, string> output) => new((_, arguments) => new(ExtractorEnd.Exited, 0, output(arguments[^1]) + "\n", ""));

}

/// <summary>Descriptors and entries for the import tests.</summary>
internal static class ImportTesting {

  public const string Header = """
    schema: 1
    family: demo
    repository: Hawkynt/Polypiler
    issue: CAT-IMPORT-TOOL
    take: [identity, vectors, source]
    entries:
    """;

  /// <summary>One entry of the descriptor text, indented under <c>entries</c>.</summary>
  public static string Entry(string id = "demo.checksum.fletcher16", string path = "src/fletcher16.cs", string vectors = Published, string extra = "")
    => $$"""
        - id: {{id}}
          title: Fletcher-16
          summary: Fletcher-16 checksum
          path: {{path}}
          language: csharp
          exports: [{name: Fletcher16, signature: "(bytes: u8[]) -> u16"}]
          determinism: deterministic
          exactness: bit-exact
      {{extra}}
          vectors:
      {{vectors}}
      """;

  public const string Published = """
          - {extractor: published, export: Fletcher16, reference: "Fletcher 1982", values: [{input: "6162636465", output: "C8F0"}]}
    """;

  public const string Reference = """
          - {extractor: reference-run, export: Fletcher16, toolchain: python, command: ["{root}/ref.py", "{input}"], inputs: ["6162636465"], implementation: independent}
    """;

  public const string Upstream = """
          - {extractor: cipher-node, export: Fletcher16, algorithm: "Fletcher-16"}
    """;

  public static FamilyDescriptor Descriptor(string entries, string header = Header)
    => FamilyDescriptorLoader.Parse(header + "\n" + entries, "tests/demo.yaml");

  public static ImportOptions Options(TempTree tree, ISourceFiles sources, IExtractorRunner runner)
    => new(tree.Root, Path.Combine(tree.Root, "spec"), Path.Combine(tree.Root, "catalog"), sources, new FakeRules(), runner) { Protocols = ProtocolRegistry.DirectOnly };

}
