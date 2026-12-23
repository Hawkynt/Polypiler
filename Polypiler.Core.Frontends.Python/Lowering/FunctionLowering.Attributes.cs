using Polypiler.Core.Frontends.Python.Ast;
using Polypiler.Core.Frontends.Python.Model;
using Polypiler.Core.IR;
using static Polypiler.Core.Frontends.Python.Lowering.Ir;

namespace Polypiler.Core.Frontends.Python.Lowering;

/// <summary>
/// <c>hasattr</c> and <c>getattr</c> of a module by a constant name (#2052), answered as CPython 3.14
/// answers them: of a module of the import by what it binds, of one of the standard library by the
/// platforms CPython has the attribute on. An answer that depends on the platform is the test of the
/// host's platform where the program runs, never one made where it is translated.
/// </summary>
internal sealed partial class FunctionLowering {

  private (IrExpr, PyType) ModuleAttribute(PyNode call, string name) {
    // The subset check refused every other call of hasattr and getattr.
    var test = AttributeTest.Of(call, this._module, this.Scope.Resolve)!;
    if (test.Where is not { } where)
      throw this.Unsupported(call, $"{this.Quote(call)}, which CPython answers by how it was built or run,");

    if (this._module.Imports[call.Nodes("args")[0].Text("id")!].User is null && this._context.Options.Version != PythonFrontend.LatestVersion)
      throw this.Unsupported(call, $"{this.Quote(call)} for Python 3.{this._context.Options.Version}, whose modules are known as those of 3.{PythonFrontend.LatestVersion}");

    if (name == "hasattr")
      return (where switch {
        PyPlatforms.All => Bool(true),
        PyPlatforms.None => Bool(false),
        _ => this.Effect(this.Helpers.SysPlatformIs(where))
      }, PyType.Bool);

    if (test.Default is { } fallback && !fallback.Is("Constant"))
      throw this.Unsupported(fallback, $"the default {this.Quote(fallback)} of {this.Quote(call)}, which is no constant,");

    return where switch {
      PyPlatforms.All => this.Lower(test.Read(call)),
      PyPlatforms.None when test.Default is { } absent => this.Lower(absent),
      PyPlatforms.None => throw this.Unsupported(call, $"{this.Quote(call)}, which raises AttributeError,"),
      // No attribute the subset reads off a module is on some platforms only: its read would be refused anyway.
      _ => throw this.Unsupported(call, $"{this.Quote(call)} of an attribute only some platforms have")
    };
  }

}
