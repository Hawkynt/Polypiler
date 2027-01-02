using System;
using System.Collections.Generic;
using System.CommandLine;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Polypiler.Core;
using Polypiler.Core.Backends.Batch;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Backends.JavaScript;
using Polypiler.Core.Backends.Jvm;
using Polypiler.Core.Backends.Msil;
using Polypiler.Core.Backends.Perl;
using Polypiler.Core.Backends.Go;
using Polypiler.Core.Backends.Kotlin;
using Polypiler.Core.Backends.Python;
using Polypiler.Core.Backends.Rust;
using Polypiler.Core.Backends.VBScript;
using Polypiler.Core.Backends.VisualBasic;
using Polypiler.Core.Backends.PowerBasic;
using Polypiler.Core.Frontends.Batch;
using Polypiler.Core.Frontends.Cpp;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.Frontends.Jvm;
using Polypiler.Core.Frontends.Msil;
using Polypiler.Core.Frontends.Perl;
using Polypiler.Core.Frontends.Go;
using Polypiler.Core.Frontends.C;
using Polypiler.Core.Frontends.Java;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Core.Frontends.PowerBasic;
using Polypiler.Core.Frontends.Python;
using Polypiler.Core.Frontends.Rust;
using Polypiler.Core.Frontends.Rust.Cargo;
using Polypiler.Core.Frontends.VBScript;
using Polypiler.Core.Frontends.VisualBasic;
using Polypiler.Core.Frontends.VisualBasic.Net;
using Polypiler.Core.Frontends.X86.Asm;
using Polypiler.Core.IR;
using Polypiler.Core.Legalize;
using Polypiler.Core.Legalize.Capabilities;
using Polypiler.Core.Backends.CSharp.Passes;
using Polypiler.Core.Backends.JavaScript.Passes;
using Polypiler.Core.Backends.Python.Passes;
using Polypiler.Core.Backends.Rust.Passes;
using Polypiler.Core.Backends.Go.Passes;
using Polypiler.Core.Backends.Kotlin.Passes;
using Polypiler.Core.Backends.VisualBasic.Passes;
using Polypiler.Core.Backends.PowerBasic.Passes;
using Polypiler.Core.Optimize;
using Polypiler.Core.Optimize.Passes;
using Polypiler.Core.Optimize.Specialize;
using Polypiler.Core.Optimize.Target;
using Polypiler.Core.Recognize;
using Polypiler.Core.Verification.Manifests;

namespace Polypiler.Cli;

/// <summary>
/// The <c>translate</c> command of the prototype:
/// <c>polypiler translate &lt;path&gt;... --from &lt;csharp|javascript|python|rust&gt; --to &lt;javascript|csharp|python|rust&gt; --output &lt;directory&gt;</c>.
/// A target language may take a profile. <c>--profile</c> is one option that every target reads its
/// own way: for C# it names the target framework, and <c>--langversion</c> raises the version of the
/// language above the one the profile brings; for JavaScript it names the language level, and
/// <c>--module</c>, <c>--global</c> and <c>--typed-arrays</c> say how the file is packaged and what
/// an ECMAScript 5 engine has, and <c>--js-host</c> whether it runs on node or in a browser (ADR 0010); for Rust it names the edition, <c>--rust-version</c> raises the
/// minimum supported Rust version above the one the edition brings, and <c>--trap-policy</c> chooses
/// whether a trap panics or is an error value (ADR 0008). The pipeline options <c>--opt</c>, <c>--disable-opt</c> and
/// <c>--explain-opt</c> (ADR 0004) apply to every pair: the optimizer runs between the frontend and
/// the backend, and the target passes between the backend's syntax tree and its printer (#1336),
/// unless <c>--opt none</c> says otherwise; the rules of the one and the passes of the other share
/// one namespace of optimization numbers. The foundation checks the command line
/// against the grammar; the command refuses, as <c>PLY0003</c>, a language it does not know and an
/// option that does not apply to the chosen languages or has a value they do not take. Beside the
/// files it writes <c>polypiler.manifest.json</c> (PRD §10.2), in the state <c>generated</c>: the
/// inputs with their hashes, the profiles, the exported functions, the intrinsics, the floating-point
/// record the header of each file carries, the helpers the backend emitted with their origin and
/// licence, the licence of the output (<see cref="OutputLicence"/>: the input's
/// <c>SPDX-License-Identifier</c> header with the helpers' licences, <c>NOASSERTION</c> without a
/// header), the optimizations applied, the caveats and warnings, and the command line that writes the
/// output again, with its paths relative to the output directory.
/// </summary>
public sealed partial class TranslateCommand : ICliCommand {

  /// <summary>Exit code when the source, or the IR for the chosen target, uses a construct that is not supported.</summary>
  public const int UnsupportedConstruct = (int)ExitCode.UnsupportedConstruct;

  /// <summary>Exit code when the source is not valid in its own language.</summary>
  public const int InvalidSource = (int)ExitCode.InvalidSource;

  /// <summary>Exit code for an error inside Polypiler itself.</summary>
  public const int InternalError = (int)ExitCode.InternalError;

  private const string From = "--from";
  private const string To = "--to";
  private const string Output = "--output";
  private const string Namespace = "--namespace";
  private const string Export = "--export";
  private const string ExplainTypes = "--explain-types";
  private const string JsDocContracts = "--jsdoc-contracts";
  private const string Profile = "--profile";
  private const string BatchDialectOption = "--batch-dialect";
  private const string LangVersion = "--langversion";
  private const string Module = "--module";
  private const string Global = "--global";
  private const string TypedArrays = "--typed-arrays";
  private const string JsHost = "--js-host";
  private const string Float = "--float";
  private const string Opt = "--opt";
  private const string DisableOpt = "--disable-opt";
  private const string ExplainOpt = "--explain-opt";
  private const string DumpIr = "--dump-ir";
  private const string Compat = "--compat";
  private const string TypeReportOption = "--type-report";
  private const string RemarksOption = "--remarks";
  private const string Instantiate = "--instantiate";
  private const string Bind = "--bind";
  private const string RustVersion = "--rust-version";
  private const string OverflowChecksOption = "--overflow-checks";
  private const string CargoProfileOption = "--cargo-profile";
  private const string DebugAssertionsOption = "--debug-assertions";
  private const string TrapPolicyOption = "--trap-policy";
  private const string AllowUnsafe = "--allow-unsafe";
  private const string PerlContractOption = "--perl-contract";
  private const string ByteStorageOption = "--byte-storage";
  private const string ObjectModelOption = "--object-model";
  private const string OutputTypeOption = "--output-type";
  private const string PackageFormatOption = "--package-format";
  private const string VBScriptContractOption = "--vbscript-contract";
  private const string GoModuleOption = "--go-module";
  private const string VbLocaleOption = "--vb-locale";
  private const string VbDialectOption = "--vb-dialect";
  private const string PbDialectOption = "--pb-dialect";
  private const string VbLanguageVersionOption = "--vb-langversion";
  private const string VbRemoveIntegerChecksOption = "--vb-removeintchecks";
  private const string VbIntegerChecksOption = "--vb-integer-checks";

  /// <summary>Another Kotlin file compiled with the one translated, whose declarations it uses.</summary>
  private const string KotlinWithOption = "--kotlin-with";

  /// <summary>The version of Python 3 a Python source is parsed for, such as <c>3.10</c>.</summary>
  private const string PythonVersionOption = "--python-version";

  /// <summary>The Java SE release a Java source is parsed as, <c>17</c> or <c>21</c>.</summary>
  private const string JavaReleaseOption = "--java-release";

  /// <summary>The caveat that records the overflow mode of a Rust import and where it came from.</summary>
  public const string RustOverflowCaveat = "rs-overflow-checks";

  private static readonly string[] _required = [From, To, Output];

  // --to may be left out with --dump-ir alone, which writes the IR after the shared passes (#3429).
  private static readonly string[] _declaredRequired = [From, Output];

  /// <summary>The name of the operand.</summary>
  private const string Operand = "path";

  /// <summary>What every option says in the help, by its name.</summary>
  private static readonly Dictionary<string, string> _descriptions = new(StringComparer.Ordinal) {
    [From] = "the source language",
    [To] = "the target language",
    [Output] = "the directory to write into; it is created when it does not exist",
    [Opt] = "the optimization level",
    [DisableOpt] = "optimizations not to apply",
    [ExplainOpt] = "write every optimization applied to standard error",
    [DumpIr] = "write the IR the backend receives as text to <output>/<file>.ir.txt; without --to, the IR after the shared passes",
    [Compat] = "the compatibility contract: semantic (the default) keeps what the source language defines, hardware also the width of every memory access (ADR 0014)",
    [RemarksOption] = "write every rewrite the rules applied or refused, with its proof or its reason code, as JSON, to a file or to standard output for -",
    [TypeReportOption] = "write how statically typed the translation is, as JSON, to a file or to standard output for -",
    [Exclude] = "files and folders to leave out of a folder: a name, or a path from the folder, with *, ? and **",
    [ImplicitUsingsOption] = "C#: every file has the usings the .NET SDK adds to a project with ImplicitUsings",
    [EntryOption] = "C#: a type or a member of one, repeatable; only what it needs of the files is translated, and only that is reported",
    [Export] = "the functions or methods to translate (JavaScript, MSIL, JVM or ELF); required for ELF",
    [ExplainTypes] = "JavaScript: write why every value has its type to standard output",
    [JsDocContracts] = "JavaScript: a JSDoc integer type of a parameter is a contract the calls of the file are checked against, not a hint",
    [BatchDialectOption] = "Batch source: cmd.exe (the default) or MS-DOS 6.22 COMMAND.COM",
    [Profile] = "the target profile: a target framework of C#, a language level of JavaScript, a version of Python, an edition of Rust, a Perl version, a C++ standard, a VBScript version, a classic Visual Basic dialect, an MSIL framework, a JVM classfile version, a Go language version or a Kotlin language version with its JVM target",
    [Module] = "JavaScript: how the file is packaged",
    [Global] = "JavaScript: the global object a script declares",
    [TypedArrays] = "JavaScript: an ECMAScript 5 engine with typed arrays",
    [JsHost] = "JavaScript: the host, node (the default of esm and cjs) or browser (the default of iife)",
    [Float] = "the floating-point mode",
    [Namespace] = "C# and C++: the namespace of the generated code",
    [Instantiate] = "C#: an instantiation of a public generic method that the class itself does not use",
    [OverflowChecksOption] = "Rust: what an overflowing operator does, as rustc -C overflow-checks: panic (debug) or wrap (release); by default what the Cargo profile gives",
    [CargoProfileOption] = "Rust: the Cargo profile whose overflow-checks apply when --overflow-checks is not given (default: dev)",
    [DebugAssertionsOption] = "Rust: whether debug_assert! asserts, as rustc -C debug-assertions: on (debug) or off (release); a source with one needs it",
    [LangVersion] = "C#: the language version, above the one of the profile",
    [RustVersion] = "Rust: the minimum supported Rust version, above the one of the edition",
    [TrapPolicyOption] = "Rust: what a trap is: a panic (the default) or an error value, every function a trap can leave returning a Result (ADR 0008)",
    [AllowUnsafe] = "Rust: allow the one unsafe lowering, a mutable overlay view, which the crate then has to pass Miri with; refused with PLY1567 otherwise",
    [Bind] = "JavaScript: the binding module or global object of a native library, repeatable",
    [PerlContractOption] = "Perl: file holding source contract lines for exported subroutines",
    [ByteStorageOption] = "Perl: how u8[] byte buffers are stored (array or string)",
    [ObjectModelOption] = "Perl: object representation for classes and interfaces (blessed, moose or inside-out)",
    [OutputTypeOption] = "MSIL: whether to emit a class library (library) or a runnable console executable (exe)",
    [PackageFormatOption] = "JVM: whether to emit a JAR archive (jar) or standalone class files (class)",
    [VBScriptContractOption] = "VBScript: file or inline contract line specifying parameter, return or field types",
    [GoModuleOption] = "Go: the module path go.mod declares, whose last element names the package",
    [VbLocaleOption] = "classic Visual Basic source: the regional settings it runs under, whose separators CStr writes and CDbl reads (default en-US)",
    [PbDialectOption] = "PowerBASIC source: the dialect it is read in, pb35 (PowerBASIC 3.5 for DOS, the default) or pb36",
    [VbDialectOption] = "classic Visual Basic source: the dialect it is read in, vb6, vba6, vba7 or vba7-64 (the default, which alone has LongLong)",
    [VbLanguageVersionOption] = "Visual Basic .NET source (.vb): the language version it is compiled as, 9 to 16.9 (the default)",
    [VbIntegerChecksOption] = "Visual Basic .NET target (vbnet/...): a project with integer checks on, its wrapping arithmetic written out, instead of RemoveIntegerChecks",
    [VbRemoveIntegerChecksOption] = "Visual Basic .NET source (.vb): integer arithmetic wraps instead of throwing an OverflowException, as /removeintchecks compiles it",
    [KotlinWithOption] = "Kotlin source: another file of the package compiled with the file, whose declarations it uses and which is translated with it, repeatable",
    [PythonVersionOption] = "Python source: the version of Python 3 the source is written for, 3.8 to 3.14 (the default); later constructs are syntax errors",
    [JavaReleaseOption] = "Java source: the Java SE release the source is parsed as, 17 or 21 (the default); what javac's parser refuses at that release is a syntax error"
  };

  private readonly Backend[] _backendsOfThis;

  /// <summary>Creates the command with the standard backends.</summary>
  public TranslateCommand() : this(_backends) {
  }

  private TranslateCommand(Backend[] backends) => this._backendsOfThis = backends;

  /// <inheritdoc/>
  public string Name => "translate";

  /// <inheritdoc/>
  public string Description => "translate source files or folders into another language; a prototype for small subsets of its languages, see the README for the planned interface";

  /// <summary>The options of the pass pipeline, which every pair of languages takes.</summary>
  private static readonly OptionSpec[] _pipeline = [new(Opt, "<none|default>"), new(DisableOpt, "<O####>[,<O####>...]"), new(ExplainOpt, null), new(DumpIr, null), new(Compat, "<semantic|hardware>"), new(TypeReportOption, "<path|->"), new(RemarksOption, "<path|->"), new(Exclude, "<glob>")];

  /// <summary>The extensions of the files a folder is searched for, by source language; a file that is named itself may have any.</summary>
  private static readonly Dictionary<string, string[]> _extensions = new(StringComparer.Ordinal) {
    ["csharp"] = [".cs"], ["javascript"] = [".js", ".mjs", ".cjs"], ["python"] = [".py"], ["rust"] = [".rs"], ["perl"] = [".pl", ".pm"], ["batch"] = [".bat", ".cmd"],
    ["msil"] = [".dll", ".exe"], ["jvm"] = [".class", ".jar"], ["elf"] = [".elf", ".so", ".o"], ["cpp"] = [".cpp", ".cc", ".cxx"], ["vbscript"] = [".vbs"], ["visualbasic"] = [".vb", ".bas", ".cls"],
    ["go"] = [".go"], ["powerbasic"] = [".bas"], ["kotlin"] = [".kt"], ["java"] = [".java"], ["x86-asm"] = [".asm"], ["c"] = [".c"]
  };

  /// <summary>The source languages; another one is another entry.</summary>
  private static readonly Frontend[] _frontends = [
    new("csharp", [new(Instantiate, "<method[type,...]>"), new(ImplicitUsingsOption, null), new(EntryOption, "<type[.member]>")], options => InstantiateMisuse(options) ?? EntryMisuse(options), null) { ReadsProjects = true },
    new("javascript", [new(Export, "<name>[,<name>...]"), new(ExplainTypes, null), new(JsDocContracts, null)], ExportMisuse, ImportJavaScript),
    new("python", [new(PythonVersionOption, "<3.8..3.14>")], PythonVersionMisuse, ImportPython),
    new("rust", [new(OverflowChecksOption, "<panic|wrap>"), new(CargoProfileOption, "<name>"), new(DebugAssertionsOption, "<on|off>")], OverflowChecksMisuse, ImportRust),
    new("perl", [new(PerlContractOption, "<file-or-line>")], _ => null, ImportPerl),
    new("batch", [new(BatchDialectOption, "<cmd|dos622>")], BatchDialectMisuse, ImportBatch),
    new("msil", [new(Export, "<name>[,<name>...]")], ExportMisuse, null, ImportMsil),
    new("jvm", [new(Export, "<name>[,<name>...]")], ExportMisuse, null, ImportJvm),
    ElfFrontend(),
    new("cpp", [], _ => null, ImportCpp),
    new("vbscript", [new(VBScriptContractOption, "<file-or-line>")], _ => null, ImportVBScript),
    new("visualbasic", [new(VbLocaleOption, "<" + string.Join('|', VisualBasicLocale.All.Select(locale => locale.Name)) + ">"), new(VbDialectOption, "<" + string.Join('|', VisualBasicFrontend.Dialects) + ">"), new(VbLanguageVersionOption, "<9..16.9>"), new(VbRemoveIntegerChecksOption, null)], VbLocaleMisuse, ImportVisualBasic),
    new("go", [], _ => null, ImportGo),
    new("powerbasic", [new(PbDialectOption, "<" + string.Join('|', PowerBasicFrontend.Dialects) + ">")], PbDialectMisuse, ImportPowerBasic) { Decode = PowerBasicText },
    new("kotlin", [new(KotlinWithOption, "<file>")], _ => null, null) { ImportSet = ImportKotlin },
    new("java", [new(JavaReleaseOption, "<" + string.Join('|', JavaFrontend.Releases) + ">")], JavaReleaseMisuse, ImportJava),
    new("x86-asm", [], _ => null, ImportX86Asm),
    new("c", [], _ => null, ImportC)
  ];

  /// <summary>The target languages; another one is another entry.</summary>
  private static readonly Backend[] _backends = [
    JavaScript(JavaScriptCapabilities.Standard, Implementations),
    CSharp(CSharpCapabilities.Default, Implementations),
    Python(PythonCapabilities.Standard, Implementations),
    Rust(RustCapabilities.Default, Implementations),
    Perl(Implementations),
    Batch(Implementations),
    Msil(Implementations),
    Jvm(Implementations),
    Cpp(Implementations),
    Elf(),
    VBScript(Implementations),
    VisualBasic(Implementations),
    Go(GoCapabilities.Standard, Implementations),
    Kotlin(Implementations),
    PowerBasic(Implementations)
  ];

  /// <summary>
  /// Declares the operands <c>&lt;path&gt;...</c> and the options of the pipeline and of every language,
  /// each once; <c>--from</c>, <c>--to</c> and <c>--output</c> are required. Which of them apply
  /// depends on the languages chosen, which <see cref="Execute"/> checks.
  /// </summary>
  /// <param name="command">The command to add the symbols to.</param>
  public void Configure(Command command) {
    ArgumentNullException.ThrowIfNull(command);
    command.Arguments.Add(Sources());
    foreach (var option in this.AllOptions())
      command.Options.Add(Declared(option));

    OptionRules.RequiredUnless(command, command.Options.First(option => option.Name == To), command.Options.First(option => option.Name == DumpIr));
  }

  /// <summary>The operands, which name what to read.</summary>
  private static Argument<string[]> Sources() => new(Operand) { Description = "the source files, and folders whose files of the source language are read, at any depth", Arity = ArgumentArity.OneOrMore };

  /// <summary>The languages and the directory, the options of the pipeline and those of every language, each once.</summary>
  private IEnumerable<OptionSpec> AllOptions() {
    OptionSpec[] required = [
      new(From, Choice(_frontends.Select(frontend => frontend.Name))), new(To, Choice(this._backendsOfThis.Select(backend => backend.Name))), new(Output, "<directory>")
    ];
    return required
      .Concat(_pipeline)
      .Concat(_frontends.SelectMany(frontend => frontend.Options))
      .Concat(this._backendsOfThis.SelectMany(backend => backend.Options))
      .DistinctBy(option => option.Name);
  }

  /// <summary>The option of the command line for an option of the command: a flag, a list or a single value.</summary>
  private static Option Declared(OptionSpec option) {
    var description = _descriptions[option.Name];
    if (option.Value is null)
      return new Option<bool>(option.Name) { Description = description };

    var helpName = option.Value[1..option.Value.IndexOf('>')];
    return option.Name is DisableOpt or Exclude or EntryOption or Export or Instantiate or Bind or PerlContractOption or VBScriptContractOption or KotlinWithOption
      ? new Option<string[]>(option.Name) { Description = description, HelpName = helpName }
      : new Option<string>(option.Name) { Description = description, HelpName = helpName, Required = _declaredRequired.Contains(option.Name) };
  }

  /// <summary>Runs the command with the standard languages.</summary>
  /// <param name="arguments">The arguments after the word <c>translate</c>.</param>
  /// <param name="output">Receives the names of the files written.</param>
  /// <param name="error">Receives the diagnostics and the caveats of an import.</param>
  /// <returns>The process exit code.</returns>
  public static int Run(IReadOnlyList<string> arguments, TextWriter output, TextWriter error)
    => Run(arguments, output, error, _backends);

  /// <summary>Runs the command with a table of its own for what each JavaScript profile has.</summary>
  /// <param name="arguments">The arguments after the word <c>translate</c>.</param>
  /// <param name="output">Receives the names of the files written.</param>
  /// <param name="error">Receives the diagnostics and the caveats of an import.</param>
  /// <param name="capabilities">The table the JavaScript backend chooses its constructs from.</param>
  /// <returns>The process exit code.</returns>
  public static int Run(IReadOnlyList<string> arguments, TextWriter output, TextWriter error, JavaScriptCapabilities capabilities)
    => Run(arguments, output, error, [JavaScript(capabilities, Implementations), CSharp(CSharpCapabilities.Default, Implementations), Python(PythonCapabilities.Standard, Implementations), Rust(RustCapabilities.Default, Implementations), Perl(Implementations), Batch(Implementations), Msil(Implementations), Jvm(Implementations), Cpp(Implementations), VBScript(Implementations), Go(GoCapabilities.Standard, Implementations), VisualBasic(Implementations), Kotlin(Implementations), PowerBasic(Implementations)]);

  /// <summary>Runs the command with portable floating-point implementations of the caller's in place of the precomputed ones.</summary>
  /// <param name="arguments">The arguments after the word <c>translate</c>.</param>
  /// <param name="output">Receives the names of the files written.</param>
  /// <param name="error">Receives the diagnostics and the caveats of an import.</param>
  /// <param name="implementations">
  /// Gives the implementations when a translation needs one; an <see cref="InvalidDataException"/> it
  /// throws is reported as damaged precomputed data, an internal error.
  /// </param>
  /// <returns>The process exit code.</returns>
  public static int Run(IReadOnlyList<string> arguments, TextWriter output, TextWriter error, Func<IrModule> implementations)
    => Run(arguments, output, error, [JavaScript(JavaScriptCapabilities.Standard, implementations), CSharp(CSharpCapabilities.Default, implementations), Python(PythonCapabilities.Standard, implementations), Rust(RustCapabilities.Default, implementations), Perl(implementations), Batch(implementations), Msil(implementations), Jvm(implementations), Cpp(implementations), VBScript(implementations), Go(GoCapabilities.Standard, implementations), VisualBasic(implementations), Kotlin(implementations), PowerBasic(implementations)]);

  /// <summary>Runs <c>polypiler translate</c> with the arguments, the command made with the given backends.</summary>
  private static int Run(IReadOnlyList<string> arguments, TextWriter output, TextWriter error, Backend[] backends) {
    var registry = new CommandRegistry();
    registry.Add(new TranslateCommand(backends));
    return Program.Run(["translate", .. arguments], output, error, registry, Directory.GetCurrentDirectory());
  }

  /// <inheritdoc/>
  public int Execute(ParseResult parse, CliContext context) {
    ArgumentNullException.ThrowIfNull(parse);
    ArgumentNullException.ThrowIfNull(context);
    var operands = Operands(parse);
    var options = Given(parse);
    if (!this.Chosen(options, context, out var frontend, out var backend))
      return (int)ExitCode.UsageError;

    if (Read(operands, frontend, options, context, out var source) is not (int)ExitCode.Success and var unread)
      return unread;

    var (module, exitCode, caveats) = Imported(source, frontend, options, context, out var needed);
    if (module is null)
      return exitCode;

    var file = source.NameOf(module);
    if (Rewritten(file, module, options, context, backend, ref caveats, out exitCode) is not var (optimized, applications, remarks))
      return exitCode;

    if (options.TryGetValue(TypeReportOption, out var report) && !WriteTypeReport(report, optimized, frontend.Name, context))
      return (int)ExitCode.EnvironmentError;
    if (options.TryGetValue(RemarksOption, out var path) && !WriteReport(path, RemarkReport.Json(remarks), context))
      return (int)ExitCode.EnvironmentError;
    if (backend is null)
      return Dumped(optimized, file, options, context) ? (int)ExitCode.Success : (int)ExitCode.EnvironmentError;

    return Emit(optimized, options, context, backend, new Record(file, needed, frontend.Name, caveats, applications, frontend.ImportBytes is not null, frontend.Recovers) { ProjectFiles = source.ProjectFiles });
  }

  /// <summary>The operands of a command line.</summary>
  private static string[] Operands(ParseResult parse) => parse.GetValue((Argument<string[]>)parse.CommandResult.Command.Arguments[0])!;

  /// <summary>The options a command line gives, by their names.</summary>
  private static Dictionary<string, string> Given(ParseResult parse) {
    var symbol = parse.CommandResult.Command;
    var options = new Dictionary<string, string>(StringComparer.Ordinal);
    // The options contributed to the command belong to their areas, which read them; the command reads its own.
    foreach (var option in symbol.Options.Where(option => _descriptions.ContainsKey(option.Name)))
      if (parse.GetResult(option) is { Implicit: false })
        options[option.Name] = option switch {
          Option<bool> => "",
          Option<string[]> list => string.Join(option.Name is PerlContractOption or VBScriptContractOption or KotlinWithOption ? '\n' : ',', parse.GetValue(list)!),
          _ => parse.GetValue((Option<string>)option)!
        };

    return options;
  }

  /// <summary>Finds the languages the options name.</summary>
  /// <returns><see langword="false"/> after the diagnostic that says what is wrong with the options.</returns>
  private bool Chosen(IReadOnlyDictionary<string, string> options, CliContext context, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out Frontend? frontend, out Backend? backend) {
    backend = null;
    frontend = _frontends.FirstOrDefault(candidate => candidate.Name == options[From]);
    if (frontend is null)
      return Misused(context, $"unknown source language '{options[From]}'; the prototype reads {Listed(_frontends.Select(candidate => candidate.Name))}");

    var backends = this._backendsOfThis;
    // Without --to (only with --dump-ir, which the grammar checks) no backend reads the module.
    if (options.TryGetValue(To, out var target) && (backend = backends.FirstOrDefault(candidate => candidate.Name == target)) is null)
      return Misused(context, $"unknown target language '{target}'; the prototype writes {Listed(backends.Select(candidate => candidate.Name))}");

    // An option that is not required belongs to a source or to a target language, and only to the chosen one.
    var (from, to) = (frontend, backend);
    var foreign = options.Keys.FirstOrDefault(option => !_required.Contains(option) && _pipeline.All(pipeline => pipeline.Name != option) && !from.Has(option) && to?.Has(option) != true);
    var misuse = foreign is null ? PipelineMisuse(options) ?? frontend.Misuse(options) ?? backend?.Misuse(options)
      : _frontends.Any(candidate => candidate.Has(foreign)) ? $"the option '{foreign}' does not apply to the source language '{frontend.Name}'"
      : backend is null ? $"the option '{foreign}' applies to a target language, and --to names none"
      : $"the option '{foreign}' does not apply to the target language '{backend.Name}'";
    return misuse is null || Misused(context, misuse);

    static bool Misused(CliContext context, string message) {
      Refuse(context, message);
      return false;
    }
  }

  /// <summary>What a translation reads.</summary>
  /// <param name="Project">The project the files are of, or <see langword="null"/>.</param>
  /// <param name="Inputs">The files, at least one, sorted by name.</param>
  /// <param name="ProjectFiles">The project files.</param>
  private sealed record Source(CSharpProject? Project, IReadOnlyList<SourceInput> Inputs, IReadOnlyList<SourceInput> ProjectFiles) {

    /// <summary>What is said about the module: about its file where there is one, and about several together by the name of the module.</summary>
    public string NameOf(IrModule module) => this.Inputs.Count > 1 ? module.Name : this.Inputs[0].Name;

  }

  /// <summary>Reads what the operands name.</summary>
  /// <returns>0, or the exit code after the diagnostic that says why there is nothing.</returns>
  private static int Read(string[] operands, Frontend frontend, IReadOnlyDictionary<string, string> options, CliContext context, out Source source) {
    source = new(null, [], []);
    if (frontend.ReadsProjects && Array.Exists(operands, IsProject)) {
      if (ProjectMisuse(operands, options) is { } mistake)
        return Refuse(context, mistake);

      var (project, files, projectFiles, unread) = ReadProject(operands[0], context);
      source = new(project, files, projectFiles);
      return unread;
    }

    if (Inputs(operands, frontend, options, context) is not { } inputs)
      return (int)ExitCode.EnvironmentError;

    if (inputs.Count > 1 && frontend.ImportSet is null && !frontend.ReadsProjects)
      return Refuse(context, $"the source language '{frontend.Name}' takes one file; '{inputs[1].Name}' is given beside '{inputs[0].Name}'");

    source = new(null, inputs, []);
    return (int)ExitCode.Success;
  }

  /// <summary>Imports a source.</summary>
  /// <param name="source">The source.</param>
  /// <param name="frontend">Its language.</param>
  /// <param name="options">The options of the command line.</param>
  /// <param name="context">The context to report to.</param>
  /// <param name="needed">The files the module was made of.</param>
  private static (IrModule? Module, int ExitCode, IReadOnlyList<ManifestMessage> Caveats) Imported(Source source, Frontend frontend, IReadOnlyDictionary<string, string> options, CliContext context, out IReadOnlyList<SourceInput> needed) {
    var read = frontend.Decode ?? ReadText;
    var file = source.Inputs[0].Name;
    needed = source.Inputs;
    return frontend.ReadsProjects ? ImportCSharp(source.Inputs, source.Project, options, context, out needed)
      : frontend.ImportSet is not null ? frontend.ImportSet([.. source.Inputs.Select(input => (input.Name, read(input.Bytes)))], options, context)
      : frontend.ImportBytes is not null ? frontend.ImportBytes(file, source.Inputs[0].Bytes, options, context)
      : frontend.Import!(file, read(source.Inputs[0].Bytes), options, context);
  }

  /// <summary>Runs the shared passes on an imported module.</summary>
  /// <param name="file">What a note is about.</param>
  /// <param name="module">The module.</param>
  /// <param name="options">The options of the command line.</param>
  /// <param name="context">The context to report to.</param>
  /// <param name="backend">The target, or <see langword="null"/> for none.</param>
  /// <param name="caveats">The caveats of the import, and after it those of the target too.</param>
  /// <param name="exitCode">The exit code when there is no result.</param>
  /// <returns>The module with what the rules did, or <see langword="null"/> after the diagnostic that says why there is none.</returns>
  private static (IrModule Module, IReadOnlyList<RuleApplication> Applications, IReadOnlyList<RewriteRemark> Remarks)? Rewritten(string file, IrModule module, IReadOnlyDictionary<string, string> options, CliContext context, Backend? backend, ref IReadOnlyList<ManifestMessage> caveats, out int exitCode) {
    exitCode = (int)ExitCode.Success;
    if (UnusedBinding(module, options) is { } unused) {
      exitCode = Refuse(context, unused);
      return null;
    }

    // A target without threads writes a monitor as its body, and a volatile field as a plain one (#2362); the neutral IR keeps both.
    if (backend is { KeepsMonitors: false } && IrThreads.Monitors(module) + IrThreads.VolatileMarks(module) > 0) {
      context.Note($"{file}: note {SingleThreaded}: {SingleThreadedDescription}");
      caveats = [.. caveats, new ManifestMessage(SingleThreaded, SingleThreadedDescription)];
      module = IrThreads.Unlocked(module);
    }

    if (Checked(() => Optimized(file, module, options, context, backend), context, out var optimized))
      return optimized;

    exitCode = InternalError;
    return null;
  }

  /// <summary>
  /// Runs a stage of the optimizer; a rule or pass that left a function the verifier rejects is the
  /// internal error <c>PLY0353</c> (#157), reported, and nothing is written.
  /// </summary>
  /// <returns><see langword="false"/> when the stage failed the verifier.</returns>
  internal static bool Checked<T>(Func<T> stage, CliContext context, out T result) {
    try {
      result = stage();
      return true;
    } catch (PassVerificationException failure) {
      context.Report(failure.Diagnostic);
      result = default!;
      return false;
    }
  }

  private static string ReadText(byte[] bytes) {
    using var text = new StreamReader(new MemoryStream(bytes), Encoding.UTF8, true);
    return text.ReadToEnd();
  }

  /// <summary>The level of <c>--opt</c>, or <see langword="null"/> for a value that names none.</summary>
  private static OptimizationLevel? LevelOf(IReadOnlyDictionary<string, string> options) => options.GetValueOrDefault(Opt, "default") switch {
    "none" => OptimizationLevel.None,
    "default" => OptimizationLevel.Default,
    _ => null
  };

  /// <summary>The level <c>--compat</c> names, or <see langword="null"/> for a value that names no level; the default contract without it.</summary>
  private static CompatibilityContract? LevelOfCompat(IReadOnlyDictionary<string, string> options) => CompatibilityContract.Named(options.GetValueOrDefault(Compat, CompatibilityContract.Default.Name));

  /// <summary>The default contract of every source language (ADR 0014): what a translation keeps when <c>--compat</c> is not given.</summary>
  internal static IReadOnlyDictionary<string, CompatibilityContract> SourceContracts { get; } = _frontends.ToDictionary(frontend => frontend.Name, frontend => frontend.Contract, StringComparer.Ordinal);

  /// <summary>
  /// The contract of a translation whose options are valid: the level of <c>--compat</c>, else the default of
  /// the source language, with the floating-point profile of <c>--float</c>.
  /// </summary>
  private static CompatibilityContract ContractOf(IReadOnlyDictionary<string, string> options)
    => (options.ContainsKey(Compat) ? LevelOfCompat(options)! : SourceContracts[options[From]]) with { Float = FloatModeOf(options) };

  /// <summary>The levels <c>--compat</c> takes: those that are not reserved.</summary>
  private static string AvailableLevels() => string.Join(" and ", CompatibilityContract.Names.Where(name => !CompatibilityContract.Named(name)!.IsReserved));

  /// <summary>
  /// The optimization numbers of the pipeline (#157): those of <see cref="PassRegistry.Core"/> - the
  /// required specialisation, the rules and the passes over the legalized module - and the target passes
  /// of every backend, which share one namespace.
  /// </summary>
  internal static PassRegistry Registry { get; } = PassRegistry.Core.With([
    .. CSharpTargetPasses.Pipeline.Entries, .. JavaScriptTargetPasses.Pipeline.Entries, .. PythonTargetPasses.Pipeline.Entries,
    .. RustTargetPasses.Pipeline.Entries, .. KotlinTargetPasses.Pipeline.Entries, .. GoTargetPasses.Pipeline.Entries,
    .. VisualBasicTargetPasses.Pipeline.Entries, .. PowerBasicTargetPasses.Pipeline.Entries, PowerBasicTargetPasses.RegionRelease, IntegralFloatNarrowing.Entry
  ]);

  /// <summary>What is wrong with the pipeline options: an unknown level, or an optimization number the pipeline does not have; the foundation refuses an empty item.</summary>
  private static string? PipelineMisuse(IReadOnlyDictionary<string, string> options) {
    if (LevelOf(options) is null)
      return $"unknown optimization level '{options[Opt]}'; the levels are none and default";

    switch (LevelOfCompat(options)) {
      case null:
        return $"unknown compatibility level '{options[Compat]}'; the levels are {AvailableLevels()}, and {string.Join(" and ", CompatibilityContract.Names.Where(name => CompatibilityContract.Named(name)!.IsReserved))} is reserved";
      case { IsReserved: true } reserved:
        return $"the compatibility level '{reserved.Name}' is reserved; the levels are {AvailableLevels()}";
    }

    if (!options.TryGetValue(DisableOpt, out var list))
      return null;

    var unknown = list.Split(',').FirstOrDefault(id => Registry.Find(id) is null);
    return unknown switch {
      null => null,
      _ when !IrRule.IsId(unknown) => $"'{unknown}' is not an optimization number of the form O####",
      _ => $"unknown optimization '{unknown}'; the pipeline has {string.Join(", ", Registry.Ids)}"
    };
  }

  /// <summary>Which target passes run by the options of a command line: those of the level that <c>--disable-opt</c> does not name.</summary>
  private static TargetPassOptions PassesOf(IReadOnlyDictionary<string, string> options) => new() {
    Level = LevelOf(options) ?? OptimizationLevel.Default,
    Disabled = options.TryGetValue(DisableOpt, out var list) ? list.Split(',').ToHashSet() : []
  };

  /// <summary>
  /// The targets a table of constants is cheaper for than a switch (O0630): their compilers keep the jumps.
  /// Those of C++ and Rust make the table themselves, in Go both take the same time, and no other target
  /// was measured.
  /// </summary>
  private static readonly HashSet<string> _valueTables = ["csharp", "javascript", "python"];

  /// <summary>
  /// The targets whose lists are made with the room a loop fills (O0648). C++ and Go make the room themselves, in front of
  /// the loop and from their own trees; the lists of the others take none, or have not been looked at.
  /// </summary>
  private static readonly HashSet<string> _listCapacities = ["csharp", "msil", "rust", "visualbasic"];

  /// <summary>
  /// Runs the pass pipeline on an imported module with the options of the command line; with
  /// <c>--explain-opt</c> every rule application is written to the error stream as a note.
  /// </summary>
  private static (IrModule Module, IReadOnlyList<RuleApplication> Applications, IReadOnlyList<RewriteRemark> Remarks) Optimized(string file, IrModule module, IReadOnlyDictionary<string, string> options, CliContext context, Backend? backend) {
    var disabled = options.TryGetValue(DisableOpt, out var list) ? list.Split(',').ToHashSet() : [];
    // The specialization of the arbitrary-precision integer is required: it runs at every level, --opt none too.
    // Before the rules, which take a read of a global for one that does nothing.
    if (backend is { MakesInstancesOnFirstUse: false })
      module = IrInstances.ByFunctions(module);

    var specialized = Registry.Runs(PyIntSpecialization.Id, LevelOf(options)!.Value, disabled) ? PyIntSpecialization.Run(module) : new OptimizationResult(module, []);
    // So is the de-dynamicization (ADR 0300), for a module whose variants a semantics table types.
    if (specialized.Module.DynamicSemantics is { } language && _semantics.TryGetValue(language, out var table))
      specialized = specialized with { Module = DeDynamicize.Run(specialized.Module, table, new DeDynamicizeOptions { Unions = backend?.WritesUnions ?? false }) };
    var result = Optimizer.Run(specialized.Module, new OptimizerOptions {
      Level = LevelOf(options)!.Value,
      Disabled = disabled,
      // Without a backend the rules see the neutral target, which no target's capabilities narrow.
      Target = backend is null ? RuleTarget.Neutral : backend.Target with { Native = CapabilityQuery(backend, options).Native, ValueTables = _valueTables.Contains(backend.Name), ListCapacities = _listCapacities.Contains(backend.Name) },
      Contract = ContractOf(options),
      Prover = new Polypiler.Core.Verification.Proofs.SmtRecognitionProver(),
      // A function a rule changed is checked again (#157); a module the frontend left invalid is the backend's to refuse, not a rule's fault.
      Verify = IrVerifier.Verify(specialized.Module).Count == 0,
      // The alternatives go on to the backend, whose legalization selects a part of each (ADR 0400).
      KeepAlternatives = true
    });
    IReadOnlyList<RuleApplication> applications = [.. specialized.Applications, .. result.Applications];
    ReportRuleFailures(result, context);
    ReportStops(result, context);
    if (options.ContainsKey(ExplainOpt)) {
      foreach (var application in specialized.Applications)
        context.Note($"{file}: opt {application}");

      foreach (var line in RemarkReport.Lines(result))
        context.Note($"{file}: opt {line}");
    }

    return (result.Module, applications, result.Remarks);
  }

  /// <summary>
  /// Reports every rule whose check failed as the warning <c>PLY0401</c> (#1998): the rule was refused there and
  /// the translation went on, but the failure is an internal error the user sees.
  /// </summary>
  internal static void ReportRuleFailures(OptimizationResult result, CliContext context) {
    foreach (var failure in result.Remarks.OfType<RefusedRemark>().Where(remark => remark.Reason == RefusalReason.Error))
      context.Report(Diagnostic.Create(OptimizerDiagnostics.RuleFailed, null, failure.Rule, failure.Site, failure.Detail));
  }

  /// <summary>
  /// Reports every stage that ended before its fixed point as the warning <c>PLY0352</c> (#157): the
  /// output is valid and written, but the optimizer was cut short by its cap or a function's budget.
  /// </summary>
  internal static void ReportStops(OptimizationResult result, CliContext context) {
    foreach (var stop in result.Stops)
      context.Report(Diagnostic.Create(OptimizationStop.Descriptor, null, stop));
  }

  /// <summary>The semantics tables of the dynamic languages, by the language a module names (<see cref="IrModule.DynamicSemantics"/>) and by the source language of the command.</summary>
  private static readonly Dictionary<string, Polypiler.Core.Analysis.Dynamic.IDynamicSemantics> _semantics = new(StringComparer.Ordinal) {
    [VisualBasicFrontend.Semantics.Language] = VisualBasicFrontend.Semantics,
    [PythonFrontend.Semantics.Language] = PythonFrontend.Semantics,
    // VBScript is lowered by the classic lowering (#1592): its helpers and its reasons are the same.
    ["vbscript"] = VisualBasicFrontend.Semantics,
    [JavaScriptFrontend.Semantics.Language] = JavaScriptFrontend.Semantics,
    [PerlFrontend.Semantics.Language] = PerlFrontend.Semantics
  };

  /// <summary>
  /// Writes the static-typing report of a translation (ADR 0300 decision 7) to a file, or to standard
  /// output for <c>-</c>; a path that cannot be written is <c>PLY0005</c>, and nothing is written then.
  /// </summary>
  private static bool WriteTypeReport(string path, IrModule module, string language, CliContext context)
    => WriteReport(path, TypeReport.Json(module, _semantics.GetValueOrDefault(module.DynamicSemantics ?? language)), context);

  /// <summary>Writes a JSON report to a file, or to standard output for <c>-</c>; a path that cannot be written is <c>PLY0005</c>, and nothing is written then.</summary>
  private static bool WriteReport(string path, string json, CliContext context) {
    if (path == "-") {
      context.Output.Write(json);
      return true;
    }

    try {
      File.WriteAllText(context.Resolve(path), json, new UTF8Encoding(false));
      return true;
    } catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) {
      return CliPaths.NotCreatable(path, exception.Message, context);
    }
  }

  /// <summary>Checks a module and writes it in the target language into the output directory.</summary>
  /// <param name="module">The module to emit.</param>
  /// <param name="options">
  /// The options of a command line that <see cref="Execute"/> accepts, by their names: <c>--to</c> with
  /// the target language, <c>--output</c> with the directory to write into, which is created when it
  /// does not exist, and the options of that target language.
  /// </param>
  /// <param name="output">Receives the names of the files written.</param>
  /// <param name="error">Receives the diagnostics, as text.</param>
  /// <returns>The process exit code.</returns>
  public static int Emit(IrModule module, IReadOnlyDictionary<string, string> options, TextWriter output, TextWriter error)
    => Emit(module, options, Context(output, error), _backends.First(candidate => candidate.Name == options[To]));

  /// <summary>Checks a module and writes it as C# by a capability table of the caller's.</summary>
  /// <param name="module">The module to emit.</param>
  /// <param name="options">The options as <see cref="Emit(IrModule, IReadOnlyDictionary{string, string}, TextWriter, TextWriter)"/> takes them; <c>--to</c> is not read.</param>
  /// <param name="output">Receives the names of the files written.</param>
  /// <param name="error">Receives the diagnostics, as text.</param>
  /// <param name="capabilities">What each profile has, and what replaces what it lacks.</param>
  /// <returns>The process exit code.</returns>
  public static int Emit(IrModule module, IReadOnlyDictionary<string, string> options, TextWriter output, TextWriter error, CSharpCapabilities capabilities)
    => Emit(module, options, Context(output, error), CSharp(capabilities, Implementations));

  /// <summary>The context of an emission outside a command line: diagnostics as text, paths relative to the current directory.</summary>
  private static CliContext Context(TextWriter output, TextWriter error)
    => new(output, error, "", DiagnosticsFormat.Text, false, Directory.GetCurrentDirectory());

  /// <summary>
  /// Lowers, checks and writes a module; with <c>--explain-opt</c> and the record of a translation,
  /// every change of a target pass is written to the error stream as a note, as the rules are.
  /// </summary>
  private static int Emit(IrModule module, IReadOnlyDictionary<string, string> options, CliContext context, Backend backend, Record? record = null)
    => Legalized(module, options, context, backend, record, out var exitCode) is { } legalized ? Written(legalized, options, context, backend) : exitCode;

  /// <summary>A module a backend has checked and can write.</summary>
  /// <param name="Module">The module.</param>
  /// <param name="Record">What the manifest records, with the changes of the passes.</param>
  /// <param name="Rungs">How each function came to be, read before the passes.</param>
  private sealed record LegalModule(IrModule Module, Record? Record, IReadOnlyDictionary<string, FallbackRung> Rungs);

  /// <summary>Lowers a module for a target and has the backend check it; nothing is written.</summary>
  /// <returns>The module, or <see langword="null"/> after the diagnostics that say why it cannot be written.</returns>
  private static LegalModule? Legalized(IrModule module, IReadOnlyDictionary<string, string> options, CliContext context, Backend backend, Record? record, out int exitCode) {
    exitCode = UnsupportedConstruct;
    // A write the frontend made as written although outside code may pass a frozen Array into it (#3753) is a warning on every backend
    // that does not give the frozen Arrays the module lets out a read-only type: the warning names the gap.
    var honoured = backend.HonoursFrozenBoundary(module, options);
    foreach (var warning in IrFrozenBoundary.Warnings(module, honoured))
      context.Report(warning);

    // An optional of several missing values (#2029) is written natively or as a struct where the target
    // writes it, and as a variant, which holds the missing values as tags of their own, everywhere else.
    // A field of such a type is not lowered yet, so every backend refuses it.
    // A struct holds no BigInt yet (#2850), so only a backend that needs none writes a BigInt both absent values reach.
    var refusals = !backend.WritesMissingSets ? IrMissingSets.VariantRefusals(module, backend.Name)
      : backend.HoldsMissingSets ? IrMissingSets.FieldRefusals(module, backend.Name)
      : [.. IrMissingSets.FieldRefusals(module, backend.Name), .. IrMissingSets.StructRefusals(module, backend.Name)];
    // An array global a statement replaces (#3938) is refused by name by every backend that does not write it yet.
    if (refusals.Count == 0 && !backend.ReplacesArrayGlobals)
      refusals = IrReplacedGlobals.Refusals(module, backend.Name);
    if (refusals.Count > 0) {
      foreach (var refusal in refusals)
        context.Report(refusal);

      return null;
    }

    // Standard streams of a byte per character (#3977) are written where the target writes them, and refused everywhere else.
    var streams = IrStandardStreams.Refusals(module, backend.Name, backend.StandardStreams);
    if (streams.Count > 0) {
      context.Report(streams[0]);
      return null;
    }

    if (!backend.WritesMissingSets)
      module = IrMissingSets.ToVariants(module);

    // A backend that types no boundary read-only has reported what the marks were for; the passes need not keep them.
    if (!honoured)
      module = module with { FrozenBoundary = IrFrozenBoundary.None };

    // A reference local - perl's foreach aliasing among them - is written as its place on every target
    // (ADR 0013 decision 4); only a parameter passed by reference needs a form of the target's own.
    if (IrReferences.Of(module).Count > 0 && IrVerifier.Verify(module).Count == 0)
      module = Core.Legalize.ReferenceLegalization.PlaceForm(module);

    // A module that came here without the rules, as an emission outside a command line does.
    if (!backend.MakesInstancesOnFirstUse)
      module = IrInstances.ByFunctions(module);

    try {
      module = backend.Lower(module, options);
    } catch (InvalidDataException exception) {
      context.Report(Diagnostic.Create(PrecomputedImplementations.DamagedDescriptor, null, exception.Message));
      exitCode = InternalError;
      return null;
    }

    // The rungs are read before the passes inline the bound implementations away (#2241).
    var rungs = FallbackRungs.Of(module, record?.Recovered ?? false);

    // A statement inside an expression that the target has no form for stays a block value (#1994).
    var unwritten = IrBlockValues.Refusals(module, backend.Name, backend.BlockValueForms);
    if (unwritten.Count > 0) {
      foreach (var refusal in unwritten)
        context.Report(refusal);

      return null;
    }

    // The helpers legalization bound into the module are optimised with the code that calls them; the
    // backend checks the module it is going to write, a function value the passes bound to its one
    // callee no longer in it. A module the verifier rejects gets no pass: the backend says why it
    // cannot be written, as it would of the passes' result.
    var disabled = options.TryGetValue(DisableOpt, out var names) ? names.Split(',').ToHashSet() : [];
    var verified = IrVerifier.Verify(module).Count == 0;
    if (!Checked(() => verified ? IrPassPipeline.Default.Run(module, new OptimizerOptions {
      Level = LevelOf(options) ?? OptimizationLevel.Default,
      Roots = context.Layout?.Tests.ToHashSet(StringComparer.Ordinal) ?? [],
      Disabled = disabled,
      Verify = true
    }) : new OptimizationResult(module, []), context, out var passes)) {
      exitCode = InternalError;
      return null;
    }

    module = passes.Module;
    ReportStops(passes, context);
    var problems = backend.Check(module, options);
    if (problems.Count > 0) {
      foreach (var problem in problems)
        context.Report(problem);

      exitCode = problems.Any(problem => problem.Code == IrVerifier.Code) ? InternalError : UnsupportedConstruct;
      return null;
    }

    if (record is not null) {
      if (options.ContainsKey(ExplainOpt)) {
        foreach (var line in RemarkReport.Lines(passes).Concat(passes.Information))
          context.Note($"{record.File}: opt {line}");
      }

      record = record with { Applications = [.. record.Applications, .. passes.Applications] };
    }

    exitCode = (int)ExitCode.Success;
    return new(module, record, rungs);
  }

  /// <summary>Writes a legal module into the output directory.</summary>
  private static int Written(LegalModule legalized, IReadOnlyDictionary<string, string> options, CliContext context, Backend backend) {
    var (module, record, rungs) = legalized;
    // The files are written below the directory as resolved, and named on standard output as typed.
    var directory = options[Output];
    try {
      var full = context.Resolve(directory);
      Directory.CreateDirectory(full);
      if (options.ContainsKey(DumpIr))
        WriteIr(module, record?.File ?? module.Name, full, directory, context);

      var emission = backend.Emit(module, options, PassesOf(options), context.Layout);
      if (record is not null && options.ContainsKey(ExplainOpt))
        foreach (var application in emission.Applications)
          context.Note($"{record.File}: opt {application}");

      var outputs = new List<ManifestOutput>();
      var helpers = new List<EmittedHelper>();
      foreach (var generated in emission.Files) {
        helpers.AddRange(generated.Helpers);
        var bytes = generated.GetBytes();
        // A crate's sources lie in a folder of the output (src/lib.rs).
        Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(full, generated.Path))!);
        var destination = Path.Combine(full, generated.Path);
        if (backend.LinksNativeExecutable)
          LinkedElf.Publish(destination, bytes);
        else
          File.WriteAllBytes(destination, bytes);
        outputs.Add(new(ManifestWriter.PortablePath(generated.Path), ManifestWriter.Sha256(bytes),
          backend.LinksNativeExecutable ? ManifestOutputRole.Build : ManifestOutputRole.Source));
        context.Output.WriteLine(Path.Combine(directory, generated.Path));
      }

      if (record is not null)
        ManifestWriter.Write(TranslationManifest(module, options, context, backend, record, full, outputs, helpers, rungs), full);
    } catch (LinkedElfFailure failure) {
      context.Report(failure.Problem);
      return (int)failure.Problem.ExitCode!.Value;
    } catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException) {
      CliPaths.NotCreatable(directory, exception.Message, context);
      return (int)ExitCode.EnvironmentError;
    }

    return (int)ExitCode.Success;
  }

  /// <summary>C# files with what their project and the command line say about their compilation.</summary>
  private static (IReadOnlyList<CSharpSource> Sources, CSharpImportOptions Options) CSharpSources(IReadOnlyList<SourceInput> files, CSharpProject? project, IReadOnlyDictionary<string, string> options) {
    var symbols = project?.Sources.ToDictionary(source => source.Path, source => source.Symbols, StringComparer.Ordinal);
    return ([.. files.Select(file => new CSharpSource(file.Name, ReadText(file.Bytes)) { Symbols = symbols?[file.Path] ?? [] })], (project?.Options ?? new()) with {
      ImplicitUsings = options.ContainsKey(ImplicitUsingsOption),
      Instantiations = options.TryGetValue(Instantiate, out var list) ? Instantiations(list)! : [],
      Entries = options.TryGetValue(EntryOption, out var entries) ? Names(entries) : []
    });
  }

  /// <summary>Imports C# files, as their project has them compiled where there is one.</summary>
  /// <param name="files">The files, sorted by name.</param>
  /// <param name="project">The project they are of, or <see langword="null"/>.</param>
  /// <param name="options">The options of the command line.</param>
  /// <param name="context">The context to report to.</param>
  /// <param name="needed">The files the module was made of: all, or with <c>--entry</c> those it needs.</param>
  private static (IrModule? Module, int ExitCode, IReadOnlyList<ManifestMessage> Caveats) ImportCSharp(IReadOnlyList<SourceInput> files, CSharpProject? project, IReadOnlyDictionary<string, string> options, CliContext context, out IReadOnlyList<SourceInput> needed) {
    Polypiler.Core.Frontends.CSharp.ImportResult imported;
    needed = files;
    try {
      var (sources, settings) = CSharpSources(files, project, options);
      imported = CSharpFrontend.Import(sources, settings);
      needed = [.. files.Where(file => imported.Files.Contains(file.Name))];
    } catch (ArgumentException unknown) {
      // An instantiation that names no generic method of the class, or a type that is none, is a mistake of the command line.
      return (null, Refuse(context, unknown.Message), []);
    }

    foreach (var diagnostic in imported.Diagnostics)
      context.Report(diagnostic);

    // What the imported code does differently from the source is a note, as it is for JavaScript.
    if (imported.Module?.Caveats.Contains(CSharpFrontend.InvariantCulture) == true)
      context.Note($"{(files.Count == 1 ? files[0].Name : imported.Module.Name)}: note {CSharpFrontend.InvariantCulture}: {CSharpFrontend.InvariantCultureDescription}");

    var failure = imported.Diagnostics.Any(diagnostic => diagnostic.Code is CSharpFrontend.CompilerError or CSharpFrontend.ConstantOverflow)
      ? InvalidSource
      : UnsupportedConstruct;
    IReadOnlyList<ManifestMessage> caveats = imported.Module?.Caveats.Contains(CSharpFrontend.InvariantCulture) == true
      ? [new ManifestMessage(CSharpFrontend.InvariantCulture, CSharpFrontend.InvariantCultureDescription)]
      : [];
    return (imported.Module, failure, caveats);
  }

  /// <summary>
  /// Imports JavaScript, all of the file or the functions <c>--export</c> names. What the imported
  /// code is known to do differently from the original is written as a note; it is no error.
  /// </summary>
  private static (IrModule? Module, int ExitCode, IReadOnlyList<ManifestMessage> Caveats) ImportJavaScript(string file, string source, IReadOnlyDictionary<string, string> options, CliContext context) {
    var imported = JavaScriptFrontend.Import(file, source, options.TryGetValue(Export, out var names) ? Names(names) : null, Required, options.ContainsKey(JsDocContracts));
    foreach (var diagnostic in imported.Diagnostics)
      context.Report(diagnostic);

    // Why every parameter, local and result has its type: the answer to "why is this a double?".
    if (options.ContainsKey(ExplainTypes))
      foreach (var explanation in imported.Explanations)
        context.Output.WriteLine($"{file}: type {explanation}");

    foreach (var caveat in imported.Caveats)
      context.Note($"{file}: note {caveat.Id}: {caveat.Description}");

    var failure = imported.Diagnostics.Any(diagnostic => diagnostic.Code == JavaScriptFrontend.SyntaxError)
      ? InvalidSource
      : UnsupportedConstruct;
    return (imported.Module, failure, [.. imported.Caveats.Select(caveat => new ManifestMessage(caveat.Id, caveat.Description))]);
  }

  private static (IrModule? Module, int ExitCode, IReadOnlyList<ManifestMessage> Caveats) ImportPerl(string file, string source, IReadOnlyDictionary<string, string> options, CliContext context) {
    var contractLines = new StringBuilder();
    if (options.TryGetValue(PerlContractOption, out var rawContracts)) {
      foreach (var item in rawContracts.Split('\n', StringSplitOptions.RemoveEmptyEntries)) {
        var resolved = context.Resolve(item);
        if (File.Exists(resolved)) {
          contractLines.AppendLine(File.ReadAllText(resolved));
        } else if (item.Contains(':')) {
          contractLines.AppendLine(item);
        } else {
          if (!CliPaths.RequireInput(item, context))
            return (null, (int)ExitCode.EnvironmentError, []);
        }
      }
    }

    var imported = PerlFrontend.Import(file, source, new PerlImportOptions { Contracts = contractLines.ToString() });
    foreach (var diagnostic in imported.Diagnostics)
      context.Report(diagnostic);

    if (imported.TestFunctions.Count > 0)
      context.Layout = new CrateLayout(null, new Dictionary<string, string>(), imported.TestFunctions);

    var failure = imported.Diagnostics.Any(diagnostic => diagnostic.Code == PerlFrontend.CompileFailedCode) ? InvalidSource : UnsupportedConstruct;
    return (imported.Module, failure, []);
  }

  /// <summary>
  /// Imports Go, parsed and type-checked by the frontend's own scanner, parser and type checker,
  /// without any Go installed. What the imported code is known to do differently is a note and a caveat of the manifest.
  /// </summary>
  private static (IrModule? Module, int ExitCode, IReadOnlyList<ManifestMessage> Caveats) ImportGo(string file, string source, IReadOnlyDictionary<string, string> options, CliContext context) {
    var imported = GoFrontend.Import(file, source);
    foreach (var diagnostic in imported.Diagnostics)
      context.Report(diagnostic);

    foreach (var caveat in imported.Caveats)
      context.Note($"{file}: note {caveat.Id}: {caveat.Description}");

    var failure = imported.Diagnostics.Any(diagnostic => diagnostic.Code == GoFrontend.CheckError) ? InvalidSource : UnsupportedConstruct;
    return (imported.Module, failure, [.. imported.Caveats.Select(caveat => new ManifestMessage(caveat.Id, caveat.Description))]);
  }

  /// <summary>
  /// Imports Python, tokenized, parsed and checked by the frontend itself as CPython does it, for the
  /// version <c>--python-version</c> names, without any Python installed. What the imported code is
  /// known to do differently from the original is written as a note, as it is for JavaScript.
  /// </summary>
  private static (IrModule? Module, int ExitCode, IReadOnlyList<ManifestMessage> Caveats) ImportPython(string file, string source, IReadOnlyDictionary<string, string> options, CliContext context) {
    var disabled = options.TryGetValue(DisableOpt, out var list) ? list.Split(',').ToHashSet() : [];
    var imported = PythonFrontend.Import(file, source, new PythonImportOptions {
      Version = PythonVersionOf(options) ?? PythonFrontend.LatestVersion,
      // The protocols are resolved while the frontend lowers (O0063); it is required, so only --disable-opt switches it off.
      ResolveProtocols = Registry.Runs(PyProtocolResolution.Id, LevelOf(options)!.Value, disabled)
    });
    foreach (var diagnostic in imported.Diagnostics)
      context.Report(diagnostic);

    foreach (var caveat in imported.Caveats)
      context.Note($"{file}: note {caveat.Id}: {caveat.Description}");

    var failure = imported.Diagnostics.Any(diagnostic => diagnostic.Code == PythonFrontend.SyntaxError) ? InvalidSource : UnsupportedConstruct;
    return (imported.Module, failure, [.. imported.Caveats.Select(caveat => new ManifestMessage(caveat.Id, caveat.Description))]);
  }

  private static (IrModule? Module, int ExitCode, IReadOnlyList<ManifestMessage> Caveats) ImportBatch(
    string file, string source, IReadOnlyDictionary<string, string> options, CliContext context) {
    var dialect = options.GetValueOrDefault(BatchDialectOption) == "dos622" ? BatchDialect.Dos622 : BatchDialect.Cmd;
    var imported = BatchFrontend.Import(file, source, dialect);
    foreach (var diagnostic in imported.Diagnostics)
      context.Report(diagnostic);
    return (imported.Module, imported.Diagnostics.FirstOrDefault()?.ExitCode is { } code ? (int)code : InvalidSource, []);
  }

  /// <summary>The minor version <c>--python-version 3.N</c> names, or <see langword="null"/> where the option is missing or names no version of the frontend.</summary>
  private static int? PythonVersionOf(IReadOnlyDictionary<string, string> options)
    => options.TryGetValue(PythonVersionOption, out var text) && text.StartsWith("3.", StringComparison.Ordinal)
      && int.TryParse(text.AsSpan(2), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var minor)
      && minor is >= PythonFrontend.MinimumVersion and <= PythonFrontend.LatestVersion
      ? minor
      : null;

  /// <summary>
  /// Imports C, parsed as C17 by the frontend's own grammar without clang installed: a syntax error is an
  /// invalid source, and what parses is refused naming the lowering, which comes with the FE-C issues.
  /// </summary>
  private static (IrModule? Module, int ExitCode, IReadOnlyList<ManifestMessage> Caveats) ImportC(string file, string source, IReadOnlyDictionary<string, string> options, CliContext context) {
    var imported = CFrontend.Import(file, source);
    foreach (var diagnostic in imported.Diagnostics)
      context.Report(diagnostic);

    var failure = imported.Diagnostics.Any(diagnostic => diagnostic.Code == CFrontend.SyntaxError) ? InvalidSource : UnsupportedConstruct;
    return (imported.Module, failure, []);
  }

  /// <summary>The release <c>--java-release</c> names, the newest without it; <see langword="null"/> for one the grammar does not read.</summary>
  private static int? JavaReleaseOf(IReadOnlyDictionary<string, string> options)
    => !options.TryGetValue(JavaReleaseOption, out var text) ? JavaFrontend.DefaultRelease
      : JavaFrontend.Releases.FirstOrDefault(release => release.ToString(CultureInfo.InvariantCulture) == text) is var release and > 0 ? release : null;

  private static string? JavaReleaseMisuse(IReadOnlyDictionary<string, string> options)
    => JavaReleaseOf(options) is null ? $"unknown Java release '{options[JavaReleaseOption]}'; the releases are {string.Join(" and ", JavaFrontend.Releases)}" : null;

  /// <summary>
  /// Imports Java, parsed by the frontend's own grammar of the release <c>--java-release</c> names, without
  /// any JDK installed: a syntax error is an invalid source, and what parses is refused naming the lowering,
  /// which comes with the frontend's lowering issues.
  /// </summary>
  private static (IrModule? Module, int ExitCode, IReadOnlyList<ManifestMessage> Caveats) ImportJava(string file, string source, IReadOnlyDictionary<string, string> options, CliContext context) {
    var imported = JavaFrontend.Import(file, source, JavaReleaseOf(options)!.Value);
    foreach (var diagnostic in imported.Diagnostics)
      context.Report(diagnostic);

    var failure = imported.Diagnostics.Any(diagnostic => diagnostic.Code == JavaFrontend.SyntaxError) ? InvalidSource : UnsupportedConstruct;
    return (imported.Module, failure, []);
  }

  private static string? PythonVersionMisuse(IReadOnlyDictionary<string, string> options)
    => options.TryGetValue(PythonVersionOption, out var version) && PythonVersionOf(options) is null
      ? $"unknown Python version '{version}'; the versions are 3.{PythonFrontend.MinimumVersion} to 3.{PythonFrontend.LatestVersion}"
      : null;

  private static string? BatchDialectMisuse(IReadOnlyDictionary<string, string> options)
    => options.TryGetValue(BatchDialectOption, out var name) && name is not ("cmd" or "dos622")
      ? $"unknown Batch source dialect '{name}'; expected cmd or dos622" : null;

  private static (IrModule? Module, int ExitCode, IReadOnlyList<ManifestMessage> Caveats) ImportMsil(
    string file, byte[] bytes, IReadOnlyDictionary<string, string> options, CliContext context) {
    var imported = MsilFrontend.Import(file, bytes, options.TryGetValue(Export, out var names) ? new MsilImportOptions { Exports = Names(names) } : null);
    foreach (var diagnostic in imported.Diagnostics)
      context.Report(diagnostic);

    var failure = imported.Diagnostics.Any(diagnostic => diagnostic.ExitCode == ExitCode.InvalidSource) ? InvalidSource : UnsupportedConstruct;
    return (imported.Module, failure, []);
  }

  private static (IrModule? Module, int ExitCode, IReadOnlyList<ManifestMessage> Caveats) ImportJvm(
    string file, byte[] bytes, IReadOnlyDictionary<string, string> options, CliContext context) {
    var imported = JvmFrontend.Import(file, bytes, options.TryGetValue(Export, out var names) ? new JvmImportOptions { Exports = Names(names) } : null);
    foreach (var diagnostic in imported.Diagnostics)
      context.Report(diagnostic);

    var failure = imported.Diagnostics.Any(diagnostic => diagnostic.ExitCode == ExitCode.InvalidSource) ? InvalidSource : UnsupportedConstruct;
    return (imported.Module, failure, []);
  }

  /// <summary>Imports Kotlin, parsed by the frontend's own parser; a syntax error is an invalid source, anything else outside the subset an unsupported construct.</summary>
  private static (IrModule? Module, int ExitCode, IReadOnlyList<ManifestMessage> Caveats) ImportKotlin(
    IReadOnlyList<(string Path, string Text)> files, IReadOnlyDictionary<string, string> options, CliContext context) {
    var sources = files.Select(file => new KotlinSource(file.Path, file.Text)).ToList();
    foreach (var other in options.GetValueOrDefault(KotlinWithOption, "").Split('\n', StringSplitOptions.RemoveEmptyEntries)) {
      if (!CliPaths.RequireInput(other, context))
        return (null, (int)ExitCode.EnvironmentError, []);

      sources.Add(new(other, File.ReadAllText(context.Resolve(other))));
    }

    var imported = KotlinFrontend.Import(sources);
    foreach (var diagnostic in imported.Diagnostics)
      context.Report(diagnostic);

    // What the imported code does differently from the source is a note, as it is for C# and JavaScript.
    var identityOrder = imported.Module?.Caveats.Contains(KotlinFrontend.IdentityHashOrder) == true;
    if (identityOrder)
      context.Note($"{(files.Count == 1 ? files[0].Path : imported.Module!.Name)}: note {KotlinFrontend.IdentityHashOrder}: {KotlinFrontend.IdentityHashOrderDescription}");

    var failure = imported.Diagnostics.Any(diagnostic => diagnostic.Code == KotlinFrontend.SyntaxErrorCode) ? InvalidSource : UnsupportedConstruct;
    IReadOnlyList<ManifestMessage> caveats = identityOrder ? [new ManifestMessage(KotlinFrontend.IdentityHashOrder, KotlinFrontend.IdentityHashOrderDescription)] : [];
    return (imported.Module, failure, caveats);
  }

  // The parse gate of x86 assembler text (#1684): a file that parses is refused until #912 assembles it.
  private static (IrModule? Module, int ExitCode, IReadOnlyList<ManifestMessage> Caveats) ImportX86Asm(
    string file, string source, IReadOnlyDictionary<string, string> options, CliContext context) {
    var imported = X86AsmFrontend.Import(file, source);
    foreach (var diagnostic in imported.Diagnostics)
      context.Report(diagnostic);

    return (null, (int)imported.Diagnostics[0].ExitCode!.Value, []);
  }

  private static (IrModule? Module, int ExitCode, IReadOnlyList<ManifestMessage> Caveats) ImportCpp(
    string file, string source, IReadOnlyDictionary<string, string> options, CliContext context) {
    var imported = CppFrontend.Import(file, source);
    foreach (var diagnostic in imported.Diagnostics)
      context.Report(diagnostic);

    var failure = imported.Diagnostics.Any(diagnostic => diagnostic.ExitCode == ExitCode.InvalidSource) ? InvalidSource : UnsupportedConstruct;
    return (imported.Module, failure, []);
  }

  private static (IrModule? Module, int ExitCode, IReadOnlyList<ManifestMessage> Caveats) ImportVBScript(
    string file, string source, IReadOnlyDictionary<string, string> options, CliContext context) {
    var contractLines = new StringBuilder();
    if (options.TryGetValue(VBScriptContractOption, out var rawContracts)) {
      foreach (var item in rawContracts.Split('\n', StringSplitOptions.RemoveEmptyEntries)) {
        var resolved = context.Resolve(item);
        if (File.Exists(resolved)) {
          contractLines.AppendLine(File.ReadAllText(resolved));
        } else if (item.Contains(':')) {
          contractLines.AppendLine(item);
        } else {
          if (!CliPaths.RequireInput(item, context))
            return (null, (int)ExitCode.EnvironmentError, []);
        }
      }
    }

    var imported = VBScriptFrontend.Import(file, source, contractLines.Length > 0 ? new VBScriptImportOptions { Contracts = contractLines.ToString() } : null);
    foreach (var diagnostic in imported.Diagnostics)
      context.Report(diagnostic);

    var failure = imported.Diagnostics.Any(diagnostic => diagnostic.ExitCode == ExitCode.InvalidSource) ? InvalidSource : UnsupportedConstruct;
    return (imported.Module, failure, []);
  }

  /// <summary>Imports a PowerBASIC 3.5 program; a <c>$INCLUDE</c> names a file beside it, as PowerBASIC finds it in the current directory.</summary>
  private static (IrModule? Module, int ExitCode, IReadOnlyList<ManifestMessage> Caveats) ImportPowerBasic(
    string file, string source, IReadOnlyDictionary<string, string> options, CliContext context) {
    var directory = Path.GetDirectoryName(context.Resolve(file)) ?? ".";
    var dialect = options.GetValueOrDefault(PbDialectOption, PowerBasicFrontend.Dialects[0]);
    var imported = PowerBasicFrontend.Import(file, source, new PowerBasicImportOptions { Include = name => IncludeOf(directory, name), Dialect = dialect });
    foreach (var diagnostic in imported.Diagnostics)
      context.Report(diagnostic);

    var failure = imported.Diagnostics.Any(diagnostic => diagnostic.ExitCode == ExitCode.InvalidSource) ? InvalidSource : UnsupportedConstruct;
    return (imported.Module, failure, []);
  }

  private static string? PbDialectMisuse(IReadOnlyDictionary<string, string> options)
    => options.TryGetValue(PbDialectOption, out var dialect) && !PowerBasicFrontend.Dialects.Contains(dialect)
      ? $"unknown PowerBASIC dialect '{dialect}'; expected {string.Join(", ", PowerBasicFrontend.Dialects)}" : null;

  /// <summary>
  /// The text of a PowerBASIC file (#3976): a byte per character, as PowerBASIC's strings are bytes and DOS
  /// sources hold CP437 above 127; a file that starts with UTF-8's byte order mark is UTF-8.
  /// </summary>
  internal static string PowerBasicText(byte[] bytes)
    => bytes is [0xEF, 0xBB, 0xBF, ..] ? Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3) : Encoding.Latin1.GetString(bytes);

  /// <summary>The text of a file a <c>$INCLUDE</c> names, beside the program, in any letter case as DOS finds it; <see langword="null"/> when there is none.</summary>
  private static string? IncludeOf(string directory, string name) {
    var path = Path.Combine(directory, name.Replace('\\', Path.DirectorySeparatorChar));
    if (File.Exists(path))
      return PowerBasicText(File.ReadAllBytes(path));
    var folder = Path.GetDirectoryName(path)!;
    var match = Directory.Exists(folder) ? Directory.EnumerateFiles(folder).FirstOrDefault(candidate => string.Equals(Path.GetFileName(candidate), Path.GetFileName(path), StringComparison.OrdinalIgnoreCase)) : null;
    return match is null ? null : PowerBasicText(File.ReadAllBytes(match));
  }

  /// <summary>Imports a classic Visual Basic (VB6 / VBA) standard module, or a Visual Basic .NET source file, which a <c>.vb</c> file is.</summary>
  private static (IrModule? Module, int ExitCode, IReadOnlyList<ManifestMessage> Caveats) ImportVisualBasic(
    string file, string source, IReadOnlyDictionary<string, string> options, CliContext context) {
    VisualBasicLocale.TryParse(options.GetValueOrDefault(VbLocaleOption, VisualBasicLocale.Default.Name), out var locale);
    VisualBasicFrontend.TryParseDialect(options.GetValueOrDefault(VbDialectOption, VisualBasicFrontend.Dialects[^1]), out var dialect);
    var imported = IsVbNet(file)
      ? VbNetFrontend.Import(file, source, new VbNetImportOptions { LanguageVersion = options.GetValueOrDefault(VbLanguageVersionOption, "16.9"), RemoveIntegerChecks = options.ContainsKey(VbRemoveIntegerChecksOption) })
      : VisualBasicFrontend.Import(file, source, new VisualBasicImportOptions { Locale = locale!, Dialect = dialect });
    foreach (var diagnostic in imported.Diagnostics)
      context.Report(diagnostic);

    var failure = imported.Diagnostics.Any(diagnostic => diagnostic.ExitCode == ExitCode.InvalidSource) ? InvalidSource : UnsupportedConstruct;
    return (imported.Module, failure, []);
  }

  private static string? VbLocaleMisuse(IReadOnlyDictionary<string, string> options)
    => options.TryGetValue(VbLocaleOption, out var name) && !VisualBasicLocale.TryParse(name, out _)
      ? $"unknown Visual Basic locale '{name}'; expected {string.Join(", ", VisualBasicLocale.All.Select(locale => locale.Name))}"
      : options.TryGetValue(VbDialectOption, out var dialect) && !VisualBasicFrontend.TryParseDialect(dialect, out _)
      ? $"unknown classic Visual Basic dialect '{dialect}'; expected {string.Join(", ", VisualBasicFrontend.Dialects)}"
      : options.TryGetValue(VbLanguageVersionOption, out var version) && !VbNetFrontend.IsLanguageVersion(version)
      ? $"unknown Visual Basic language version '{version}'; expected 9 to 16.9" : null;

  /// <summary>Whether a source file is Visual Basic .NET: a <c>.vb</c> file; any other is a classic module.</summary>
  private static bool IsVbNet(string file) => file.EndsWith(".vb", StringComparison.OrdinalIgnoreCase);

  /// <summary>The text of a file a JavaScript module requires, or <see langword="null"/> when there is none.</summary>
  private static string? Required(string file) => File.Exists(file) ? File.ReadAllText(file) : null;

  private static string[] Names(string list) => list.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

  /// <summary>
  /// Imports Rust with the overflow mode of <c>--overflow-checks</c>, else with the one Cargo builds
  /// the source with: the <c>overflow-checks</c> of the profile <c>--cargo-profile</c> names
  /// (<c>dev</c> by default) in the <c>Cargo.toml</c> that applies, the profile's default without
  /// one. A profile the manifest does not define, or a manifest that is no TOML, is <c>PLY1503</c>.
  /// The mode and its origin are a note and a caveat of the manifest.
  /// </summary>
  private static (IrModule? Module, int ExitCode, IReadOnlyList<ManifestMessage> Caveats) ImportRust(string file, string source, IReadOnlyDictionary<string, string> options, CliContext context) {
    OverflowModeChoice choice;
    if (options.TryGetValue(OverflowChecksOption, out var value))
      choice = new(value == "panic" ? OverflowChecks.Panic : OverflowChecks.Wrap, OverflowChecksOption);
    else
      try {
        choice = CargoOverflowMode.ForSource(context.Resolve(file), options.GetValueOrDefault(CargoProfileOption, CargoOverflowMode.DefaultProfile));
      } catch (CargoProfileException unreadable) {
        context.Report(RustFrontend.UnreadableOverflowModeDescriptor.At(string.Format(CultureInfo.InvariantCulture, RustFrontend.UnreadableOverflowModeDescriptor.MessageFormat, unreadable.Message), file, 1, 1));
        return (null, (int)ExitCode.UsageError, []);
      }

    var description = choice.Mode == OverflowChecks.Panic
      ? $"overflow checks on, an overflowing operator panics ({choice.Origin})"
      : $"overflow checks off, an overflowing operator wraps ({choice.Origin})";
    context.Note($"{file}: note {RustOverflowCaveat}: {description}");
    // A file module is read from beside the file that declares it.
    var imported = RustFrontend.Import(file, source, new RustImportOptions(choice.Mode) {
      DebugAssertions = options.TryGetValue(DebugAssertionsOption, out var debug) ? debug == "on" : null,
      ReadFile = path => File.Exists(context.Resolve(path)) ? File.ReadAllText(context.Resolve(path)) : null
    });
    foreach (var diagnostic in imported.Diagnostics)
      context.Report(diagnostic);

    var failure = imported.Diagnostics.Any(diagnostic => diagnostic.ExitCode == ExitCode.InvalidSource) ? InvalidSource : UnsupportedConstruct;
    // The crate's modules and tests go to a backend that writes them: a crate whose root is src/lib.rs is named after its folder.
    var full = Path.GetFullPath(context.Resolve(file));
    var package = Path.GetFileName(full) == "lib.rs" && Path.GetFileName(Path.GetDirectoryName(full)) == "src" ? Path.GetFileName(Path.GetDirectoryName(Path.GetDirectoryName(full))) : null;
    context.Layout = new CrateLayout(package, imported.Modules, imported.Tests);
    return (imported.Module, failure, [new ManifestMessage(RustOverflowCaveat, description)]);
  }

  /// <summary>What is wrong with <c>--overflow-checks</c>: a value other than <c>panic</c> or <c>wrap</c>.</summary>
  private static string? OverflowChecksMisuse(IReadOnlyDictionary<string, string> options)
    => options.TryGetValue(OverflowChecksOption, out var mode) && mode is not ("panic" or "wrap")
      ? $"unknown overflow mode '{mode}'; the modes are panic and wrap"
      : options.TryGetValue(DebugAssertionsOption, out var debug) && debug is not ("on" or "off")
      ? $"unknown debug-assertions setting '{debug}'; the settings are on and off"
      : null;

  /// <summary>
  /// The instantiations of <c>--instantiate</c>, whose values the command line gives joined by commas:
  /// split again at the commas outside brackets; <see langword="null"/> when one is not of the form
  /// <c>Method[type,…]</c>.
  /// </summary>
  private static List<CSharpInstantiation>? Instantiations(string list) {
    var items = new List<string>();
    var (depth, start) = (0, 0);
    for (var index = 0; index <= list.Length; ++index) {
      if (index < list.Length && list[index] != ',') {
        depth += list[index] switch { '[' => 1, ']' => -1, _ => 0 };
        continue;
      }

      if (depth != 0 && index < list.Length)
        continue;

      items.Add(list[start..index]);
      start = index + 1;
    }

    var parsed = new List<CSharpInstantiation>();
    foreach (var item in items) {
      if (!CSharpInstantiation.TryParse(item, out var instantiation))
        return null;

      parsed.Add(instantiation!);
    }

    return parsed;
  }

  /// <summary>What is wrong with <c>--instantiate</c>: an item that is not of the form <c>Method[type,…]</c>.</summary>
  private static string? InstantiateMisuse(IReadOnlyDictionary<string, string> options)
    => options.TryGetValue(Instantiate, out var list) && Instantiations(list) is null
      ? $"the option '{Instantiate}' takes instantiations of the form Method[type,...], not '{list}'"
      : null;

  private static string? EntryMisuse(IReadOnlyDictionary<string, string> options)
    => options.TryGetValue(EntryOption, out var names) && Names(names).Length == 0 ? $"the option '{EntryOption}' names no type" : null;

  private static string? ExportMisuse(IReadOnlyDictionary<string, string> options)
    => options.TryGetValue(Export, out var names) && Names(names).Length == 0 ? $"the option '{Export}' names no function" : null;

  /// <summary>Every language identifier a frontend or a backend of <c>translate</c> has, sorted ordinally.</summary>
  internal static IReadOnlyList<string> Languages { get; } = [.. _frontends.Select(frontend => frontend.Name).Concat(_backends.Select(backend => backend.Name)).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];

  /// <summary>Lists every supported target backend and its dialect profiles in canonical order.</summary>
  public static IReadOnlyList<(string Backend, IReadOnlyList<string> Profiles)> SupportedTargets()
    => [.. _backends.Select(backend => (backend.Name, backend.Profiles))];

  /// <summary>The source languages <c>--from</c> takes.</summary>
  /// <returns>Their names, in the order they are registered.</returns>
  public static IReadOnlyList<string> SupportedSources() => [.. _frontends.Select(frontend => frontend.Name)];

  /// <summary>
  /// What <c>translate</c> legalizes for the backend and the options of a command line: the module after
  /// the optionals of several missing values became variants where the backend writes none, lowered by
  /// the backend. The tests of legalization on its own output ask it (#2162 step B).
  /// </summary>
  /// <param name="module">The optimized module.</param>
  /// <param name="options">The options, <c>--to</c> naming the backend.</param>
  /// <returns>The legalized module.</returns>
  internal static IrModule Legalize(IrModule module, IReadOnlyDictionary<string, string> options) {
    var backend = _backends.First(candidate => candidate.Name == options[To]);
    return backend.Lower(backend.WritesMissingSets ? module : IrMissingSets.ToVariants(module), options);
  }

  /// <summary>
  /// The capability query of the backend and the profile a command line names (ADR 0302): built once per
  /// translation from the backend's legalization and check, which the optimizer asks what is native.
  /// </summary>
  /// <param name="options">The options: <c>--to</c> names the backend, <c>--profile</c> its profile.</param>
  /// <returns>The query.</returns>
  public static BackendCapabilityQuery CapabilityQuery(IReadOnlyDictionary<string, string> options)
    => CapabilityQuery(_backends.First(candidate => candidate.Name == options[To]), options);

  /// <summary>The legalization and the check a capability query probes with, for the backend and the profile of a command line.</summary>
  /// <param name="options">The options, <c>--to</c> naming the backend.</param>
  /// <returns>The legalization, and whether the check accepts a legalized module.</returns>
  public static (Func<IrModule, IrModule> Lower, Func<IrModule, bool> Accepts) Probing(IReadOnlyDictionary<string, string> options)
    => Probing(_backends.First(candidate => candidate.Name == options[To]), options);

  private static (Func<IrModule, IrModule> Lower, Func<IrModule, bool> Accepts) Probing(Backend backend, IReadOnlyDictionary<string, string> options)
    => (probe => backend.Lower(probe, options), probe => backend.Check(probe, options).Count == 0);

  private static BackendCapabilityQuery CapabilityQuery(Backend backend, IReadOnlyDictionary<string, string> options) {
    var (lower, accepts) = Probing(backend, options);
    return BackendCapabilityQuery.For(lower, accepts);
  }

  internal static bool UsesExternalLinker(string target) => _backends.Any(backend => backend.Name == target && backend.LinksNativeExecutable);

  private static Backend Elf() => new("elf", "clang",
    options => options.GetValueOrDefault(Profile, LinkedElf.DefaultProfile), RuleTarget.Neutral,
    [new(Profile, Choice(LinkedElf.Profiles))],
    options => options.GetValueOrDefault(Profile) is { } profile && !LinkedElf.Profiles.Contains(profile) ? $"unknown ELF profile '{profile}'" : null,
    (module, _) => AlternativeSelection.Select(module),
    (module, _) => AlternativeSelection.Refusals(module, "ELF") is { Count: > 0 } alternatives ? alternatives : LinkedElf.Check(module),
    (module, options, _, _) => LinkedElf.Emit(module, options.GetValueOrDefault(Profile, LinkedElf.DefaultProfile)),
    LinkedElf.Profiles, LinksNativeExecutable: true);

  /// <summary>The JavaScript backend with a capability table; <c>--profile</c> names the language level.</summary>
  private static Backend JavaScript(JavaScriptCapabilities capabilities, Func<IrModule> implementations) => new(
    "javascript",
    NativeAccuracy.Node,
    options => JavaScriptProfileOf(options).Profile!.ToString(),
    new RuleTarget(capabilities.RemainderFromQuotient) { DivisibilityByProduct = capabilities.DivisibilityByProduct, RangeByOneComparison = capabilities.RangeByOneComparison, ExactDivisionBits = capabilities.ExactDivisionBits, WrapByComparisonBits = capabilities.WrapByComparisonBits, FloatThresholdBits = capabilities.FloatThresholdBits, TruthValues = capabilities.TruthValueBits > 0 ? new(capabilities.TruthValueBits, true, true) : null },
    [new(Profile, "<name>"), new(Module, Choice(JavaScriptProfile.ModuleNames)), new(Global, "<name>"), new(TypedArrays, null), new(JsHost, Choice(JavaScriptProfile.HostNames)), new(Float, FloatChoice), new(Bind, "<library=module-or-global>")],
    options => FloatMisuse(options) ?? JavaScriptProfileOf(options).Error ?? BindMisuse(options),
    (module, options) => JavaScriptEmitter.Legalize(module, implementations, JavaScriptProfileOf(options).Profile!, FloatModeOf(options), capabilities),
    (module, options) => JavaScriptEmitter.Check(module, JavaScriptProfileOf(options).Profile!, capabilities),
    (module, options, passes, _) => JavaScriptEmitter.Emit(module, JavaScriptProfileOf(options).Profile!, FloatModeOf(options), capabilities, passes),
    JavaScriptProfile.LevelNames) { WritesUnions = true, WritesMissingSets = true, HoldsMissingSets = true, ReplacesArrayGlobals = true, StandardStreams = ByteStreams };

  /// <summary>The JavaScript profile the options of a command line name, or what is wrong with them.</summary>
  private static (JavaScriptProfile? Profile, string? Error) JavaScriptProfileOf(IReadOnlyDictionary<string, string> options) {
    JavaScriptProfile.TryParse(
      options.GetValueOrDefault(Profile), options.GetValueOrDefault(Module), options.GetValueOrDefault(Global), options.ContainsKey(TypedArrays),
      out var profile, out var error);
    if (profile is null)
      return (null, error);

    profile = profile with { Bindings = BindingsOf(options) };
    if (options.GetValueOrDefault(JsHost) is not { } named)
      return (profile, null);

    return JavaScriptProfile.HostNamed(named) is { } host ? (profile with { Host = host }, null)
      : (null, $"unknown JavaScript host '{named}'; the hosts are {string.Join(", ", JavaScriptProfile.HostNames.Select(name => $"'{name}'"))}");
  }

  /// <summary>The C# backend with a capability table.</summary>
  private static Backend CSharp(CSharpCapabilities capabilities, Func<IrModule> implementations) => new("csharp",
    NativeAccuracy.DotNet,
    options => CSharpProfileOf(options).ToString(),
    new RuleTarget(capabilities.RemainderFromQuotient) { NarrowMathCalls = true },
    [new(Namespace, "<name>"), new(Profile, "<name>"), new(LangVersion, "<version>"), new(Float, FloatChoice)],
    options => FloatMisuse(options) ?? CSharpMisuse(options),
    (module, options) => CSharpEmitter.Legalize(module, implementations, CSharpProfileOf(options), FloatModeOf(options), capabilities, PassesOf(options)),
    (module, options) => CSharpEmitter.Check(module, CSharpProfileOf(options), capabilities),
    (module, options, passes, _) => CSharpEmitter.Emit(module, CSharpProfileOf(options), FloatModeOf(options), options.GetValueOrDefault(Namespace), capabilities, passes),
    [.. CSharpProfile.All.Select(profile => profile.Name)]) {
    WritesUnions = true, WritesMissingSets = true, KeepsMonitors = true, MakesInstancesOnFirstUse = true, ReplacesArrayGlobals = true, StandardStreams = ByteStreams,
    HonoursFrozenBoundary = (module, options) => CSharpEmitter.TypesFrozenBoundary(module, CSharpProfileOf(options), capabilities)
  };

  private static Backend Batch(Func<IrModule> implementations) => new("batch", "cmd", options => options.GetValueOrDefault(Profile, BatchEmitter.Profile), RuleTarget.Neutral,
    [new(Profile, "<cmd|dos622>")],
    options => options.GetValueOrDefault(Profile) is null or BatchEmitter.Profile or DosBatchEmitter.Profile ? null : $"unknown Batch profile '{options[Profile]}'",
    (module, options) => IsDosBatch(options) ? DosBatchEmitter.Legalize(module, implementations) : BatchEmitter.Legalize(module, implementations),
    // The passes over the legalized module may write an operation the DOS profile has no form of, which
    // a second legalization replaces; on a module without one it changes nothing.
    (module, options) => IsDosBatch(options) ? DosBatchEmitter.Check(DosBatchEmitter.Legalize(module, implementations)) : BatchEmitter.Check(module),
    (module, options, _, _) => new(IsDosBatch(options) ? DosBatchEmitter.Emit(DosBatchEmitter.Legalize(module, implementations)) : BatchEmitter.Emit(module), []),
    [BatchEmitter.Profile, DosBatchEmitter.Profile],
    options => IsDosBatch(options) ? "command.com" : "cmd");

  private static bool IsDosBatch(IReadOnlyDictionary<string, string> options) => options.GetValueOrDefault(Profile) == DosBatchEmitter.Profile;

  /// <summary>The .NET MSIL backend; <c>--profile</c> selects <c>msil/net10</c> or <c>msil/net8</c>, and <c>--output-type</c> selects <c>library</c> or <c>exe</c>.</summary>
  private static Backend Msil(Func<IrModule> implementations) => new("msil",
    MsilEmitter.Runtime,
    options => MsilProfileOf(options).Profile!.ToString(),
    RuleTarget.Neutral with { NarrowMathCalls = true },
    [new(Profile, Choice(MsilProfile.Names)), new(OutputTypeOption, Choice(MsilProfile.OutputKindNames)), new(Float, FloatChoice)],
    options => FloatMisuse(options) ?? MsilProfileOf(options).Error,
    (module, options) => MsilEmitter.Legalize(module, implementations, MsilProfileOf(options).Profile!, FloatModeOf(options)),
    (module, options) => MsilEmitter.Check(module, MsilProfileOf(options).Profile!),
    (module, options, _, _) => MsilEmitter.EmitTarget(module, MsilProfileOf(options).Profile!),
    MsilProfile.Names);

  private static (MsilProfile? Profile, string? Error) MsilProfileOf(IReadOnlyDictionary<string, string> options) {
    MsilProfile.TryParse(options.GetValueOrDefault(Profile), options.GetValueOrDefault(OutputTypeOption), out var profile, out var error);
    return (profile, error);
  }

  /// <summary>The JVM bytecode backend; <c>--profile</c> selects <c>jvm/21</c>, <c>jvm/17</c> or <c>jvm/8</c>, and <c>--package-format</c> selects <c>jar</c> or <c>class</c>.</summary>
  private static Backend Jvm(Func<IrModule> implementations) => new("jvm",
    JvmEmitter.Runtime,
    options => JvmProfileOf(options).Profile!.ToString(),
    RuleTarget.Neutral,
    [new(Profile, Choice(JvmProfile.Names)), new(PackageFormatOption, Choice(JvmProfile.PackageFormatNames)), new(Float, FloatChoice)],
    options => FloatMisuse(options) ?? JvmProfileOf(options).Error,
    (module, options) => JvmEmitter.Legalize(module, implementations, JvmProfileOf(options).Profile!, FloatModeOf(options), PassesOf(options)),
    (module, options) => JvmEmitter.Check(module, JvmProfileOf(options).Profile!),
    (module, options, _, _) => JvmEmitter.EmitTarget(module, JvmProfileOf(options).Profile!),
    JvmProfile.Names) { StandardStreams = ByteStreams };

  private static (JvmProfile? Profile, string? Error) JvmProfileOf(IReadOnlyDictionary<string, string> options) {
    JvmProfile.TryParse(options.GetValueOrDefault(Profile), options.GetValueOrDefault(PackageFormatOption), out var profile, out var error);
    return (profile, error);
  }

  /// <summary>The C++ backend; <c>--profile</c> accepts <c>cpp/cpp17</c>, <c>cpp/cpp20</c> or <c>cpp/cpp23</c>, and <c>--namespace</c> overrides the C++ namespace.</summary>
  private static Backend Cpp(Func<IrModule> implementations) => new("cpp",
    CppEmitter.Runtime,
    options => CppProfileOf(options).Profile!.ToString(),
    RuleTarget.Neutral with { TruthValues = new(64, false, true), ExactDivisionBits = 64, WrapByComparisonBits = 64, FloatThresholdBits = 64, NarrowMathCalls = true },
    [new(Profile, Choice(CppProfile.Names)), new(Namespace, "<name>"), new(Float, FloatChoice)],
    options => FloatMisuse(options) ?? CppProfileOf(options).Error,
    (module, options) => CppEmitter.Legalize(module, implementations, CppProfileOf(options).Profile!, FloatModeOf(options), PassesOf(options)),
    (module, options) => CppEmitter.Check(module, CppProfileOf(options).Profile!),
    (module, options, _, _) => CppEmitter.EmitTarget(module, CppProfileOf(options).Profile!, new CppEmitOptions {
      Namespace = options.GetValueOrDefault(Namespace)
    }),
    CppProfile.Names) { WritesMissingSets = true, ReplacesArrayGlobals = true, StandardStreams = ByteStreams };

  private static (CppProfile? Profile, string? Error) CppProfileOf(IReadOnlyDictionary<string, string> options) {
    CppProfile.TryParse(options.GetValueOrDefault(Profile), out var profile, out var error);
    return (profile, error);
  }

  /// <summary>The VBScript 5.8 backend; <c>--profile</c> selects <c>vbscript/5.8</c>.</summary>
  private static Backend VBScript(Func<IrModule> implementations) => new("vbscript",
    VBScriptEmitter.Runtime,
    options => VBScriptProfileOf(options).Profile!.ToString(),
    RuleTarget.Neutral,
    [new(Profile, Choice(VBScriptProfile.Names)), new(Float, FloatChoice)],
    options => FloatMisuse(options) ?? VBScriptProfileOf(options).Error,
    (module, options) => VBScriptEmitter.Legalize(module, implementations, VBScriptProfileOf(options).Profile!, FloatModeOf(options)),
    (module, options) => VBScriptEmitter.Check(module, VBScriptProfileOf(options).Profile!),
    (module, options, _, _) => VBScriptEmitter.EmitTarget(module, VBScriptProfileOf(options).Profile!),
    VBScriptProfile.Names);

  /// <summary>The Visual Basic backend; <c>--profile</c> selects a classic dialect, <c>visualbasic/vb6</c> to <c>visualbasic/vba7-64</c>, or Visual Basic .NET, <c>vbnet/vb9</c> to <c>vbnet/vb16.9</c>, optionally with a framework after a slash.</summary>
  private static Backend VisualBasic(Func<IrModule> implementations) => new("visualbasic",
    VisualBasicEmitter.Runtime,
    options => VisualBasicProfileOf(options).Profile!.Name,
    RuleTarget.Neutral,
    [new(Profile, Choice(VisualBasicProfile.Names)), new(Float, FloatChoice), new(VbIntegerChecksOption, null)],
    options => FloatMisuse(options) ?? VisualBasicProfileOf(options).Error,
    (module, options) => VisualBasicEmitter.Legalize(module, implementations, VisualBasicProfileOf(options).Profile!, FloatModeOf(options)),
    (module, options) => VisualBasicEmitter.Check(module, VisualBasicProfileOf(options).Profile!),
    (module, options, passes, _) => VisualBasicEmitter.Emit(module, VisualBasicProfileOf(options).Profile!, FloatModeOf(options), null, passes),
    VisualBasicProfile.Names,
    options => VisualBasicEmitter.RuntimeOf(VisualBasicProfileOf(options).Profile!)) { StandardStreams = ByteStreams };

  /// <summary>The PowerBASIC backend; <c>--profile</c> selects <c>powerbasic/pb35</c>, PowerBASIC 3.5 for DOS, or the experimental <c>powerbasic/pb36</c>.</summary>
  private static Backend PowerBasic(Func<IrModule> implementations) => new("powerbasic",
    PowerBasicEmitter.Runtime,
    options => PowerBasicProfileOf(options).Profile!.Name,
    RuleTarget.Neutral,
    [new(Profile, Choice(PowerBasicProfile.Names))],
    options => PowerBasicProfileOf(options).Error,
    (module, options) => PowerBasicEmitter.Legalize(module, implementations, PowerBasicProfileOf(options).Profile!),
    (module, options) => PowerBasicEmitter.Check(module, PowerBasicProfileOf(options).Profile!),
    (module, options, passes, _) => PowerBasicEmitter.Emit(module, PowerBasicProfileOf(options).Profile!, passes),
    PowerBasicProfile.Names);

  /// <summary>The encodings of the standard streams of a backend that writes each character as a byte itself (#3977).</summary>
  private static IrTextEncoding[] ByteStreams => [IrTextEncoding.Utf8, IrTextEncoding.Latin1];

  private static (PowerBasicProfile? Profile, string? Error) PowerBasicProfileOf(IReadOnlyDictionary<string, string> options) {
    PowerBasicProfile.TryParse(options.GetValueOrDefault(Profile), out var profile, out var error);
    return (profile, error);
  }

  private static (VisualBasicProfile? Profile, string? Error) VisualBasicProfileOf(IReadOnlyDictionary<string, string> options) {
    VisualBasicProfile.TryParse(options.GetValueOrDefault(Profile), out var profile, out var error);
    if (profile is null || !options.ContainsKey(VbIntegerChecksOption))
      return (profile, error);
    return profile.IsNet ? (profile with { RemoveIntegerChecks = false }, null) : (null, $"{VbIntegerChecksOption} needs a Visual Basic .NET profile, vbnet/vb9 to vbnet/vb16.9, not '{profile.Name}'");
  }

  private static (VBScriptProfile? Profile, string? Error) VBScriptProfileOf(IReadOnlyDictionary<string, string> options) {
    VBScriptProfile.TryParse(options.GetValueOrDefault(Profile), out var profile, out var error);
    return (profile, error);
  }

  /// <summary>The Perl backend; <c>--profile</c> accepts <c>perl/5.6</c>, <c>perl/5.8</c> or <c>perl/5</c>, <c>--byte-storage</c> chooses <c>array</c> or <c>string</c>, and <c>--object-model</c> chooses <c>blessed</c>, <c>moose</c> or <c>inside-out</c>.</summary>
  private static Backend Perl(Func<IrModule> implementations) => new("perl",
    PerlEmitter.Runtime,
    options => PerlProfileOf(options).Profile!.ToString(),
    RuleTarget.Neutral,
    [new(Profile, Choice(PerlProfile.Names)), new(ByteStorageOption, Choice(PerlProfile.ByteStorageNames)), new(ObjectModelOption, Choice(PerlProfile.ObjectModelNames)), new(Float, FloatChoice)],
    options => FloatMisuse(options) ?? PerlProfileOf(options).Error,
    (module, options) => PerlEmitter.Legalize(module, implementations, PerlProfileOf(options).Profile!, FloatModeOf(options), PassesOf(options)),
    (module, options) => PerlEmitter.Check(module, PerlProfileOf(options).Profile!),
    (module, options, _, layout) => PerlEmitter.EmitTarget(module, PerlProfileOf(options).Profile!, new PerlEmitOptions {
      PackageName = layout?.Package,
      TestFunctions = layout?.Tests is { Count: > 0 } tests ? tests.ToHashSet(StringComparer.Ordinal) : new HashSet<string>(StringComparer.Ordinal)
    }),
    PerlProfile.Names) { ReplacesArrayGlobals = true, StandardStreams = ByteStreams };

  private static (PerlProfile? Profile, string? Error) PerlProfileOf(IReadOnlyDictionary<string, string> options) {
    PerlProfile.TryParse(options.GetValueOrDefault(Profile), options.GetValueOrDefault(ByteStorageOption), options.GetValueOrDefault(ObjectModelOption), out var profile, out var error);
    return (profile, error);
  }

  /// <summary>The Go backend with a capability table; <c>--profile</c> names the language version of Go, <c>--go-module</c> the module path.</summary>
  private static Backend Go(GoCapabilities capabilities, Func<IrModule> implementations) => new("go",
    GoEmitter.Runtime,
    options => GoProfileOf(options).Profile!.Name,
    RuleTarget.Neutral,
    [new(Profile, "<name>"), new(GoModuleOption, "<path>"), new(Float, FloatChoice)],
    options => FloatMisuse(options) ?? GoProfileOf(options).Error,
    (module, options) => GoEmitter.Legalize(module, implementations, GoProfileOf(options).Profile!, FloatModeOf(options), capabilities, PassesOf(options)),
    (module, options) => GoEmitter.Check(module, GoProfileOf(options).Profile!, capabilities, GoOptionsOf(options)),
    (module, options, passes, _) => GoEmitter.Emit(module, GoProfileOf(options).Profile!, FloatModeOf(options), capabilities, passes, GoOptionsOf(options)),
    GoProfile.Names) { ReplacesArrayGlobals = true, StandardStreams = ByteStreams };

  /// <summary>The Go profile <c>--profile</c> names, the default one without it, or what is wrong with the name.</summary>
  private static (GoProfile? Profile, string? Error) GoProfileOf(IReadOnlyDictionary<string, string> options) {
    GoProfile.TryParse(options.GetValueOrDefault(Profile), out var profile, out var error);
    return (profile, error);
  }

  /// <summary>The layout of a Go module the options name.</summary>
  private static GoEmitOptions GoOptionsOf(IReadOnlyDictionary<string, string> options) => new() { ModulePath = options.GetValueOrDefault(GoModuleOption) };

  /// <summary>The Python backend with a capability table; <c>--profile</c> names the version of Python.</summary>
  private static Backend Python(PythonCapabilities capabilities, Func<IrModule> implementations) => new("python",
    PythonEmitter.Runtime,
    options => PythonProfileOf(options).Profile!.Name,
    RuleTarget.Neutral with { FloatThresholdBits = 64 },
    [new(Profile, Choice(PythonProfile.Names)), new(Float, FloatChoice)],
    options => FloatMisuse(options) ?? PythonProfileOf(options).Error,
    (module, options) => PythonEmitter.Legalize(module, implementations, PythonProfileOf(options).Profile!, FloatModeOf(options), capabilities, PassesOf(options)),
    (module, options) => PythonEmitter.Check(module, PythonProfileOf(options).Profile!, capabilities),
    (module, options, passes, _) => PythonEmitter.Emit(module, PythonProfileOf(options).Profile!, FloatModeOf(options), capabilities, passes),
    PythonProfile.Names) { WritesUnions = true, WritesMissingSets = true, BlockValueForms = PythonEmitter.BlockValueForms, ReplacesArrayGlobals = true, StandardStreams = ByteStreams };

  /// <summary>The Kotlin backend; <c>--profile</c> names the language version and, after <c>-jvm</c>, the JVM target (<c>kotlin2.4-jvm17</c>).</summary>
  private static Backend Kotlin(Func<IrModule> implementations) => new("kotlin",
    KotlinEmitter.Runtime,
    options => KotlinProfileOf(options).Profile!.ToString(),
    RuleTarget.Neutral,
    [new(Profile, "<name>"), new(Float, FloatChoice)],
    options => FloatMisuse(options) ?? KotlinProfileOf(options).Error,
    (module, options) => KotlinEmitter.Legalize(module, implementations, KotlinProfileOf(options).Profile!, FloatModeOf(options)),
    (module, options) => KotlinEmitter.Check(module, KotlinProfileOf(options).Profile!),
    (module, options, passes, _) => KotlinEmitter.Emit(module, KotlinProfileOf(options).Profile!, FloatModeOf(options), null, passes),
    KotlinProfile.Everything.Select(profile => profile.ToString()).ToList());

  /// <summary>The Kotlin profile <c>--profile</c> names, the default one without it, or what is wrong with the name.</summary>
  private static (KotlinProfile? Profile, string? Error) KotlinProfileOf(IReadOnlyDictionary<string, string> options) {
    KotlinProfile.TryParse(options.GetValueOrDefault(Profile), out var profile, out var error);
    return (profile, error);
  }

  /// <summary>The Python profile <c>--profile</c> names, the default one without it, or what is wrong with the name.</summary>
  private static (PythonProfile? Profile, string? Error) PythonProfileOf(IReadOnlyDictionary<string, string> options) {
    PythonProfile.TryParse(options.GetValueOrDefault(Profile), out var profile, out var error);
    return (profile, error);
  }

  /// <summary>The Rust backend with a capability table; <c>--profile</c> names the edition, <c>--rust-version</c> the MSRV.</summary>
  private static Backend Rust(RustCapabilities capabilities, Func<IrModule> implementations) => new("rust",
    "rust",
    options => RustProfileOf(options).Profile!.ToString(),
    new RuleTarget(false) { NarrowMathCalls = true },
    [new(Profile, "<name>"), new(RustVersion, "<version>"), new(TrapPolicyOption, Choice(RustProfile.TrapPolicies)), new(AllowUnsafe, null), new(Float, FloatChoice)],
    options => FloatMisuse(options) ?? RustProfileOf(options).Error,
    (module, options) => RustEmitter.Legalize(module, implementations, RustProfileOf(options).Profile!, capabilities, PassesOf(options)),
    (module, options) => RustEmitter.Check(module, RustProfileOf(options).Profile!, capabilities),
    (module, options, passes, layout) => RustEmitter.Emit(module, RustProfileOf(options).Profile!, capabilities, passes, new RustEmitOptions {
      Mode = FloatModeOf(options),
      PackageName = layout?.Package,
      Modules = layout?.Modules ?? new Dictionary<string, string>(),
      CrateRoot = layout?.Modules.Count > 0,
      TestFunctions = layout?.Tests ?? []
    }),
    [.. RustProfile.All.Select(profile => profile.Name)]) { WritesMissingSets = true, ReplacesArrayGlobals = true, StandardStreams = ByteStreams };

  /// <summary>The Rust profile the options of a command line name, unsafe code allowed by <c>--allow-unsafe</c>, or what is wrong with them.</summary>
  private static (RustProfile? Profile, string? Error) RustProfileOf(IReadOnlyDictionary<string, string> options) {
    RustProfile.TryParse(options.GetValueOrDefault(Profile), options.GetValueOrDefault(RustVersion), options.GetValueOrDefault(TrapPolicyOption), out var profile, out var error);
    return (profile?.WithUnsafe(options.ContainsKey(AllowUnsafe)), error);
  }

  /// <summary>The values <c>--float</c> takes.</summary>
  private static string FloatChoice => Choice(["strict", "accurate"]);

  /// <summary>What is wrong with <c>--float</c>: a value other than <c>strict</c> or <c>accurate</c>.</summary>
  private static string? FloatMisuse(IReadOnlyDictionary<string, string> options)
    => options.TryGetValue(Float, out var mode) && mode is not ("strict" or "accurate")
      ? $"unknown floating-point mode '{mode}'; the modes are strict and accurate"
      : null;

  /// <summary>The floating-point mode of <c>--float</c>; <c>accurate</c> by default (ADR 0005).</summary>
  private static FloatMode FloatModeOf(IReadOnlyDictionary<string, string> options)
    => options.GetValueOrDefault(Float) == "strict" ? FloatMode.Strict : FloatMode.Accurate;

  /// <summary>
  /// The portable floating-point implementations, as the build precomputed them, read the first time
  /// a translation needs one: what a target lacks is emitted from it.
  /// </summary>
  private static IrModule Implementations() => PrecomputedImplementations.Module;

  /// <summary>What is wrong with the options of the C# backend: the namespace first, then the profile and its language version.</summary>
  private static string? CSharpMisuse(IReadOnlyDictionary<string, string> options) {
    if (options.TryGetValue(Namespace, out var name) && !CSharpEmitter.IsNamespace(name))
      return $"'{name}' is not a namespace name";

    return CSharpProfile.TryParse(options.GetValueOrDefault(Profile, CSharpProfile.Default.Name), options.GetValueOrDefault(LangVersion), out _, out var problem) ? null : problem;
  }

  /// <summary>The profile the options name: <c>--profile</c>, or the default one, at the language version of <c>--langversion</c>.</summary>
  private static CSharpProfile CSharpProfileOf(IReadOnlyDictionary<string, string> options)
    => CSharpProfile.Parse(options.GetValueOrDefault(Profile, CSharpProfile.Default.Name), options.GetValueOrDefault(LangVersion));

  private static string Choice(IEnumerable<string> names) => $"<{string.Join('|', names)}>";

  /// <summary>Names in quotes, the last joined by "and", the others by commas: 'a', 'b' and 'c'.</summary>
  private static string Listed(IEnumerable<string> names) {
    var quoted = names.Select(name => $"'{name}'").ToList();
    return quoted.Count < 2 ? string.Concat(quoted) : $"{string.Join(", ", quoted[..^1])} and {quoted[^1]}";
  }

  /// <summary>Reports a command line the command cannot carry out as <c>PLY0003</c>.</summary>
  /// <summary>Writes the IR of a module that no backend reads, below the output directory (#3429).</summary>
  /// <returns><see langword="false"/> when the directory or the file cannot be written.</returns>
  private static bool Dumped(IrModule module, string file, IReadOnlyDictionary<string, string> options, CliContext context) {
    var directory = options[Output];
    try {
      var full = context.Resolve(directory);
      Directory.CreateDirectory(full);
      WriteIr(module, file, full, directory, context);
      return true;
    } catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException) {
      CliPaths.NotCreatable(directory, exception.Message, context);
      return false;
    }
  }

  /// <summary>The IR as <see cref="IrPrinter"/> writes it, as <c>&lt;stem&gt;.ir.txt</c> in the directory, named on standard output as typed.</summary>
  private static void WriteIr(IrModule module, string file, string full, string directory, CliContext context) {
    var name = Path.GetFileNameWithoutExtension(file) + ".ir.txt";
    File.WriteAllText(Path.Combine(full, name), IrPrinter.Print(module), new UTF8Encoding(false));
    context.Output.WriteLine(Path.Combine(directory, name));
  }

  private static int Refuse(CliContext context, string message) {
    context.Report(Diagnostic.Create(CliDiagnostics.CommandLine, null, message));
    return (int)ExitCode.UsageError;
  }

  /// <summary>What the manifest of a translation records beyond the emitted module: the input and what the stages before the backend found.</summary>
  /// <param name="File">What a note is about: the input as typed, or the module of several inputs.</param>
  /// <param name="Inputs">The source files.</param>
  /// <param name="Language">The source language.</param>
  /// <param name="Caveats">What the imported code is known to do differently from the source.</param>
  /// <param name="Applications">Every rule the optimizer applied.</param>
  /// <param name="IsBinary">Whether the input is a binary file, which has no licence header to read.</param>
  /// <param name="Recovered">Whether the frontend lifted the module from machine code.</param>
  private sealed record Record(string File, IReadOnlyList<SourceInput> Inputs, string Language, IReadOnlyList<ManifestMessage> Caveats, IReadOnlyList<RuleApplication> Applications, bool IsBinary = false, bool Recovered = false) {

    /// <summary>The project files that say which sources there are and how they are compiled; they are no part of what is translated.</summary>
    public IReadOnlyList<SourceInput> ProjectFiles { get; init; } = [];

  }

  private static readonly UTF8Encoding _utf8 = new(false);

  /// <summary>What carrying the helpers obliges to: for each licence identifier of theirs, keeping its notice.</summary>
  private static List<string> Obligations(IReadOnlyList<EmittedHelper> helpers)
    => [.. helpers.SelectMany(helper => helper.Licence.Split(" AND ", StringSplitOptions.TrimEntries)).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)
      .Select(licence => $"{licence}: keep the copyright and licence notice of the helpers under it ({EmittedHelper.GrantUrl} and the notices of their origins)")];

  /// <summary>The record of a contract in the manifest: its level, its floating-point profile and the dimensions it keeps.</summary>
  private static ManifestCompatibility CompatibilityRecord(CompatibilityContract contract)
    => new(contract.Name, contract.Float == FloatMode.Strict ? "strict" : "accurate", [.. contract.Kept.Select(CompatibilityContract.NameOf)]);

  /// <summary>
  /// The manifest of a translation, in the state <c>generated</c>. Every path in it is relative to the
  /// output directory, so the command line it records writes the same output again when run there.
  /// </summary>
  private static Manifest TranslationManifest(IrModule module, IReadOnlyDictionary<string, string> options, CliContext context, Backend backend, Record record, string output, IReadOnlyList<ManifestOutput> outputs, IReadOnlyList<EmittedHelper> helpers, IReadOnlyDictionary<string, FallbackRung> rungs) {
    var inputs = record.ProjectFiles.Concat(record.Inputs).Select(input => new ManifestInput(InputPath(output, input.Path), ManifestWriter.Sha256(input.Bytes), null)).ToList();
    // The files are named one by one: a folder may have others when the command runs again. A project is named itself.
    List<string> command = ["translate", .. inputs.Take(record.ProjectFiles.Count > 0 ? 1 : inputs.Count).Select(input => input.Path), From, options[From], To, options[To], Output, "."];
    // The report of the static typing is no part of the output, and its path no path of it.
    foreach (var (name, value) in options.Where(option => !_required.Contains(option.Key) && option.Key is not (TypeReportOption or RemarksOption or Exclude)))
      command.AddRange(name is ExplainOpt or ExplainTypes or JsDocContracts or TypedArrays or AllowUnsafe or ImplicitUsingsOption ? [name] : [name, value]);

    command.AddRange(context.ContributedArguments);
    var mode = FloatModeOf(options);
    var runtime = backend.ProfileRuntime?.Invoke(options) ?? backend.Runtime;
    return new Manifest {
      Compiler = new(ProductInfo.Name, ProductInfo.Version, IrModuleFormat.Version),
      Command = command,
      Inputs = inputs,
      Frontend = new(record.Language, null),
      Target = new(backend.Name, backend.ProfileName(options), runtime, "any"),
      Outputs = outputs,
      Api = [.. module.Functions.Where(function => function.IsPublic).Select(function => new ManifestApiSymbol(function.Name,
        $"{function.ReturnType} {function.Name}({string.Join(", ", function.Parameters.Select(parameter => $"{parameter.Type} {parameter.Name}"))})"))],
      Functions = FallbackRungs.Functions(module, rungs, record.Recovered),
      Intrinsics = [.. FloatManifest.Operations(module).Select(op => $"INTRINSICS.{op}")],
      FloatingPoint = FloatManifest.HasFloat(module)
        ? new(mode == FloatMode.Strict ? "strict" : "accurate", [.. FloatManifest.Natives(module, mode, runtime).Select(native => new ManifestNativeFunction(
          $"INTRINSICS.{native.Op}", native.Format.ToString(), native.Contract.ToString(), native.Runtime, native.Slack, native.Bound))])
        : null,
      Helpers = [.. helpers.Select(helper => new ManifestHelper(helper.Symbol, helper.Licence, helper.Origin, helper.CallSites, helper.Size, helper.DependsOn))],
      NativeDependencies = [.. module.ForeignFunctions.Select(function => function.Library).Distinct().Select(library => new ManifestNativeDependency(library, "unspecified", "NOASSERTION"))],
      Licensing = new(OutputLicence.Of(record.IsBinary ? null : LicenceOf(record.Inputs), helpers.Select(helper => helper.Licence)), Obligations(helpers), []),
      Caveats = [.. record.Caveats, .. ForeignCaveats(module, options, backend)],
      Optimization = new(options.GetValueOrDefault(Opt, "default"), options.TryGetValue(DisableOpt, out var disabled) ? disabled.Split(',') : [],
        [.. record.Applications.Select(application => application.Id).Distinct().Select(id => new ManifestPass(id, "unproven"))]),
      Compatibility = CompatibilityRecord(ContractOf(options)),
      Warnings = ManifestMessage.WarningsOf(context.Diagnostics.Items),
      Toolchains = [],
      Chain = VerificationChain.Crossed(record.Recovered, record.Applications.Count > 0),
      Commands = new(CliContext.Invocation(command), null)
    };
  }

  /// <summary>
  /// The path of the input relative to the output directory, with <c>/</c>; only its file name where
  /// the relative path would climb to the root of the file system or cross to another drive, since
  /// such a path names the host's directories as an absolute one does.
  /// </summary>
  /// <param name="output">The full path of the output directory.</param>
  /// <param name="input">The full path of the input.</param>
  /// <returns>The path the manifest records.</returns>
  public static string InputPath(string output, string input) {
    var relative = Path.GetRelativePath(output, input);
    var separators = new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar };
    var depth = output[Path.GetPathRoot(output)!.Length..].Split(separators, StringSplitOptions.RemoveEmptyEntries).Length;
    var climbs = relative.Split(separators).TakeWhile(segment => segment == "..").Count();
    return ManifestWriter.PortablePath(Path.IsPathRooted(relative) || climbs >= depth ? Path.GetFileName(input) : relative);
  }

  /// <summary>An option of the command.</summary>
  /// <param name="Name">The option as the command line writes it.</param>
  /// <param name="Value">What the help shows as its value, or <see langword="null"/> for an option that takes none.</param>
  private sealed record OptionSpec(string Name, string? Value);

  /// <summary>A source language of the command.</summary>
  /// <param name="Name">The name <c>--from</c> takes.</param>
  /// <param name="Options">The options only this language has.</param>
  /// <param name="Misuse">What is wrong with the values of those options, or <see langword="null"/>.</param>
  /// <param name="Import">
  /// Turns a file name, its text and the options into a module. When there is none it has written
  /// the reasons and the exit code says of which kind they are.
  /// </param>
  private sealed record Frontend(
    string Name,
    OptionSpec[] Options,
    Func<IReadOnlyDictionary<string, string>, string?> Misuse,
    Func<string, string, IReadOnlyDictionary<string, string>, CliContext, (IrModule? Module, int ExitCode, IReadOnlyList<ManifestMessage> Caveats)>? Import,
    Func<string, byte[], IReadOnlyDictionary<string, string>, CliContext, (IrModule? Module, int ExitCode, IReadOnlyList<ManifestMessage> Caveats)>? ImportBytes = null) {

    /// <summary>The frontend of a language that takes several files as one program, in place of <see cref="Import"/> (#4569); the files come sorted by name.</summary>
    public Func<IReadOnlyList<(string Path, string Text)>, IReadOnlyDictionary<string, string>, CliContext, (IrModule? Module, int ExitCode, IReadOnlyList<ManifestMessage> Caveats)>? ImportSet { get; init; }

    /// <summary>Whether the language is C#, which takes several files as one program too, and a project that names them (#4570).</summary>
    public bool ReadsProjects { get; init; }

    /// <summary>The extensions a folder is searched for, each with its dot.</summary>
    public IReadOnlyList<string> Extensions { get; } = _extensions[Name];

    /// <summary>How the frontend reads the bytes of its source as text; UTF-8 when it names nothing (#3976).</summary>
    public Func<byte[], string>? Decode { get; init; }

    /// <summary>Whether the frontend lifts machine code, whose structure it recovers: its functions stand on the rung <c>recovered</c> (#2241).</summary>
    public bool Recovers { get; init; }

    /// <summary>What a translation from this language keeps unless <c>--compat</c> says otherwise (ADR 0014).</summary>
    public CompatibilityContract Contract { get; init; } = CompatibilityContract.Semantic;

    /// <summary>Whether an option belongs to this language.</summary>
    public bool Has(string option) => this.Options.Any(candidate => candidate.Name == option);

  }

  /// <summary>A target language of the command.</summary>
  /// <param name="Name">The name <c>--to</c> takes.</param>
  /// <param name="Runtime">The runtime of the generated code, by its toolchain key.</param>
  /// <param name="ProfileName">The profile the options name, as the header of a generated file states it.</param>
  /// <param name="Target">What the capability table tells the optimizer about the costs of the target.</param>
  /// <param name="Options">The options this language reads; another target may read one of them its own way.</param>
  /// <param name="Misuse">What is wrong with the values of those options, or <see langword="null"/>.</param>
  /// <param name="Lower">The module with the floating-point operations the target lacks replaced by their portable implementations.</param>
  /// <param name="Check">Why a module cannot be emitted with the options given; empty when it can.</param>
  /// <param name="Emit">Writes a module that passed the check, running the target passes the options let run.</param>
  /// <summary>How a source with modules of its own is laid out.</summary>
  /// <param name="Package">The package name the source gives, the folder of a crate's <c>src/lib.rs</c>; <see langword="null"/> for none.</param>
  /// <param name="Modules">The module of each function outside the root, by IR name: its path from the root, <c>util::bits</c>.</param>
  /// <param name="Tests">The functions that are the source's tests, by IR name.</param>
  internal sealed record CrateLayout(string? Package, IReadOnlyDictionary<string, string> Modules, IReadOnlyList<string> Tests);

  /// <summary>The caveat of a module with a monitor or a volatile field translated for a target that writes neither (#2362).</summary>
  internal const string SingleThreaded = "single-threaded";

  /// <summary>What <see cref="SingleThreaded"/> means for the translation.</summary>
  internal const string SingleThreadedDescription = "the target runs the code on one thread: a monitor (@Synchronized, lock) is written as its body without the lock, and a volatile field or global as a plain one";

  private sealed record Backend(
    string Name,
    string Runtime,
    Func<IReadOnlyDictionary<string, string>, string> ProfileName,
    RuleTarget Target,
    OptionSpec[] Options,
    Func<IReadOnlyDictionary<string, string>, string?> Misuse,
    Func<IrModule, IReadOnlyDictionary<string, string>, IrModule> Lower,
    Func<IrModule, IReadOnlyDictionary<string, string>, IReadOnlyList<Diagnostic>> Check,
    Func<IrModule, IReadOnlyDictionary<string, string>, TargetPassOptions, CrateLayout?, TargetEmission> Emit,
    IReadOnlyList<string> Profiles,
    Func<IReadOnlyDictionary<string, string>, string>? ProfileRuntime = null,
    bool LinksNativeExecutable = false) {

    /// <summary>Whether an option belongs to this language.</summary>
    public bool Has(string option) => this.Options.Any(candidate => candidate.Name == option);

    /// <summary>Whether the backend writes an optional of several missing values (#2029): JavaScript natively, C#, Python, Rust and C++ as a struct.</summary>
    public bool WritesMissingSets { get; init; }

    /// <summary>Whether the backend writes an array global that a statement replaces (#3938): C#, JavaScript, Python, Perl and Rust.</summary>
    public bool ReplacesArrayGlobals { get; init; }

    /// <summary>Whether the backend writes a monitor and the volatile mark of a field (#2362): C# as <c>lock</c> and <c>volatile</c>; every other target runs the code on one thread.</summary>
    public bool KeepsMonitors { get; init; }

    /// <summary>Whether the target makes the one instance of a class where it is first read (<see cref="IrInstances"/>), as C#'s static constructors do; functions of the module do it for every other.</summary>
    public bool MakesInstancesOnFirstUse { get; init; }

    /// <summary>Whether the backend that writes such an optional needs no struct for it: the language tells the missing values apart itself, as JavaScript does.</summary>
    public bool HoldsMissingSets { get; init; }

    /// <summary>Whether the backend writes closed unions (#1596, #1598, #1599), so that the de-dynamicization makes them (ADR 0300 level 5).</summary>
    public bool WritesUnions { get; init; }

    /// <summary>The encodings of the standard streams the backend writes (#3977): UTF-8 everywhere, a byte per character too in every backend that writes the streams.</summary>
    public IReadOnlyList<IrTextEncoding> StandardStreams { get; init; } = [IrTextEncoding.Utf8];

    /// <summary>
    /// Whether the backend gives every frozen Array a module lets out a read-only type at the boundary with the options given - each
    /// marked field, static, result and exported constant (#3753) - so that the writes the frontend made on that promise need no
    /// warning. A backend claims it only with the test that no marked value of a module prints writable: C# where the profile has the
    /// read-only form of every marked place (#3754), no other backend yet.
    /// </summary>
    public Func<IrModule, IReadOnlyDictionary<string, string>, bool> HonoursFrozenBoundary { get; init; } = (_, _) => false;

    /// <summary>The forms the backend writes a block value in where it stands, which legalization did not take out (#1994).</summary>
    public IrBlockValueForms BlockValueForms { get; init; }

  }

}
