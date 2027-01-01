using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Polypiler.Core.Frontends.Python.Ast;
using Polypiler.Core.Frontends.Python.Resolution;

namespace Polypiler.Core.Frontends.Python.Model;

/// <summary>The platforms CPython runs on that an attribute of a module of the standard library is on (#2052).</summary>
[Flags]
internal enum PyPlatforms {

  /// <summary>On no platform.</summary>
  None = 0,

  /// <summary>Linux, <c>sys.platform == 'linux'</c>.</summary>
  Linux = 1,

  /// <summary>Windows, <c>sys.platform == 'win32'</c>.</summary>
  Windows = 2,

  /// <summary>macOS, <c>sys.platform == 'darwin'</c>.</summary>
  Darwin = 4,

  /// <summary>On every one of them.</summary>
  All = Linux | Windows | Darwin

}

/// <summary>
/// <c>hasattr(m, 'name')</c> or <c>getattr(m, 'name'[, default])</c> of a module the import imports, by
/// a constant name (#2052): the module, of the standard library or of the import, the name, and the
/// platforms CPython 3.14 has it on; <see cref="Where"/> is <see langword="null"/> where they are not known.
/// </summary>
/// <param name="Module">The name of the module, such as <c>os</c>.</param>
/// <param name="Name">The name of the attribute.</param>
/// <param name="Where">The platforms that have it, or <see langword="null"/>.</param>
/// <param name="Default">The default of a <c>getattr</c>, or <see langword="null"/>.</param>
internal sealed record AttributeTest(string Module, string Name, PyPlatforms? Where, PyNode? Default) {

  /// <summary>The attribute test a call is, or <see langword="null"/> for any other call of <c>hasattr</c> or <c>getattr</c>.</summary>
  public static AttributeTest? Of(PyNode call, ModuleModel module, Func<PyNode, Binding> resolve) {
    var arguments = call.Nodes("args");
    var has = call.Node("func")!.Text("id") == "hasattr";
    if (call.Nodes("keywords").Count > 0 || arguments.Count < 2 || arguments.Count > (has ? 2 : 3)
        || arguments[1] is not { Kind: "Constant", Value: string name } || !arguments[0].Is("Name") || resolve(arguments[0]) != Binding.Import)
      return null;

    var import = module.Imports[arguments[0].Text("id")!];
    var held = arguments.Count == 3 ? arguments[2] : null;
    if (import.User is { } user)
      return import.Name is null ? new(user.Name, name, Binds(user, name) ? PyPlatforms.All : PyPlatforms.None, held) : null;

    var library = import.Name is null ? import.Module : $"{import.Module}.{import.Name}";
    return ModuleAttributes.Lists(library) ? new(library, name, ModuleAttributes.Where(library, name), held) : null;
  }

  /// <summary>The read of the attribute, <c>m.name</c>, at the call.</summary>
  public PyNode Read(PyNode call) => PyAst.Make("Attribute", call.Range, call.Nodes("args")[0], this.Name, PyAst.Singleton("Load"));

  /// <summary>Whether a module of the import binds a name on every path through its statements.</summary>
  private static bool Binds(ModuleModel module, string name)
    => module.Functions.ContainsKey(name) || module.Classes.ContainsKey(name) || module.Names.Contains(name) || module.Imports.ContainsKey(name);

}

/// <summary>
/// The attributes the modules of the standard library the frontend imports have in CPython 3.14 on
/// linux, win32 and darwin (#2052): Model/Attributes/attributes.txt, which generate.py writes from
/// typeshed's stubs, the CPython that runs it the oracle of linux.
/// </summary>
internal static class ModuleAttributes {

  private static readonly Lazy<Dictionary<string, Dictionary<string, PyPlatforms?>>> _table = new(Load);

  /// <summary>Whether the table lists the attributes of a module.</summary>
  public static bool Lists(string module) => _table.Value.ContainsKey(module);

  /// <summary>The platforms a module has an attribute on; <see cref="PyPlatforms.None"/> for one on no line, <see langword="null"/> where they are not known.</summary>
  public static PyPlatforms? Where(string module, string name) => _table.Value[module].TryGetValue(name, out var where) ? where : PyPlatforms.None;

  private static Dictionary<string, Dictionary<string, PyPlatforms?>> Load() {
    using var stream = typeof(ModuleAttributes).Assembly.GetManifestResourceStream("Polypiler.Core.Frontends.Python.Attributes.attributes.txt")!;
    using var reader = new StreamReader(stream);
    var table = new Dictionary<string, Dictionary<string, PyPlatforms?>>();
    for (var line = reader.ReadLine(); line is not null; line = reader.ReadLine()) {
      if (line.StartsWith('#'))
        continue;

      var fields = line.Split(' ');
      PyPlatforms? where = fields[2] == "?" ? null : fields[2].Aggregate(PyPlatforms.None, (platforms, key) => platforms | key switch {
        'l' => PyPlatforms.Linux,
        'w' => PyPlatforms.Windows,
        _ => PyPlatforms.Darwin
      });
      (table.TryGetValue(fields[0], out var names) ? names : table[fields[0]] = [])[fields[1]] = where;
    }

    return table;
  }

}
