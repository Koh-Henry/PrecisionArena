using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;

namespace PrecisionArena.DevTools;

/// <summary>What the export checks need from one assembly, read as metadata. The file is never loaded or run.</summary>
public sealed record AssemblyFacts(
    string Name,
    IReadOnlyList<string> References,
    IReadOnlyList<string> TypeNames,
    bool OptimizationsDisabled,
    IReadOnlyList<string> ResourcePaths);

public static class AssemblyInspector
{
    /// <summary><c>DebuggingModes.DisableOptimizations</c>.</summary>
    private const int DisableOptimizations = 0x100;

    public static AssemblyFacts Inspect(string path)
    {
        using FileStream stream = File.OpenRead(path);
        using var pe = new PEReader(stream);
        if (!pe.HasMetadata)
        {
            throw new InvalidDataException($"{Path.GetFileName(path)} has no .NET metadata");
        }

        MetadataReader md = pe.GetMetadataReader();
        if (!md.IsAssembly)
        {
            throw new InvalidDataException($"{Path.GetFileName(path)} is not an assembly");
        }

        string name = md.GetString(md.GetAssemblyDefinition().Name);
        var references = md.AssemblyReferences.Select(h => md.GetString(md.GetAssemblyReference(h).Name)).OrderBy(n => n, StringComparer.Ordinal).ToList();
        var types = new List<string>();
        var resources = new SortedSet<string>(StringComparer.Ordinal);
        foreach (TypeDefinitionHandle handle in md.TypeDefinitions)
        {
            TypeDefinition type = md.GetTypeDefinition(handle);
            string ns = md.GetString(type.Namespace);
            string simple = md.GetString(type.Name);
            types.Add(ns.Length == 0 ? simple : ns + "." + simple);
            foreach (CustomAttributeHandle a in type.GetCustomAttributes())
            {
                if (AttributeTypeName(md, md.GetCustomAttribute(a)) == "Godot.ScriptPathAttribute" && SingleString(md, md.GetCustomAttribute(a)) is { } scriptPath)
                {
                    resources.Add(scriptPath);
                }
            }
        }

        foreach (string literal in UserStrings(md))
        {
            if (literal.StartsWith(ExportPaths.ResPrefix, StringComparison.Ordinal))
            {
                resources.Add(literal);
            }
        }

        return new AssemblyFacts(name, references, types, OptimizationsDisabled(md), resources.ToList());
    }

    private static IEnumerable<string> UserStrings(MetadataReader md)
    {
        int size = md.GetHeapSize(HeapIndex.UserString);
        UserStringHandle handle = MetadataTokens.UserStringHandle(1);
        while (!handle.IsNil && MetadataTokens.GetHeapOffset(handle) < size)
        {
            yield return md.GetUserString(handle);
            handle = md.GetNextHandle(handle);
        }
    }

    private static bool OptimizationsDisabled(MetadataReader md)
    {
        foreach (CustomAttributeHandle handle in md.GetAssemblyDefinition().GetCustomAttributes())
        {
            CustomAttribute attribute = md.GetCustomAttribute(handle);
            if (AttributeTypeName(md, attribute) != "System.Diagnostics.DebuggableAttribute")
            {
                continue;
            }

            // Prolog 0x0001, then either (DebuggingModes modes) — 8 bytes with the named-argument count — or
            // (bool isJITTrackingEnabled, bool isJITOptimizerDisabled) — 6 bytes.
            BlobReader blob = md.GetBlobReader(attribute.Value);
            blob.ReadUInt16();
            if (blob.Length >= 8)
            {
                return (blob.ReadInt32() & DisableOptimizations) != 0;
            }

            blob.ReadBoolean();
            return blob.ReadBoolean();
        }

        return false;
    }

    private static string? AttributeTypeName(MetadataReader md, CustomAttribute attribute)
    {
        EntityHandle parent = attribute.Constructor.Kind switch
        {
            HandleKind.MemberReference => md.GetMemberReference((MemberReferenceHandle)attribute.Constructor).Parent,
            HandleKind.MethodDefinition => md.GetMethodDefinition((MethodDefinitionHandle)attribute.Constructor).GetDeclaringType(),
            _ => default,
        };

        return parent.Kind switch
        {
            HandleKind.TypeReference => Full(md, md.GetTypeReference((TypeReferenceHandle)parent).Namespace, md.GetTypeReference((TypeReferenceHandle)parent).Name),
            HandleKind.TypeDefinition => Full(md, md.GetTypeDefinition((TypeDefinitionHandle)parent).Namespace, md.GetTypeDefinition((TypeDefinitionHandle)parent).Name),
            _ => null,
        };
    }

    private static string Full(MetadataReader md, StringHandle ns, StringHandle name) =>
        md.GetString(ns) is { Length: > 0 } n ? n + "." + md.GetString(name) : md.GetString(name);

    /// <summary>The first fixed argument when it is a string, as in <c>[ScriptPath("res://…")]</c>.</summary>
    private static string? SingleString(MetadataReader md, CustomAttribute attribute)
    {
        BlobReader blob = md.GetBlobReader(attribute.Value);
        return blob.Length > 2 && blob.ReadUInt16() == 1 ? blob.ReadSerializedString() : null;
    }
}
