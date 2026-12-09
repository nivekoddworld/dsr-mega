using KilnEditor.Core.Documents;

namespace KilnEditor.Core.Editing;

/// <summary>Renames a material. Captures the previous name when created.</summary>
public sealed class RenameMaterialCommand : IEditCommand
{
    private readonly FlverDocument _document;
    private readonly int _materialIndex;
    private readonly string _oldName;
    private readonly string _newName;

    public RenameMaterialCommand(FlverDocument document, int materialIndex, string newName)
    {
        ArgumentNullException.ThrowIfNull(document);
        EditTargets.RequireMaterial(document, materialIndex);

        _document = document;
        _materialIndex = materialIndex;
        _oldName = document.Materials[materialIndex].Name;
        _newName = newName ?? string.Empty;
    }

    public string Name => $"Rename material {_materialIndex}";

    public void Apply()
    {
        EditTargets.RequireMaterial(_document, _materialIndex);
        _document.SetMaterialName(_materialIndex, _newName);
    }

    public void Revert()
    {
        EditTargets.RequireMaterial(_document, _materialIndex);
        _document.SetMaterialName(_materialIndex, _oldName);
    }
}

/// <summary>Sets a material's MTD (shader) path. Captures the previous MTD when created.</summary>
public sealed class SetMaterialMtdCommand : IEditCommand
{
    private readonly FlverDocument _document;
    private readonly int _materialIndex;
    private readonly string _oldMtd;
    private readonly string _newMtd;

    public SetMaterialMtdCommand(FlverDocument document, int materialIndex, string mtd)
    {
        ArgumentNullException.ThrowIfNull(document);
        EditTargets.RequireMaterial(document, materialIndex);

        _document = document;
        _materialIndex = materialIndex;
        _oldMtd = document.Materials[materialIndex].Mtd;
        _newMtd = mtd ?? string.Empty;
    }

    public string Name => $"Set material {_materialIndex} MTD";

    public void Apply()
    {
        EditTargets.RequireMaterial(_document, _materialIndex);
        _document.SetMaterialMtd(_materialIndex, _newMtd);
    }

    public void Revert()
    {
        EditTargets.RequireMaterial(_document, _materialIndex);
        _document.SetMaterialMtd(_materialIndex, _oldMtd);
    }
}

/// <summary>Sets one texture slot's path on a material. Captures the previous path when created.</summary>
public sealed class SetMaterialTexturePathCommand : IEditCommand
{
    private readonly FlverDocument _document;
    private readonly int _materialIndex;
    private readonly int _textureIndex;
    private readonly string _oldPath;
    private readonly string _newPath;

    public SetMaterialTexturePathCommand(FlverDocument document, int materialIndex, int textureIndex, string path)
    {
        ArgumentNullException.ThrowIfNull(document);
        EditTargets.RequireMaterialTexture(document, materialIndex, textureIndex);

        _document = document;
        _materialIndex = materialIndex;
        _textureIndex = textureIndex;
        _oldPath = document.Materials[materialIndex].Textures[textureIndex].Path;
        _newPath = path ?? string.Empty;
    }

    public string Name => $"Set material {_materialIndex} texture {_textureIndex} path";

    public void Apply()
    {
        EditTargets.RequireMaterialTexture(_document, _materialIndex, _textureIndex);
        _document.SetMaterialTexturePath(_materialIndex, _textureIndex, _newPath);
    }

    public void Revert()
    {
        EditTargets.RequireMaterialTexture(_document, _materialIndex, _textureIndex);
        _document.SetMaterialTexturePath(_materialIndex, _textureIndex, _oldPath);
    }
}

/// <summary>Sets one texture slot's type on a material. Captures the previous type when created.</summary>
public sealed class SetMaterialTextureTypeCommand : IEditCommand
{
    private readonly FlverDocument _document;
    private readonly int _materialIndex;
    private readonly int _textureIndex;
    private readonly string _oldType;
    private readonly string _newType;

    public SetMaterialTextureTypeCommand(FlverDocument document, int materialIndex, int textureIndex, string type)
    {
        ArgumentNullException.ThrowIfNull(document);
        EditTargets.RequireMaterialTexture(document, materialIndex, textureIndex);

        _document = document;
        _materialIndex = materialIndex;
        _textureIndex = textureIndex;
        _oldType = document.Materials[materialIndex].Textures[textureIndex].Type;
        _newType = type ?? string.Empty;
    }

    public string Name => $"Set material {_materialIndex} texture {_textureIndex} type";

    public void Apply()
    {
        EditTargets.RequireMaterialTexture(_document, _materialIndex, _textureIndex);
        _document.SetMaterialTextureType(_materialIndex, _textureIndex, _newType);
    }

    public void Revert()
    {
        EditTargets.RequireMaterialTexture(_document, _materialIndex, _textureIndex);
        _document.SetMaterialTextureType(_materialIndex, _textureIndex, _oldType);
    }
}
