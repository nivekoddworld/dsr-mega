using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KilnEditor.Core.Editing;

namespace KilnEditor.ViewModels;

/// <summary>Editable inspector for one mesh: material name, material index, delete and reorder.</summary>
public sealed partial class MeshInspectorViewModel : InspectorViewModel
{
    private readonly string _originalName;
    private readonly int _originalMaterialIndex;

    public MeshInspectorViewModel(IEditorShell shell, int index) : base(shell)
    {
        var mesh = shell.Document.Meshes[index];
        Index = index;
        _originalName = mesh.Name;
        _originalMaterialIndex = mesh.MaterialIndex;
        Name = mesh.Name;
        MaterialIndex = mesh.MaterialIndex.ToString(CultureInfo.InvariantCulture);
        Stats = new[]
        {
            new InspectorProperty("Index", EditParsing.Format(mesh.Index)),
            new InspectorProperty("Material", mesh.MaterialName),
            new InspectorProperty("Vertices", EditParsing.Format(mesh.VertexCount)),
            new InspectorProperty("Triangles", EditParsing.Format(mesh.TriangleCount)),
            new InspectorProperty("Dynamic", EditParsing.Format((int)mesh.Dynamic)),
        };
    }

    public override string Kind => "Mesh";

    public override int Index { get; }

    public override string Title =>
        string.IsNullOrWhiteSpace(_originalName) ? $"Mesh {Index}" : _originalName;

    public override string Subtitle => $"Mesh {Index} · material {_originalMaterialIndex}";

    public override IReadOnlyList<InspectorProperty> Stats { get; }

    [ObservableProperty]
    private string _name;

    [ObservableProperty]
    private string _materialIndex;

    [RelayCommand]
    private void ApplyName()
    {
        ClearError();
        var name = Name ?? string.Empty;
        if (string.Equals(name, _originalName, StringComparison.Ordinal))
        {
            Shell.SetStatus("Mesh name is unchanged.");
            return;
        }

        var error = Shell.TryExecute($"Renamed mesh {Index}",
            () => DocumentCommands.RenameMesh(Shell.Document, Index, name));
        if (error is not null)
            ShowError(error);
    }

    [RelayCommand]
    private void ApplyMaterial()
    {
        ClearError();
        if (!EditParsing.TryInt(MaterialIndex, out var materialIndex))
        {
            Fail("Material index must be a whole number.");
            return;
        }

        if (materialIndex == _originalMaterialIndex)
        {
            Shell.SetStatus("Mesh material is unchanged.");
            return;
        }

        var error = Shell.TryExecute($"Set mesh {Index} material to {materialIndex}",
            () => DocumentCommands.SetMeshMaterial(Shell.Document, Index, materialIndex));
        if (error is not null)
            ShowError(error);
    }

    [RelayCommand]
    private Task DeleteAsync() => Shell.DeleteMeshAsync(Index);

    [RelayCommand(CanExecute = nameof(CanMoveUp))]
    private void MoveUp() => Shell.MoveMesh(Index, -1);

    [RelayCommand(CanExecute = nameof(CanMoveDown))]
    private void MoveDown() => Shell.MoveMesh(Index, 1);

    private bool CanMoveUp() => Index > 0;

    private bool CanMoveDown() => Index < Shell.Document.Meshes.Count - 1;
}
