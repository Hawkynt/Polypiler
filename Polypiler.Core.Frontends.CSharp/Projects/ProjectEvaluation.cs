using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml;
using System.Xml.Linq;

namespace Polypiler.Core.Frontends.CSharp;

/// <summary>
/// One project file, evaluated without MSBuild in the order MSBuild has: the properties of
/// <c>Directory.Build.props</c>, of the project and of <c>Directory.Build.targets</c> first, then the
/// items of all three. Targets and tasks are never looked at, and nothing of the project is executed.
/// </summary>
internal sealed class ProjectEvaluation {

  /// <summary>The configuration a project is read in: that of a release, without <c>DEBUG</c>.</summary>
  private const string Configuration = "Release";

  /// <summary>How deep imports may be nested before they are taken for a circle.</summary>
  private const int MaximumImports = 64;

  private static readonly string[] _skipped = ["Target", "UsingTask", "ItemDefinitionGroup", "ProjectExtensions"];

  private readonly string _path;
  private readonly string _folder;
  private readonly Func<string, string> _nameOf;
  private readonly Dictionary<string, ProjectValue> _properties = new(StringComparer.OrdinalIgnoreCase);
  private readonly HashSet<string> _global = new(StringComparer.OrdinalIgnoreCase) { "Configuration" };
  private readonly List<(string File, XElement Group)> _items = [];
  private readonly List<string> _read = [];
  private int _depth;

  private ProjectEvaluation(string path, Func<string, string> nameOf, string? framework) {
    this._path = path;
    this._folder = Path.GetDirectoryName(path)!;
    this._nameOf = nameOf;
    this._properties["Configuration"] = new(Configuration);
    if (framework is null)
      return;

    this._properties["TargetFramework"] = new(framework);
    this._global.Add("TargetFramework");
  }

  /// <summary>The project files read: the project, and those it is given and imports.</summary>
  public IReadOnlyList<string> Read => this._read;

  /// <summary>The source files, as full paths, each once.</summary>
  public IReadOnlyList<string> Sources { get; private set; } = [];

  /// <summary>The projects referenced for their types, as full paths.</summary>
  public IReadOnlyList<string> References { get; private set; } = [];

  /// <summary>The names of the packages referenced.</summary>
  public IReadOnlyList<string> Packages { get; private set; } = [];

  /// <summary>What every file uses, each as it follows <c>global using</c>.</summary>
  public IReadOnlyList<string> Usings { get; private set; } = [];

  /// <summary>The preprocessor symbols.</summary>
  public IReadOnlyList<string> Symbols { get; private set; } = [];

  /// <summary>The C# version.</summary>
  public string LanguageVersion { get; private set; } = "";

  /// <summary>Whether <c>unsafe</c> code is allowed.</summary>
  public bool AllowsUnsafe { get; private set; }

  /// <summary>Whether arithmetic is checked where the source does not say.</summary>
  public bool IsChecked { get; private set; }

  /// <summary>Evaluates a project.</summary>
  /// <param name="path">The full path of the project file, which is there.</param>
  /// <param name="nameOf">What diagnostics call a file, by its full path.</param>
  /// <exception cref="ProjectRefusal">Something the import needs is not understood or not there.</exception>
  public static ProjectEvaluation Of(string path, Func<string, string> nameOf) {
    var evaluation = new ProjectEvaluation(path, nameOf, null);
    evaluation.Run();
    return evaluation.Known("TargetFramework").Length == 0 && evaluation.Chosen() is { } framework ? Of(path, nameOf, framework) : evaluation.Finished();
  }

  private static ProjectEvaluation Of(string path, Func<string, string> nameOf, string framework) {
    var evaluation = new ProjectEvaluation(path, nameOf, framework);
    evaluation.Run();
    return evaluation.Finished();
  }

  /// <summary>Of several target frameworks the one nearest to .NET 10; <see langword="null"/> where the project lists none.</summary>
  private string? Chosen() {
    var listed = ProjectText.List(this.Known("TargetFrameworks")).ToList();
    return listed.Count == 0 ? null
      : listed.Select(ProjectFramework.Of).Where(framework => framework is not null).MaxBy(framework => framework!.Rank)?.Name
      ?? throw ProjectRefusal.NotUnderstood($"none of the target frameworks '{string.Join(';', listed)}' is one this import knows", this._nameOf(this._path));
  }

  private void Run() {
    var root = this.Load(this._path);
    var sdk = root.Attribute("Sdk")?.Value.Split('/')[0];
    if (!"Microsoft.NET.Sdk".Equals(sdk, StringComparison.OrdinalIgnoreCase))
      throw ProjectRefusal.NotUnderstood(sdk is null ? "a project without 'Sdk=\"Microsoft.NET.Sdk\"'" : $"the SDK '{sdk}'", this._nameOf(this._path), root);

    this.Beside("Directory.Build.props");
    this.Default("Platform", "AnyCPU");
    this.Default("BaseIntermediateOutputPath", "obj/");
    var symbols = this.Value("DefineConstants");
    this._properties["DefineConstants"] = symbols.Unknown is not null ? symbols : new(symbols.Text.Length == 0 ? "TRACE" : symbols.Text + ";TRACE");
    this.File(this._path, root);
    this.Default("BaseOutputPath", "bin/");
    this.Default("TargetFrameworkIdentifier", ProjectFramework.Of(this.Value("TargetFramework").Text)?.Identifier ?? "");
    this.Beside("Directory.Build.targets");
  }

  private void Default(string property, string value) {
    if (this.Value(property) is { Unknown: null, Text.Length: 0 })
      this._properties[property] = new(value);
  }

  /// <summary>Reads the file of a name in the nearest folder above the project that has it.</summary>
  private void Beside(string name) {
    for (var folder = this._folder; folder is not null; folder = Path.GetDirectoryName(folder))
      if (System.IO.File.Exists(Path.Combine(folder, name))) {
        this.File(Path.Combine(folder, name));
        return;
      }
  }

  private XElement Load(string path) {
    this._read.Add(path);
    try {
      using var reader = XmlReader.Create(path, new() { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
      return XDocument.Load(reader, LoadOptions.SetLineInfo).Root!;
    } catch (XmlException malformed) {
      throw new ProjectRefusal(CSharpProject.NotUnderstoodDescriptor.At($"the project file is no XML: {malformed.Message}", this._nameOf(path), malformed.LineNumber, malformed.LinePosition));
    }
  }

  private void File(string path, XElement? root = null) {
    if (++this._depth > MaximumImports)
      throw ProjectRefusal.NotUnderstood("imports in a circle", this._nameOf(path));

    foreach (var element in (root ?? this.Load(path)).Elements())
      switch (element.Name.LocalName) {
        case "PropertyGroup":
          if (this.Applies(element, path))
            this.Properties(element, path);
          break;
        case "ItemGroup":
          this._items.Add((path, element));
          break;
        case "Import":
          this.Import(element, path);
          break;
        case "ImportGroup":
          if (this.Applies(element, path))
            foreach (var import in element.Elements())
              this.Import(import, path);
          break;
        case var name when !_skipped.Contains(name):
          throw ProjectRefusal.NotUnderstood($"the element '{name}'", this._nameOf(path), element);
      }

    --this._depth;
  }

  private void Properties(XElement group, string file) {
    foreach (var property in group.Elements())
      if (!this._global.Contains(property.Name.LocalName) && this.Applies(property, file))
        this._properties[property.Name.LocalName] = property.HasElements ? new("", property.Name.LocalName) : this.Expand(property.Value.Trim(), file);
  }

  private void Import(XElement import, string file) {
    if (!this.Applies(import, file))
      return;

    if (import.Attribute("Sdk") is { } sdk)
      throw ProjectRefusal.NotUnderstood($"an import of the SDK '{sdk.Value}'", this._nameOf(file), sdk);

    foreach (var pattern in this.List(import, "Project", file)) {
      var path = ProjectGlob.Full(Path.GetDirectoryName(file)!, pattern);
      if (!System.IO.File.Exists(path))
        throw ProjectRefusal.Missing($"the imported file '{pattern}' is not there", this._nameOf(file), import);

      this.File(path);
    }
  }

  /// <summary>Whether the condition of an element holds.</summary>
  private bool Applies(XElement element, string file) => element.Attribute("Condition") is not { } condition
    || (ProjectCondition.Holds(condition.Value, name => this.Value(name, file)) ?? throw ProjectRefusal.NotUnderstood($"the condition \"{condition.Value.Trim()}\"", this._nameOf(file), condition));

  private ProjectValue Expand(string text, string file) => ProjectText.Expand(text, name => this.Value(name, file));

  /// <summary>The value of a property; one that is not set is empty, as in MSBuild.</summary>
  private ProjectValue Value(string name, string? file = null) => name.ToUpperInvariant() switch {
    "MSBUILDPROJECTNAME" => new(Path.GetFileNameWithoutExtension(this._path)),
    "MSBUILDPROJECTFILE" => new(Path.GetFileName(this._path)),
    "MSBUILDPROJECTEXTENSION" => new(Path.GetExtension(this._path)),
    "MSBUILDPROJECTFULLPATH" => new(this._path),
    "MSBUILDPROJECTDIRECTORY" => new(this._folder),
    "MSBUILDTHISFILE" => new(Path.GetFileName(file ?? this._path)),
    "MSBUILDTHISFILENAME" => new(Path.GetFileNameWithoutExtension(file ?? this._path)),
    "MSBUILDTHISFILEFULLPATH" => new(file ?? this._path),
    "MSBUILDTHISFILEDIRECTORY" => new(Path.GetDirectoryName(file ?? this._path) + Path.DirectorySeparatorChar),
    // What the machine or the version of MSBuild decides is not the project's to say.
    "OS" => new("", "$(OS)"),
    var key when key.StartsWith("MSBUILD", StringComparison.Ordinal) => new("", $"$({name})"),
    _ => this._properties.GetValueOrDefault(name, new(""))
  };

  /// <summary>The value of a property the import needs.</summary>
  private string Known(string name) => this.Value(name) is { Unknown: null, Text: var text } ? text
    : throw ProjectRefusal.NotUnderstood($"the property '{name}', whose value is {this.Value(name).Unknown}", this._nameOf(this._path));

  /// <summary>Whether a property the import needs is set to true.</summary>
  private bool IsSet(string name) => ProjectCondition.Truth(this.Known(name)) == true;

  /// <summary>The parts of an attribute that is a list; none where it is absent.</summary>
  private IEnumerable<string> List(XElement element, string attribute, string file) {
    if (element.Attribute(attribute) is not { } list)
      return [];

    var value = this.Expand(list.Value, file);
    return value.Unknown is null ? ProjectText.List(value.Text) : throw ProjectRefusal.NotUnderstood($"{value.Unknown} in the {attribute} of '{element.Name.LocalName}'", this._nameOf(file), list);
  }

  /// <summary>A metadatum of an item, an attribute or an element of it; empty where it is absent.</summary>
  private string Metadatum(XElement item, string name, string file) {
    var written = item.Attribute(name)?.Value ?? item.Elements().LastOrDefault(element => element.Name.LocalName == name && this.Applies(element, file))?.Value ?? "";
    var value = this.Expand(written.Trim(), file);
    return value.Unknown is null ? value.Text : throw ProjectRefusal.NotUnderstood($"{value.Unknown} in the {name} of '{item.Name.LocalName}'", this._nameOf(file), item);
  }

  /// <summary>Reads the items, which see the final properties, and what the properties say about the compilation.</summary>
  private ProjectEvaluation Finished() {
    var framework = ProjectFramework.Of(this.Known("TargetFramework"))
      ?? throw ProjectRefusal.NotUnderstood($"the target framework '{this.Known("TargetFramework")}'", this._nameOf(this._path));
    var sources = new List<string>();
    if (!IsOff("EnableDefaultItems") && !IsOff("EnableDefaultCompileItems"))
      sources.AddRange(this.DefaultSources());

    var references = new List<(string Path, string File, XElement Item)>();
    var packages = new List<string>();
    var usings = new List<(string Name, string Text)>();
    if (this.Known("ImplicitUsings") is var implicitly && (implicitly.Equals("enable", StringComparison.OrdinalIgnoreCase) || implicitly.Equals("true", StringComparison.OrdinalIgnoreCase)))
      usings.AddRange(SourceFiles.SdkUsings.Where(name => name != "System.Net.Http" || framework.Identifier != ".NETFramework").Select(name => (name, $"global::{name}")));

    foreach (var (file, group) in this._items)
      if (this.Applies(group, file))
        foreach (var item in group.Elements().Where(item => item.Name.LocalName is "Compile" or "ProjectReference" or "PackageReference" or "Using" && this.Applies(item, file)))
          switch (item.Name.LocalName) {
            case "Compile":
              this.Compile(item, file, sources);
              break;
            case "ProjectReference":
              var removed = this.List(item, "Remove", file).Select(pattern => ProjectGlob.Matcher(this._folder, pattern)).ToList();
              references.RemoveAll(reference => removed.Exists(matches => matches(reference.Path)));
              if (ProjectCondition.Truth(this.Metadatum(item, "ReferenceOutputAssembly", file)) != false && !this.Metadatum(item, "OutputItemType", file).Equals("Analyzer", StringComparison.OrdinalIgnoreCase))
                references.AddRange(this.List(item, "Include", file).SelectMany(pattern => ProjectGlob.Files(this._folder, pattern)).Select(path => (path, file, item)));
              break;
            case "PackageReference":
              packages.RemoveAll(package => this.List(item, "Remove", file).Contains(package, StringComparer.OrdinalIgnoreCase));
              packages.AddRange(this.List(item, "Include", file));
              break;
            default:
              var gone = this.List(item, "Remove", file).ToList();
              usings.RemoveAll(used => gone.Contains(used.Name));
              usings.AddRange(this.List(item, "Include", file).Select(name => (name, this.Using(item, name, file))));
              break;
          }

    foreach (var (path, file, item) in references)
      if (!Path.GetExtension(path).Equals(".csproj", StringComparison.OrdinalIgnoreCase))
        throw ProjectRefusal.NotUnderstood($"a reference to '{this._nameOf(path)}', which is no C# project", this._nameOf(file), item);
      else if (!System.IO.File.Exists(path))
        throw ProjectRefusal.Missing($"the referenced project '{this._nameOf(path)}' is not there", this._nameOf(file), item);

    this.Sources = [.. sources.Distinct(StringComparer.Ordinal)];
    this.References = [.. references.Select(reference => reference.Path).Distinct(StringComparer.Ordinal)];
    this.Packages = [.. packages.Distinct(StringComparer.OrdinalIgnoreCase)];
    this.Usings = [.. usings.Select(used => used.Text).Distinct(StringComparer.Ordinal)];
    this.Symbols = [.. this.Known("DefineConstants").Split([';', ',', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
      .Append("RELEASE").Concat(this.IsSet("DisableImplicitFrameworkDefines") ? [] : framework.Symbols).Distinct(StringComparer.Ordinal)];
    this.LanguageVersion = this.Known("LangVersion") is { Length: > 0 } version ? version : framework.LanguageVersion;
    this.AllowsUnsafe = this.IsSet("AllowUnsafeBlocks");
    this.IsChecked = this.IsSet("CheckForOverflowUnderflow");
    return this;

    bool IsOff(string property) => this.Known(property) is { Length: > 0 } value && !value.Equals("true", StringComparison.OrdinalIgnoreCase);
  }

  /// <summary>The C# files of the folder but those of the output folders, and of folders with a dot before their name.</summary>
  private IEnumerable<string> DefaultSources() {
    string[] excluded = [
      $"{this.Known("BaseOutputPath")}/**", $"{this.Known("BaseIntermediateOutputPath")}/**", "**/.*/**",
      .. ProjectText.List(this.Known("DefaultItemExcludes")), .. ProjectText.List(this.Known("DefaultExcludesInProjectFolder")), .. ProjectText.List(this.Known("DefaultItemExcludesInProjectFolder"))
    ];
    return this.Without(ProjectGlob.Files(this._folder, "**/*.cs"), excluded);
  }

  private IEnumerable<string> Without(IEnumerable<string> files, IEnumerable<string> patterns) {
    var excluded = patterns.Select(pattern => ProjectGlob.Matcher(this._folder, pattern)).ToList();
    return files.Where(file => !excluded.Exists(matches => matches(file)));
  }

  private void Compile(XElement item, string file, List<string> sources) {
    if (item.Attribute("Remove") is not null) {
      var kept = this.Without(sources, this.List(item, "Remove", file)).ToList();
      sources.Clear();
      sources.AddRange(kept);
    }

    foreach (var source in this.Without(this.List(item, "Include", file).SelectMany(pattern => ProjectGlob.Files(this._folder, pattern)), this.List(item, "Exclude", file)))
      sources.Add(System.IO.File.Exists(source) ? source : throw ProjectRefusal.Missing($"the source file '{this._nameOf(source)}' is not there", this._nameOf(file), item));
  }

  private string Using(XElement item, string name, string file)
    => this.Metadatum(item, "Alias", file) is { Length: > 0 } alias ? $"{alias} = global::{name}"
      : ProjectCondition.Truth(this.Metadatum(item, "Static", file)) == true ? $"static global::{name}"
      : $"global::{name}";

}
