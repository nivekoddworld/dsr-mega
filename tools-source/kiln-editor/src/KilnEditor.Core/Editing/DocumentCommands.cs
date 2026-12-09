using System.Numerics;
using KilnEditor.Core.Documents;

namespace KilnEditor.Core.Editing;

/// <summary>
/// Concise factory methods for every v1 edit. Each returns an <see cref="IEditCommand"/> that has
/// already captured the value it will restore, so the caller only needs
/// <c>history.Execute(DocumentCommands.X(...))</c>.
/// </summary>
/// <example>
/// <code>
/// history.Execute(DocumentCommands.RenameMaterial(document, 0, "Body"));
/// history.Execute(DocumentCommands.SetBoneTranslation(document, 3, new Vector3(0, 1, 0)));
/// </code>
/// </example>
public static class DocumentCommands
{
    // ----- Mesh -----------------------------------------------------------------

    /// <summary>Renames the material a mesh uses (FLVER meshes are named by their material).</summary>
    public static IEditCommand RenameMesh(FlverDocument document, int meshIndex, string newName) =>
        new RenameMeshCommand(document, meshIndex, newName);

    public static IEditCommand DeleteMesh(FlverDocument document, int meshIndex) =>
        new DeleteMeshCommand(document, meshIndex);

    /// <summary>Moves a mesh to a new index in the mesh list.</summary>
    public static IEditCommand MoveMesh(FlverDocument document, int meshIndex, int newIndex) =>
        new MoveMeshCommand(document, meshIndex, newIndex);

    public static IEditCommand SetMeshMaterial(FlverDocument document, int meshIndex, int materialIndex) =>
        new SetMeshMaterialCommand(document, meshIndex, materialIndex);

    // ----- Material -------------------------------------------------------------

    public static IEditCommand RenameMaterial(FlverDocument document, int materialIndex, string newName) =>
        new RenameMaterialCommand(document, materialIndex, newName);

    public static IEditCommand SetMaterialMtd(FlverDocument document, int materialIndex, string mtd) =>
        new SetMaterialMtdCommand(document, materialIndex, mtd);

    public static IEditCommand SetMaterialTexturePath(
        FlverDocument document, int materialIndex, int textureIndex, string path) =>
        new SetMaterialTexturePathCommand(document, materialIndex, textureIndex, path);

    public static IEditCommand SetMaterialTextureType(
        FlverDocument document, int materialIndex, int textureIndex, string type) =>
        new SetMaterialTextureTypeCommand(document, materialIndex, textureIndex, type);

    // ----- Bone -----------------------------------------------------------------

    public static IEditCommand RenameBone(FlverDocument document, int boneIndex, string newName) =>
        new RenameBoneCommand(document, boneIndex, newName);

    public static IEditCommand SetBoneTranslation(FlverDocument document, int boneIndex, Vector3 translation) =>
        new SetBoneTranslationCommand(document, boneIndex, translation);

    public static IEditCommand SetBoneRotation(FlverDocument document, int boneIndex, Vector3 rotation) =>
        new SetBoneRotationCommand(document, boneIndex, rotation);

    public static IEditCommand SetBoneScale(FlverDocument document, int boneIndex, Vector3 scale) =>
        new SetBoneScaleCommand(document, boneIndex, scale);

    /// <summary>Reparents a bone; pass -1 to detach it.</summary>
    public static IEditCommand SetBoneParent(FlverDocument document, int boneIndex, int parentIndex) =>
        new SetBoneParentCommand(document, boneIndex, parentIndex);

    // ----- Dummy ----------------------------------------------------------------

    public static IEditCommand SetDummyPosition(FlverDocument document, int dummyIndex, Vector3 position) =>
        new SetDummyPositionCommand(document, dummyIndex, position);

    public static IEditCommand SetDummyForward(FlverDocument document, int dummyIndex, Vector3 forward) =>
        new SetDummyForwardCommand(document, dummyIndex, forward);

    public static IEditCommand SetDummyUpward(FlverDocument document, int dummyIndex, Vector3 upward) =>
        new SetDummyUpwardCommand(document, dummyIndex, upward);

    public static IEditCommand SetDummyReferenceId(FlverDocument document, int dummyIndex, int referenceId) =>
        new SetDummyReferenceIdCommand(document, dummyIndex, referenceId);

    /// <summary>Sets a dummy point's parent bone; pass -1 to detach it.</summary>
    public static IEditCommand SetDummyParentBone(FlverDocument document, int dummyIndex, int parentBoneIndex) =>
        new SetDummyParentBoneCommand(document, dummyIndex, parentBoneIndex);
}
