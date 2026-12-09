using System.Numerics;
using KilnEditor.Core.Documents;

namespace KilnEditor.Core.Editing;

/// <summary>Moves a dummy point. Captures the previous position when created.</summary>
public sealed class SetDummyPositionCommand : IEditCommand
{
    private readonly FlverDocument _document;
    private readonly int _dummyIndex;
    private readonly Vector3 _oldPosition;
    private readonly Vector3 _newPosition;

    public SetDummyPositionCommand(FlverDocument document, int dummyIndex, Vector3 position)
    {
        ArgumentNullException.ThrowIfNull(document);
        EditTargets.RequireDummy(document, dummyIndex);

        _document = document;
        _dummyIndex = dummyIndex;
        _oldPosition = document.Dummies[dummyIndex].Position;
        _newPosition = position;
    }

    public string Name => $"Move dummy {_dummyIndex}";

    public void Apply()
    {
        EditTargets.RequireDummy(_document, _dummyIndex);
        _document.SetDummyPosition(_dummyIndex, _newPosition);
    }

    public void Revert()
    {
        EditTargets.RequireDummy(_document, _dummyIndex);
        _document.SetDummyPosition(_dummyIndex, _oldPosition);
    }
}

/// <summary>Sets a dummy point's forward direction. Captures the previous value when created.</summary>
public sealed class SetDummyForwardCommand : IEditCommand
{
    private readonly FlverDocument _document;
    private readonly int _dummyIndex;
    private readonly Vector3 _oldForward;
    private readonly Vector3 _newForward;

    public SetDummyForwardCommand(FlverDocument document, int dummyIndex, Vector3 forward)
    {
        ArgumentNullException.ThrowIfNull(document);
        EditTargets.RequireDummy(document, dummyIndex);

        _document = document;
        _dummyIndex = dummyIndex;
        _oldForward = document.Dummies[dummyIndex].Forward;
        _newForward = forward;
    }

    public string Name => $"Set dummy {_dummyIndex} forward";

    public void Apply()
    {
        EditTargets.RequireDummy(_document, _dummyIndex);
        _document.SetDummyForward(_dummyIndex, _newForward);
    }

    public void Revert()
    {
        EditTargets.RequireDummy(_document, _dummyIndex);
        _document.SetDummyForward(_dummyIndex, _oldForward);
    }
}

/// <summary>Sets a dummy point's upward direction. Captures the previous value when created.</summary>
public sealed class SetDummyUpwardCommand : IEditCommand
{
    private readonly FlverDocument _document;
    private readonly int _dummyIndex;
    private readonly Vector3 _oldUpward;
    private readonly Vector3 _newUpward;

    public SetDummyUpwardCommand(FlverDocument document, int dummyIndex, Vector3 upward)
    {
        ArgumentNullException.ThrowIfNull(document);
        EditTargets.RequireDummy(document, dummyIndex);

        _document = document;
        _dummyIndex = dummyIndex;
        _oldUpward = document.Dummies[dummyIndex].Upward;
        _newUpward = upward;
    }

    public string Name => $"Set dummy {_dummyIndex} upward";

    public void Apply()
    {
        EditTargets.RequireDummy(_document, _dummyIndex);
        _document.SetDummyUpward(_dummyIndex, _newUpward);
    }

    public void Revert()
    {
        EditTargets.RequireDummy(_document, _dummyIndex);
        _document.SetDummyUpward(_dummyIndex, _oldUpward);
    }
}

/// <summary>
/// Sets a dummy point's reference id (the dummy type). Rejects values that do not fit the
/// signed 16-bit field. Captures the previous value when created.
/// </summary>
public sealed class SetDummyReferenceIdCommand : IEditCommand
{
    private readonly FlverDocument _document;
    private readonly int _dummyIndex;
    private readonly int _oldReferenceId;
    private readonly int _newReferenceId;

    public SetDummyReferenceIdCommand(FlverDocument document, int dummyIndex, int referenceId)
    {
        ArgumentNullException.ThrowIfNull(document);
        EditTargets.RequireDummy(document, dummyIndex);
        EditTargets.RequireReferenceId(referenceId);

        _document = document;
        _dummyIndex = dummyIndex;
        _oldReferenceId = document.Dummies[dummyIndex].ReferenceId;
        _newReferenceId = referenceId;
    }

    public string Name => $"Set dummy {_dummyIndex} reference id to {_newReferenceId}";

    public void Apply()
    {
        EditTargets.RequireDummy(_document, _dummyIndex);
        _document.SetDummyReferenceId(_dummyIndex, _newReferenceId);
    }

    public void Revert()
    {
        EditTargets.RequireDummy(_document, _dummyIndex);
        _document.SetDummyReferenceId(_dummyIndex, _oldReferenceId);
    }
}

/// <summary>
/// Sets a dummy point's parent bone (-1 detaches it). Captures the previous parent when created.
/// </summary>
public sealed class SetDummyParentBoneCommand : IEditCommand
{
    private readonly FlverDocument _document;
    private readonly int _dummyIndex;
    private readonly int _oldParentBoneIndex;
    private readonly int _newParentBoneIndex;

    public SetDummyParentBoneCommand(FlverDocument document, int dummyIndex, int parentBoneIndex)
    {
        ArgumentNullException.ThrowIfNull(document);
        EditTargets.RequireDummy(document, dummyIndex);
        if (parentBoneIndex != -1)
            EditTargets.RequireBone(document, parentBoneIndex);

        _document = document;
        _dummyIndex = dummyIndex;
        _oldParentBoneIndex = document.Dummies[dummyIndex].ParentBoneIndex;
        _newParentBoneIndex = parentBoneIndex;
    }

    public string Name => _newParentBoneIndex == -1
        ? $"Detach dummy {_dummyIndex} from bone"
        : $"Parent dummy {_dummyIndex} to bone {_newParentBoneIndex}";

    public void Apply()
    {
        EditTargets.RequireDummy(_document, _dummyIndex);
        if (_newParentBoneIndex != -1)
            EditTargets.RequireBone(_document, _newParentBoneIndex);
        _document.SetDummyParentBone(_dummyIndex, _newParentBoneIndex);
    }

    public void Revert()
    {
        EditTargets.RequireDummy(_document, _dummyIndex);
        if (_oldParentBoneIndex != -1)
            EditTargets.RequireBone(_document, _oldParentBoneIndex);
        _document.SetDummyParentBone(_dummyIndex, _oldParentBoneIndex);
    }
}
