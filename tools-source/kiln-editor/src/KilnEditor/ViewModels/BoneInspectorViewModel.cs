using System;
using System.Collections.Generic;
using System.Numerics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KilnEditor.Core.Editing;

namespace KilnEditor.ViewModels;

/// <summary>Editable inspector for one bone: name, TRS, parent index (one Apply per row).</summary>
public sealed partial class BoneInspectorViewModel : InspectorViewModel
{
    private readonly string _originalName;
    private readonly Vector3 _originalTranslation;
    private readonly Vector3 _originalRotation;
    private readonly Vector3 _originalScale;
    private readonly int _originalParentIndex;

    public BoneInspectorViewModel(IEditorShell shell, int index) : base(shell)
    {
        var bone = shell.Document.Bones[index];
        Index = index;
        _originalName = bone.Name;
        _originalTranslation = bone.Translation;
        _originalRotation = bone.Rotation;
        _originalScale = bone.Scale;
        _originalParentIndex = bone.ParentIndex;

        Name = bone.Name;
        TranslationX = EditParsing.Format(bone.Translation.X);
        TranslationY = EditParsing.Format(bone.Translation.Y);
        TranslationZ = EditParsing.Format(bone.Translation.Z);
        RotationX = EditParsing.Format(bone.Rotation.X);
        RotationY = EditParsing.Format(bone.Rotation.Y);
        RotationZ = EditParsing.Format(bone.Rotation.Z);
        ScaleX = EditParsing.Format(bone.Scale.X);
        ScaleY = EditParsing.Format(bone.Scale.Y);
        ScaleZ = EditParsing.Format(bone.Scale.Z);
        ParentIndex = EditParsing.Format(bone.ParentIndex);

        Stats = new[]
        {
            new InspectorProperty("Index", EditParsing.Format(bone.Index)),
            new InspectorProperty("World position", FormatVector(bone.WorldPosition)),
        };
    }

    public override string Kind => "Bone";

    public override int Index { get; }

    public override string Title =>
        string.IsNullOrWhiteSpace(_originalName) ? $"Bone {Index}" : _originalName;

    public override string Subtitle => $"Bone {Index}";

    public override IReadOnlyList<InspectorProperty> Stats { get; }

    [ObservableProperty]
    private string _name;

    [ObservableProperty]
    private string _translationX;

    [ObservableProperty]
    private string _translationY;

    [ObservableProperty]
    private string _translationZ;

    [ObservableProperty]
    private string _rotationX;

    [ObservableProperty]
    private string _rotationY;

    [ObservableProperty]
    private string _rotationZ;

    [ObservableProperty]
    private string _scaleX;

    [ObservableProperty]
    private string _scaleY;

    [ObservableProperty]
    private string _scaleZ;

    [ObservableProperty]
    private string _parentIndex;

    [RelayCommand]
    private void Apply()
    {
        ClearError();

        if (!EditParsing.TryVector(TranslationX, TranslationY, TranslationZ, out var translation))
        {
            Fail("Translation must be three finite numbers (X, Y, Z).");
            return;
        }

        if (!EditParsing.TryVector(RotationX, RotationY, RotationZ, out var rotation))
        {
            Fail("Rotation must be three finite numbers (X, Y, Z).");
            return;
        }

        if (!EditParsing.TryVector(ScaleX, ScaleY, ScaleZ, out var scale))
        {
            Fail("Scale must be three finite numbers (X, Y, Z).");
            return;
        }

        if (!EditParsing.TryInt(ParentIndex, out var parentIndex))
        {
            Fail("Parent index must be a whole number (-1 for none).");
            return;
        }

        var document = Shell.Document;
        var factories = new List<Func<IEditCommand>>(5);

        if (!string.Equals(Name, _originalName, StringComparison.Ordinal))
            factories.Add(() => DocumentCommands.RenameBone(document, Index, Name ?? string.Empty));

        if (translation != _originalTranslation)
            factories.Add(() => DocumentCommands.SetBoneTranslation(document, Index, translation));

        if (rotation != _originalRotation)
            factories.Add(() => DocumentCommands.SetBoneRotation(document, Index, rotation));

        if (scale != _originalScale)
            factories.Add(() => DocumentCommands.SetBoneScale(document, Index, scale));

        if (parentIndex != _originalParentIndex)
            factories.Add(() => DocumentCommands.SetBoneParent(document, Index, parentIndex));

        if (factories.Count == 0)
        {
            Shell.SetStatus("Bone is unchanged.");
            return;
        }

        var error = Shell.TryExecute($"Updated bone {Index}", factories.ToArray());
        if (error is not null)
            ShowError(error);
    }
}
