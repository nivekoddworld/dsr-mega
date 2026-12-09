using System.Numerics;
using KilnEditor.Core.Documents;

namespace KilnEditor.Core.Editing;

/// <summary>Renames a bone. Captures the previous name when created.</summary>
public sealed class RenameBoneCommand : IEditCommand
{
    private readonly FlverDocument _document;
    private readonly int _boneIndex;
    private readonly string _oldName;
    private readonly string _newName;

    public RenameBoneCommand(FlverDocument document, int boneIndex, string newName)
    {
        ArgumentNullException.ThrowIfNull(document);
        EditTargets.RequireBone(document, boneIndex);

        _document = document;
        _boneIndex = boneIndex;
        _oldName = document.Bones[boneIndex].Name;
        _newName = newName ?? string.Empty;
    }

    public string Name => $"Rename bone {_boneIndex}";

    public void Apply()
    {
        EditTargets.RequireBone(_document, _boneIndex);
        _document.SetBoneName(_boneIndex, _newName);
    }

    public void Revert()
    {
        EditTargets.RequireBone(_document, _boneIndex);
        _document.SetBoneName(_boneIndex, _oldName);
    }
}

/// <summary>Sets a bone's local translation. Captures the previous translation when created.</summary>
public sealed class SetBoneTranslationCommand : IEditCommand
{
    private readonly FlverDocument _document;
    private readonly int _boneIndex;
    private readonly Vector3 _oldTranslation;
    private readonly Vector3 _newTranslation;

    public SetBoneTranslationCommand(FlverDocument document, int boneIndex, Vector3 translation)
    {
        ArgumentNullException.ThrowIfNull(document);
        EditTargets.RequireBone(document, boneIndex);

        _document = document;
        _boneIndex = boneIndex;
        _oldTranslation = document.Bones[boneIndex].Translation;
        _newTranslation = translation;
    }

    public string Name => $"Move bone {_boneIndex}";

    public void Apply()
    {
        EditTargets.RequireBone(_document, _boneIndex);
        _document.SetBoneTranslation(_boneIndex, _newTranslation);
    }

    public void Revert()
    {
        EditTargets.RequireBone(_document, _boneIndex);
        _document.SetBoneTranslation(_boneIndex, _oldTranslation);
    }
}

/// <summary>Sets a bone's local rotation. Captures the previous rotation when created.</summary>
public sealed class SetBoneRotationCommand : IEditCommand
{
    private readonly FlverDocument _document;
    private readonly int _boneIndex;
    private readonly Vector3 _oldRotation;
    private readonly Vector3 _newRotation;

    public SetBoneRotationCommand(FlverDocument document, int boneIndex, Vector3 rotation)
    {
        ArgumentNullException.ThrowIfNull(document);
        EditTargets.RequireBone(document, boneIndex);

        _document = document;
        _boneIndex = boneIndex;
        _oldRotation = document.Bones[boneIndex].Rotation;
        _newRotation = rotation;
    }

    public string Name => $"Rotate bone {_boneIndex}";

    public void Apply()
    {
        EditTargets.RequireBone(_document, _boneIndex);
        _document.SetBoneRotation(_boneIndex, _newRotation);
    }

    public void Revert()
    {
        EditTargets.RequireBone(_document, _boneIndex);
        _document.SetBoneRotation(_boneIndex, _oldRotation);
    }
}

/// <summary>Sets a bone's local scale. Captures the previous scale when created.</summary>
public sealed class SetBoneScaleCommand : IEditCommand
{
    private readonly FlverDocument _document;
    private readonly int _boneIndex;
    private readonly Vector3 _oldScale;
    private readonly Vector3 _newScale;

    public SetBoneScaleCommand(FlverDocument document, int boneIndex, Vector3 scale)
    {
        ArgumentNullException.ThrowIfNull(document);
        EditTargets.RequireBone(document, boneIndex);

        _document = document;
        _boneIndex = boneIndex;
        _oldScale = document.Bones[boneIndex].Scale;
        _newScale = scale;
    }

    public string Name => $"Scale bone {_boneIndex}";

    public void Apply()
    {
        EditTargets.RequireBone(_document, _boneIndex);
        _document.SetBoneScale(_boneIndex, _newScale);
    }

    public void Revert()
    {
        EditTargets.RequireBone(_document, _boneIndex);
        _document.SetBoneScale(_boneIndex, _oldScale);
    }
}

/// <summary>
/// Reparents a bone (-1 detaches it). Rejects an out-of-range parent, the bone itself and any
/// assignment that would create a parent cycle. Captures the previous parent when created.
/// </summary>
public sealed class SetBoneParentCommand : IEditCommand
{
    private readonly FlverDocument _document;
    private readonly int _boneIndex;
    private readonly int _oldParentIndex;
    private readonly int _newParentIndex;

    public SetBoneParentCommand(FlverDocument document, int boneIndex, int parentIndex)
    {
        ArgumentNullException.ThrowIfNull(document);
        EditTargets.RequireBoneParent(document, boneIndex, parentIndex);

        _document = document;
        _boneIndex = boneIndex;
        _oldParentIndex = document.Bones[boneIndex].ParentIndex;
        _newParentIndex = parentIndex;
    }

    public string Name => _newParentIndex == -1
        ? $"Detach bone {_boneIndex} from parent"
        : $"Parent bone {_boneIndex} to {_newParentIndex}";

    public void Apply()
    {
        EditTargets.RequireBoneParent(_document, _boneIndex, _newParentIndex);
        _document.SetBoneParent(_boneIndex, _newParentIndex);
    }

    public void Revert()
    {
        EditTargets.RequireBoneParent(_document, _boneIndex, _oldParentIndex);
        _document.SetBoneParent(_boneIndex, _oldParentIndex);
    }
}
