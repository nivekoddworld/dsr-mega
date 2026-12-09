using KilnEditor.Core.Documents;

namespace KilnEditor.Core.Editing;

/// <summary>
/// Renames a mesh. FLVER meshes have no name of their own, so a mesh is shown by its material's
/// name; this renames that material (the document's <c>RenameMesh</c> semantics).
/// </summary>
/// <remarks>
/// Meshes that share the material are renamed with it; that is inherent to FLVER naming.
/// The material index and previous name are read from the mesh on the first <see cref="Apply"/>,
/// so the command stays correct if the mesh list changed since it was created.
/// </remarks>
public sealed class RenameMeshCommand : IEditCommand
{
    private readonly FlverDocument _document;
    private readonly int _meshIndex;
    private readonly string _newName;
    private int _materialIndex = -1;
    private string? _oldName;

    public RenameMeshCommand(FlverDocument document, int meshIndex, string newName)
    {
        ArgumentNullException.ThrowIfNull(document);
        EditTargets.RequireMesh(document, meshIndex);
        RequireMeshMaterial(document, meshIndex);

        _document = document;
        _meshIndex = meshIndex;
        _newName = newName ?? string.Empty;
    }

    public string Name => $"Rename mesh {_meshIndex}";

    public void Apply()
    {
        EditTargets.RequireMesh(_document, _meshIndex);
        if (_materialIndex < 0)
        {
            RequireMeshMaterial(_document, _meshIndex);
            _materialIndex = _document.Meshes[_meshIndex].MaterialIndex;
            _oldName = _document.Materials[_materialIndex].Name;
        }

        EditTargets.RequireMaterial(_document, _materialIndex);
        _document.SetMaterialName(_materialIndex, _newName);
    }

    public void Revert()
    {
        if (_materialIndex < 0 || _oldName is null)
            throw new InvalidOperationException("Rename mesh was reverted before it was applied.");

        EditTargets.RequireMaterial(_document, _materialIndex);
        _document.SetMaterialName(_materialIndex, _oldName);
    }

    private static void RequireMeshMaterial(FlverDocument document, int meshIndex)
    {
        var mesh = document.Meshes[meshIndex];
        if (mesh.MaterialIndex < 0 || mesh.MaterialIndex >= document.Materials.Count)
        {
            throw new InvalidOperationException(
                $"Mesh {meshIndex} does not reference a valid material (material index {mesh.MaterialIndex}), so it has no name to rename.");
        }
    }
}

/// <summary>
/// Deletes a mesh. The mesh is captured immediately before the first <see cref="Apply"/> deletes
/// it and is re-inserted at its original index on <see cref="Revert"/>, so undo restores both the
/// mesh object and its position.
/// </summary>
public sealed class DeleteMeshCommand : IEditCommand
{
    private readonly FlverDocument _document;
    private readonly int _meshIndex;
    private readonly string _meshName;
    private object? _capturedMesh;

    public DeleteMeshCommand(FlverDocument document, int meshIndex)
    {
        ArgumentNullException.ThrowIfNull(document);
        EditTargets.RequireMesh(document, meshIndex);

        _document = document;
        _meshIndex = meshIndex;
        _meshName = document.Meshes[meshIndex].Name;
    }

    public string Name => $"Delete mesh {_meshIndex} (\"{_meshName}\")";

    public void Apply()
    {
        EditTargets.RequireMesh(_document, _meshIndex);
        _capturedMesh ??= _document.CaptureMesh(_meshIndex);
        _document.DeleteMesh(_meshIndex);
    }

    public void Revert()
    {
        if (_capturedMesh is null)
            throw new InvalidOperationException("Delete mesh was reverted before it was applied.");

        _document.InsertMesh(_capturedMesh, _meshIndex);
    }
}

/// <summary>
/// Moves a mesh to another position in the mesh list. <see cref="Revert"/> moves it back from
/// the target position to the original one, which restores the exact previous order.
/// </summary>
public sealed class MoveMeshCommand : IEditCommand
{
    private readonly FlverDocument _document;
    private readonly int _fromIndex;
    private readonly int _toIndex;
    private readonly string _meshName;

    public MoveMeshCommand(FlverDocument document, int meshIndex, int newIndex)
    {
        ArgumentNullException.ThrowIfNull(document);
        EditTargets.RequireMesh(document, meshIndex);
        if (newIndex < 0 || newIndex >= document.Meshes.Count)
        {
            throw new ArgumentOutOfRangeException(
                nameof(newIndex),
                newIndex,
                $"Target mesh index {newIndex} is out of range: the document has {document.Meshes.Count} mesh(es).");
        }

        _document = document;
        _fromIndex = meshIndex;
        _toIndex = newIndex;
        _meshName = document.Meshes[meshIndex].Name;
    }

    public string Name => _fromIndex == _toIndex
        ? $"Move mesh {_fromIndex} (\"{_meshName}\")"
        : $"Move mesh {_fromIndex} to {_toIndex} (\"{_meshName}\")";

    public void Apply()
    {
        EditTargets.RequireMesh(_document, _fromIndex);
        EditTargets.RequireMesh(_document, _toIndex);
        _document.MoveMesh(_fromIndex, _toIndex);
    }

    public void Revert()
    {
        EditTargets.RequireMesh(_document, _toIndex);
        EditTargets.RequireMesh(_document, _fromIndex);
        _document.MoveMesh(_toIndex, _fromIndex);
    }
}

/// <summary>
/// Points a mesh at another material (and therefore at that material's name, MTD and textures).
/// </summary>
public sealed class SetMeshMaterialCommand : IEditCommand
{
    private readonly FlverDocument _document;
    private readonly int _meshIndex;
    private readonly int _oldMaterialIndex;
    private readonly int _newMaterialIndex;

    public SetMeshMaterialCommand(FlverDocument document, int meshIndex, int materialIndex)
    {
        ArgumentNullException.ThrowIfNull(document);
        EditTargets.RequireMesh(document, meshIndex);
        EditTargets.RequireMaterial(document, materialIndex);

        _document = document;
        _meshIndex = meshIndex;
        _oldMaterialIndex = document.Meshes[meshIndex].MaterialIndex;
        _newMaterialIndex = materialIndex;
    }

    public string Name => $"Change mesh {_meshIndex} material to {_newMaterialIndex}";

    public void Apply()
    {
        EditTargets.RequireMesh(_document, _meshIndex);
        EditTargets.RequireMaterial(_document, _newMaterialIndex);
        _document.SetMeshMaterial(_meshIndex, _newMaterialIndex);
    }

    public void Revert()
    {
        EditTargets.RequireMesh(_document, _meshIndex);
        EditTargets.RequireMaterial(_document, _oldMaterialIndex);
        _document.SetMeshMaterial(_meshIndex, _oldMaterialIndex);
    }
}
