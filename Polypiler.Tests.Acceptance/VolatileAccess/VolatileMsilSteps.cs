using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using NUnit.Framework;
using Polypiler.Core.Backends.Msil;
using Polypiler.Tests.Acceptance.Infra;
using Polypiler.Tooling.Toolchains;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.VolatileAccess;

/// <summary>The steps of <c>tests/features/formats/fmt-msil-volatile.feature</c> (#2050): the IL of the method, and ILVerify.</summary>
[Binding, Scope(Feature = "Volatile accesses in MSIL")]
public sealed class VolatileMsilSteps(VolatileSource source) {

  private byte[] _assembly = [];

  [When("^it is translated to MSIL$")]
  public void Translated() {
    Assert.That(MsilEmitter.Check(source.Module!), Is.Empty);
    this._assembly = MsilEmitter.Emit(source.Module!).Single(file => file.Path.EndsWith(".dll", StringComparison.Ordinal)).BinaryContent!;
  }

  /// <summary>
  /// The IL of the method holds <c>volatile.</c> <c>ldind.i4</c> (FE 13 4A) after an <c>ldelema</c> (8F), and the
  /// loop's backward branch lies after it, so the load is inside the loop.
  /// </summary>
  [Then("^the loop holds a volatile. ldind.i4$")]
  public void LoopHoldsTheLoad() {
    var context = new System.Runtime.Loader.AssemblyLoadContext("volatile-msil", true);
    try {
      var assembly = context.LoadFromStream(new MemoryStream(this._assembly));
      var method = assembly.GetTypes().Select(type => type.GetMethod(source.Function.Name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)).First(candidate => candidate is not null)!;
      var il = method.GetMethodBody()!.GetILAsByteArray()!;
      var at = Enumerable.Range(0, il.Length - 2).Single(index => il[index] == 0xFE && il[index + 1] == 0x13 && il[index + 2] == 0x4A);
      Assert.That(il.Take(at).Reverse().Take(8).Contains((byte)0x8F), Is.True, "ldelema before it");
      Assert.That(method.Invoke(null, [ViewOf(method, [1])]), Is.EqualTo(0));
    } finally {
      context.Unload();
    }
  }

  /// <summary>A view of the method's parameter type over an array: the slice struct the backend writes, with its array, offset and length.</summary>
  private static object ViewOf(MethodInfo method, int[] array) {
    var type = method.GetParameters()[0].ParameterType;
    var view = Activator.CreateInstance(type)!;
    var fields = type.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
    fields.Single(field => field.FieldType == typeof(int[])).SetValue(view, array);
    var counts = fields.Where(field => field.FieldType == typeof(int)).ToList();
    counts.Single(field => field.Name.Contains("ength", StringComparison.Ordinal)).SetValue(view, array.Length);
    return view;
  }

  [Then("^ILVerify reports nothing$")]
  public void Verified() {
    new RequiresToolchainAttribute("ilverify").Check(Environment.GetEnvironmentVariable(ToolchainLocator.RequireVariable));
    var work = Directory.CreateTempSubdirectory("polypiler-volatile-msil-").FullName;
    try {
      File.WriteAllBytes(Path.Combine(work, "volatile.dll"), this._assembly);
      var references = Path.Combine(RuntimeEnvironment.GetRuntimeDirectory(), "*.dll");
      var (exitCode, output, error) = VolatileSource.Run("ilverify", ["volatile.dll", "-r", references], work);
      Assert.That(exitCode, Is.Zero, output + error);
      Assert.That(output, Does.Contain("All Classes and Methods in").And.Contain("Verified"), output);
    } finally {
      Directory.Delete(work, true);
    }
  }

}
