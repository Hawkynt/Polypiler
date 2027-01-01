using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;

namespace Polypiler.Tests.Acceptance.Support.Msil;

/// <summary>A try region of a hand-assembled method: a catch of <c>System.Exception</c> or a finally, by IL offsets.</summary>
/// <param name="Kind"><see cref="ExceptionRegionKind.Catch"/> or <see cref="ExceptionRegionKind.Finally"/>.</param>
/// <param name="TryOffset">Where the protected block starts.</param>
/// <param name="TryLength">How long it is.</param>
/// <param name="HandlerOffset">Where the handler starts.</param>
/// <param name="HandlerLength">How long it is.</param>
public sealed record HandRegion(ExceptionRegionKind Kind, int TryOffset, int TryLength, int HandlerOffset, int HandlerLength);

/// <summary>
/// A static method of raw IL: its name, result and parameter types as primitive type codes
/// (<see cref="PrimitiveTypeCode.Void"/> for no result), the bytes of its body, its <c>maxstack</c>, its
/// locals and its exception regions.
/// </summary>
public sealed record HandMethod(string Name, PrimitiveTypeCode Result, IReadOnlyList<PrimitiveTypeCode> Parameters, byte[] Il, int MaxStack = 8,
  IReadOnlyList<PrimitiveTypeCode>? Locals = null, IReadOnlyList<HandRegion>? Regions = null);

/// <summary>
/// Builds a one-type class library around one method of raw IL (#867), for IL shapes the C# compiler
/// never emits: the assembly <c>Hand</c> with the type <c>Hand.T</c>, written by
/// <c>System.Reflection.Metadata</c> (ECMA-335 Partition II) without any check of the IL itself, so that
/// <c>ilverify</c> and the CLR see exactly the bytes given.
/// </summary>
public static class MsilHandAssembler {

  /// <summary>Assembles the method into a PE image.</summary>
  /// <param name="method">The method.</param>
  /// <returns>The bytes of the assembly.</returns>
  public static byte[] Assemble(HandMethod method) {
    ArgumentNullException.ThrowIfNull(method);
    var metadata = new MetadataBuilder();
    var il = new BlobBuilder();
    var bodies = new MethodBodyStreamEncoder(il);

    var mscorlibName = typeof(object).Assembly.GetName();
    var runtime = metadata.AddAssemblyReference(metadata.GetOrAddString("System.Runtime"), new Version(mscorlibName.Version!.Major, 0, 0, 0), default,
      metadata.GetOrAddBlob(new byte[] { 0xb0, 0x3f, 0x5f, 0x7f, 0x11, 0xd5, 0x0a, 0x3a }), default, default);
    var objectType = metadata.AddTypeReference(runtime, metadata.GetOrAddString("System"), metadata.GetOrAddString("Object"));
    var exceptionType = metadata.AddTypeReference(runtime, metadata.GetOrAddString("System"), metadata.GetOrAddString("Exception"));

    metadata.AddAssembly(metadata.GetOrAddString("Hand"), new Version(1, 0, 0, 0), default, default, default, AssemblyHashAlgorithm.Sha1);
    metadata.AddModule(0, metadata.GetOrAddString("Hand.dll"), metadata.GetOrAddGuid(new Guid("8b0e3f2a-6d1c-4f7e-9a51-2c4d6e8f0a13")), default, default);

    var signature = new BlobBuilder();
    new BlobEncoder(signature).MethodSignature().Parameters(method.Parameters.Count,
      returnType => {
        if (method.Result == PrimitiveTypeCode.Void)
          returnType.Void();
        else
          returnType.Type().PrimitiveType(method.Result);
      },
      parameters => {
        foreach (var parameter in method.Parameters)
          parameters.AddParameter().Type().PrimitiveType(parameter);
      });

    var localSignature = default(StandaloneSignatureHandle);
    if (method.Locals is { Count: > 0 } locals) {
      var blob = new BlobBuilder();
      var encoder = new BlobEncoder(blob).LocalVariableSignature(locals.Count);
      foreach (var local in locals)
        encoder.AddVariable().Type().PrimitiveType(local);
      localSignature = metadata.AddStandaloneSignature(metadata.GetOrAddBlob(blob));
    }

    var regions = method.Regions ?? [];
    var body = bodies.AddMethodBody(method.Il.Length, method.MaxStack, regions.Count, regions.Any(region => region.TryOffset > ushort.MaxValue || region.TryLength > byte.MaxValue || region.HandlerLength > byte.MaxValue),
      localSignature, MethodBodyAttributes.InitLocals);
    new BlobWriter(body.Instructions).WriteBytes(method.Il);
    foreach (var region in regions)
      if (region.Kind == ExceptionRegionKind.Finally)
        body.ExceptionRegions.AddFinally(region.TryOffset, region.TryLength, region.HandlerOffset, region.HandlerLength);
      else
        body.ExceptionRegions.AddCatch(region.TryOffset, region.TryLength, region.HandlerOffset, region.HandlerLength, exceptionType);

    var parameterHandle = MetadataTokens.ParameterHandle(1);
    for (var index = 0; index < method.Parameters.Count; ++index)
      _ = metadata.AddParameter(ParameterAttributes.None, metadata.GetOrAddString("p" + index), index + 1);

    var methodHandle = metadata.AddMethodDefinition(MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.HideBySig, MethodImplAttributes.IL,
      metadata.GetOrAddString(method.Name), metadata.GetOrAddBlob(signature), body.Offset, method.Parameters.Count > 0 ? parameterHandle : default);

    _ = metadata.AddTypeDefinition(default, default, metadata.GetOrAddString("<Module>"), default, MetadataTokens.FieldDefinitionHandle(1), methodHandle);
    _ = metadata.AddTypeDefinition(TypeAttributes.Public | TypeAttributes.Abstract | TypeAttributes.Sealed | TypeAttributes.Class | TypeAttributes.BeforeFieldInit,
      metadata.GetOrAddString("Hand"), metadata.GetOrAddString("T"), objectType, MetadataTokens.FieldDefinitionHandle(1), methodHandle);

    var image = new BlobBuilder();
    new ManagedPEBuilder(new PEHeaderBuilder(imageCharacteristics: Characteristics.Dll | Characteristics.ExecutableImage), new MetadataRootBuilder(metadata), il,
      flags: CorFlags.ILOnly, deterministicIdProvider: content => new BlobContentId(new Guid("0d6c1b5e-3f2a-4e8d-9b07-61a4c2e5f8d9"), 0x5eed)).Serialize(image);
    return image.ToArray();
  }

}
