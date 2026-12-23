using System.Collections.Generic;
using System.Linq;
using Polypiler.Core;
using Polypiler.Core.Frontends.Elf;
using Polypiler.Core.IR;
using Polypiler.Core.Verification.Manifests;

namespace Polypiler.Cli;

public sealed partial class TranslateCommand {

  private static Frontend ElfFrontend() => new("elf", [new(Export, "<symbol>")], ElfExportMisuse, null, ImportElf) { Recovers = true };

  private static string? ElfExportMisuse(IReadOnlyDictionary<string, string> options)
    => !options.TryGetValue(Export, out var name) || string.IsNullOrWhiteSpace(name) || name.Contains(',')
      ? "the ELF frontend requires --export with exactly one function symbol"
      : null;

  private static (IrModule? Module, int ExitCode, IReadOnlyList<ManifestMessage> Caveats) ImportElf(
    string file, byte[] bytes, IReadOnlyDictionary<string, string> options, CliContext context) {
    var imported = ElfScalarFrontend.Import(file, bytes, options[Export], new X86Protected32Decoder());
    foreach (var diagnostic in imported.Diagnostics)
      context.Report(diagnostic);

    var error = imported.Diagnostics.FirstOrDefault(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
    return (imported.Module, error?.ExitCode is { } code ? (int)code : InvalidSource, []);
  }

}
