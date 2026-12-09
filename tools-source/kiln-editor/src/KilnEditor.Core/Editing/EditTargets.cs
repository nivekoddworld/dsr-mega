using KilnEditor.Core.Documents;

namespace KilnEditor.Core.Editing;

/// <summary>
/// Target validation shared by the edit commands. Every check throws an exception that names
/// the target and the size of the collection, so an out-of-date index reported by the UI is
/// obvious instead of surfacing as a generic index error deep in a mutator.
/// </summary>
internal static class EditTargets
{
    public static void RequireMesh(FlverDocument document, int meshIndex)
    {
        if (meshIndex < 0 || meshIndex >= document.Meshes.Count)
        {
            throw new ArgumentOutOfRangeException(
                nameof(meshIndex),
                meshIndex,
                $"Mesh index {meshIndex} is out of range: the document has {document.Meshes.Count} mesh(es).");
        }
    }

    public static void RequireMaterial(FlverDocument document, int materialIndex)
    {
        if (materialIndex < 0 || materialIndex >= document.Materials.Count)
        {
            throw new ArgumentOutOfRangeException(
                nameof(materialIndex),
                materialIndex,
                $"Material index {materialIndex} is out of range: the document has {document.Materials.Count} material(s).");
        }
    }

    public static void RequireMaterialTexture(FlverDocument document, int materialIndex, int textureIndex)
    {
        RequireMaterial(document, materialIndex);
        var material = document.Materials[materialIndex];
        if (textureIndex < 0 || textureIndex >= material.Textures.Count)
        {
            throw new ArgumentOutOfRangeException(
                nameof(textureIndex),
                textureIndex,
                $"Texture index {textureIndex} is out of range: material {materialIndex} (\"{material.Name}\") has {material.Textures.Count} texture slot(s).");
        }
    }

    public static void RequireBone(FlverDocument document, int boneIndex)
    {
        if (boneIndex < 0 || boneIndex >= document.Bones.Count)
        {
            throw new ArgumentOutOfRangeException(
                nameof(boneIndex),
                boneIndex,
                $"Bone index {boneIndex} is out of range: the document has {document.Bones.Count} bone(s).");
        }
    }

    public static void RequireDummy(FlverDocument document, int dummyIndex)
    {
        if (dummyIndex < 0 || dummyIndex >= document.Dummies.Count)
        {
            throw new ArgumentOutOfRangeException(
                nameof(dummyIndex),
                dummyIndex,
                $"Dummy index {dummyIndex} is out of range: the document has {document.Dummies.Count} dummy point(s).");
        }
    }

    /// <summary>Validates a bone parent assignment: in range, not the bone itself, and no cycle.</summary>
    public static void RequireBoneParent(FlverDocument document, int boneIndex, int parentIndex)
    {
        RequireBone(document, boneIndex);
        if (parentIndex == -1)
            return;

        RequireBone(document, parentIndex);
        if (parentIndex == boneIndex)
            throw new ArgumentException($"Bone {boneIndex} (\"{document.Bones[boneIndex].Name}\") cannot be its own parent.", nameof(parentIndex));

        // Walk up from the proposed parent; reaching the edited bone would create a cycle.
        var bones = document.Bones;
        var cursor = parentIndex;
        for (var depth = 0; cursor != -1 && depth <= bones.Count; depth++)
        {
            if (cursor == boneIndex)
            {
                throw new ArgumentException(
                    $"Setting bone {boneIndex} (\"{bones[boneIndex].Name}\") to parent {parentIndex} (\"{bones[parentIndex].Name}\") would create a parent cycle.",
                    nameof(parentIndex));
            }

            cursor = cursor >= 0 && cursor < bones.Count ? bones[cursor].ParentIndex : -1;
        }
    }

    public static void RequireReferenceId(int referenceId)
    {
        if (referenceId < short.MinValue || referenceId > short.MaxValue)
        {
            throw new ArgumentOutOfRangeException(
                nameof(referenceId),
                referenceId,
                $"Dummy reference id must fit in a signed 16-bit value ({short.MinValue}..{short.MaxValue}).");
        }
    }
}
