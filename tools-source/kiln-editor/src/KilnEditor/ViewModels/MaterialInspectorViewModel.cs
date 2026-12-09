using System;
using System.Collections.Generic;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KilnEditor.Core.Documents;
using KilnEditor.Core.Editing;

namespace KilnEditor.ViewModels;

/// <summary>Editable inspector for one material: name, MTD and one editor per texture slot.</summary>
public sealed partial class MaterialInspectorViewModel : InspectorViewModel
{
    private readonly string _originalName;
    private readonly string _originalMtd;

    public MaterialInspectorViewModel(IEditorShell shell, int index) : base(shell)
    {
        var material = shell.Document.Materials[index];
        Index = index;
        _originalName = material.Name;
        _originalMtd = material.Mtd;
        Name = material.Name;
        Mtd = material.Mtd;
        TextureSlots = material.Textures
            .Select(texture => new TextureSlotViewModel(shell, index, texture))
            .ToArray();
        Stats = new[]
        {
            new InspectorProperty("Index", EditParsing.Format(material.Index)),
            new InspectorProperty("Texture slots", EditParsing.Format(material.Textures.Count)),
        };
    }

    public override string Kind => "Material";

    public override int Index { get; }

    public override string Title =>
        string.IsNullOrWhiteSpace(_originalName) ? $"Material {Index}" : _originalName;

    public override string Subtitle => $"Material {Index}";

    public override IReadOnlyList<InspectorProperty> Stats { get; }

    public IReadOnlyList<TextureSlotViewModel> TextureSlots { get; }

    public bool HasTextures => TextureSlots.Count > 0;

    [ObservableProperty]
    private string _name;

    [ObservableProperty]
    private string _mtd;

    [RelayCommand]
    private void ApplyFields()
    {
        ClearError();

        var document = Shell.Document;
        var factories = new List<Func<IEditCommand>>(2);

        if (!string.Equals(Name, _originalName, StringComparison.Ordinal))
            factories.Add(() => DocumentCommands.RenameMaterial(document, Index, Name ?? string.Empty));

        if (!string.Equals(Mtd, _originalMtd, StringComparison.Ordinal))
            factories.Add(() => DocumentCommands.SetMaterialMtd(document, Index, Mtd ?? string.Empty));

        if (factories.Count == 0)
        {
            Shell.SetStatus("Material is unchanged.");
            return;
        }

        var error = Shell.TryExecute($"Updated material {Index}", factories.ToArray());
        if (error is not null)
            ShowError(error);
    }
}

/// <summary>Editable type/path pair for one material texture slot.</summary>
public sealed partial class TextureSlotViewModel : ObservableObject
{
    private readonly IEditorShell _shell;
    private readonly int _materialIndex;
    private readonly string _originalType;
    private readonly string _originalPath;

    public TextureSlotViewModel(IEditorShell shell, int materialIndex, MaterialTextureInfo texture)
    {
        _shell = shell;
        _materialIndex = materialIndex;
        _originalType = texture.Type;
        _originalPath = texture.Path;
        Index = texture.Index;
        Type = texture.Type;
        Path = texture.Path;
    }

    public int Index { get; }

    public string Header => $"Slot {Index}";

    [ObservableProperty]
    private string _type;

    [ObservableProperty]
    private string _path;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    private string _errorMessage = string.Empty;

    public bool HasError => !string.IsNullOrEmpty(ErrorMessage);

    [RelayCommand]
    private void Apply()
    {
        ErrorMessage = string.Empty;

        var document = _shell.Document;
        var factories = new List<Func<IEditCommand>>(2);

        if (!string.Equals(Type, _originalType, StringComparison.Ordinal))
            factories.Add(() => DocumentCommands.SetMaterialTextureType(document, _materialIndex, Index, Type ?? string.Empty));

        if (!string.Equals(Path, _originalPath, StringComparison.Ordinal))
            factories.Add(() => DocumentCommands.SetMaterialTexturePath(document, _materialIndex, Index, Path ?? string.Empty));

        if (factories.Count == 0)
        {
            _shell.SetStatus($"Texture slot {Index} is unchanged.");
            return;
        }

        var error = _shell.TryExecute(
            $"Updated material {_materialIndex} texture {Index}",
            factories.ToArray());
        if (error is not null)
            ErrorMessage = error;
    }
}
