using System;
using System.Collections.Generic;
using System.Numerics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KilnEditor.Core.Editing;

namespace KilnEditor.ViewModels;

/// <summary>Editable inspector for one dummy point: position/orientation, reference id and parent bone.</summary>
public sealed partial class DummyInspectorViewModel : InspectorViewModel
{
    private readonly Vector3 _originalPosition;
    private readonly Vector3 _originalForward;
    private readonly Vector3 _originalUpward;
    private readonly int _originalReferenceId;
    private readonly int _originalParentBoneIndex;

    public DummyInspectorViewModel(IEditorShell shell, int index) : base(shell)
    {
        var dummy = shell.Document.Dummies[index];
        Index = index;
        _originalPosition = dummy.Position;
        _originalForward = dummy.Forward;
        _originalUpward = dummy.Upward;
        _originalReferenceId = dummy.ReferenceId;
        _originalParentBoneIndex = dummy.ParentBoneIndex;

        PositionX = EditParsing.Format(dummy.Position.X);
        PositionY = EditParsing.Format(dummy.Position.Y);
        PositionZ = EditParsing.Format(dummy.Position.Z);
        ForwardX = EditParsing.Format(dummy.Forward.X);
        ForwardY = EditParsing.Format(dummy.Forward.Y);
        ForwardZ = EditParsing.Format(dummy.Forward.Z);
        UpwardX = EditParsing.Format(dummy.Upward.X);
        UpwardY = EditParsing.Format(dummy.Upward.Y);
        UpwardZ = EditParsing.Format(dummy.Upward.Z);
        ReferenceId = EditParsing.Format(dummy.ReferenceId);
        ParentBoneIndex = EditParsing.Format(dummy.ParentBoneIndex);

        Stats = new[]
        {
            new InspectorProperty("Index", EditParsing.Format(dummy.Index)),
            new InspectorProperty("Attach bone", EditParsing.Format(dummy.AttachBoneIndex)),
        };
    }

    public override string Kind => "Dummy";

    public override int Index { get; }

    public override string Title => $"Dummy {Index}";

    public override string Subtitle => $"Reference id {_originalReferenceId}";

    public override IReadOnlyList<InspectorProperty> Stats { get; }

    [ObservableProperty]
    private string _positionX;

    [ObservableProperty]
    private string _positionY;

    [ObservableProperty]
    private string _positionZ;

    [ObservableProperty]
    private string _forwardX;

    [ObservableProperty]
    private string _forwardY;

    [ObservableProperty]
    private string _forwardZ;

    [ObservableProperty]
    private string _upwardX;

    [ObservableProperty]
    private string _upwardY;

    [ObservableProperty]
    private string _upwardZ;

    [ObservableProperty]
    private string _referenceId;

    [ObservableProperty]
    private string _parentBoneIndex;

    [RelayCommand]
    private void Apply()
    {
        ClearError();

        if (!EditParsing.TryVector(PositionX, PositionY, PositionZ, out var position))
        {
            Fail("Position must be three finite numbers (X, Y, Z).");
            return;
        }

        if (!EditParsing.TryVector(ForwardX, ForwardY, ForwardZ, out var forward))
        {
            Fail("Forward must be three finite numbers (X, Y, Z).");
            return;
        }

        if (!EditParsing.TryVector(UpwardX, UpwardY, UpwardZ, out var upward))
        {
            Fail("Upward must be three finite numbers (X, Y, Z).");
            return;
        }

        if (!EditParsing.TryInt(ReferenceId, out var referenceId))
        {
            Fail("Reference id must be a whole number.");
            return;
        }

        if (!EditParsing.TryInt(ParentBoneIndex, out var parentBoneIndex))
        {
            Fail("Parent bone index must be a whole number (-1 for none).");
            return;
        }

        var document = Shell.Document;
        var factories = new List<Func<IEditCommand>>(5);

        if (position != _originalPosition)
            factories.Add(() => DocumentCommands.SetDummyPosition(document, Index, position));

        if (forward != _originalForward)
            factories.Add(() => DocumentCommands.SetDummyForward(document, Index, forward));

        if (upward != _originalUpward)
            factories.Add(() => DocumentCommands.SetDummyUpward(document, Index, upward));

        if (referenceId != _originalReferenceId)
            factories.Add(() => DocumentCommands.SetDummyReferenceId(document, Index, referenceId));

        if (parentBoneIndex != _originalParentBoneIndex)
            factories.Add(() => DocumentCommands.SetDummyParentBone(document, Index, parentBoneIndex));

        if (factories.Count == 0)
        {
            Shell.SetStatus("Dummy is unchanged.");
            return;
        }

        var error = Shell.TryExecute($"Updated dummy {Index}", factories.ToArray());
        if (error is not null)
            ShowError(error);
    }
}
