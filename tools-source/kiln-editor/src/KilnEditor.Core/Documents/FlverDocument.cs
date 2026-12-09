using System.Numerics;
using KilnEditor.Core.Textures;
using SoulsFormats;

namespace KilnEditor.Core.Documents;

public enum FlverContainerKind
{
    /// <summary>A loose .flver / .flver.dcx file.</summary>
    LooseFlver,

    /// <summary>A BND3 container (DS1 / DS2).</summary>
    Bnd3,

    /// <summary>A BND4 container (DS2 SotFS and later).</summary>
    Bnd4,
}

/// <summary>An open FLVER model plus the container it came from.</summary>
/// <remarks>
/// This type owns the SoulsFormats object. The UI and renderer only see the immutable info
/// snapshots and <see cref="SceneSnapshot"/>; all editing goes through the mutators below so a
/// command can capture the previous value and restore it on undo.
/// </remarks>
public sealed class FlverDocument : IDisposable
{
    private readonly FLVER2 _flver;

    /// <summary>The binder this FLVER came from, or null for a loose FLVER.</summary>
    private readonly ISoulsFile? _container;

    /// <summary>The binder entry holding this FLVER, or null for a loose FLVER.</summary>
    private readonly BinderFile? _containerEntry;

    private IReadOnlyList<TextureHandle> _textures;
    private IReadOnlyList<MeshInfo>? _meshCache;
    private IReadOnlyList<MaterialInfo>? _materialCache;
    private IReadOnlyList<BoneInfo>? _boneCache;
    private IReadOnlyList<DummyInfo>? _dummyCache;
    private bool _disposed;

    private FlverDocument(
        FLVER2 flver,
        string? sourcePath,
        FlverContainerKind containerKind,
        string containerFormat,
        IReadOnlyList<TextureHandle>? textures = null,
        ISoulsFile? container = null,
        BinderFile? containerEntry = null)
    {
        _flver = flver ?? throw new ArgumentNullException(nameof(flver));
        SourcePath = sourcePath;
        ContainerKind = containerKind;
        ContainerFormat = containerFormat;
        _textures = textures ?? Array.Empty<TextureHandle>();
        _container = container;
        _containerEntry = containerEntry;
    }

    /// <summary>Raised after any edit or reload. UI subscribers rebuild their derived state.</summary>
    public event EventHandler? Changed;

    /// <summary>Absolute path of the file this document was opened from, or null for an empty document.</summary>
    public string? SourcePath { get; }

    /// <summary>File name shown in the title bar and document tabs.</summary>
    public string DisplayName => SourcePath is null ? "Untitled" : Path.GetFileName(SourcePath);

    public FlverContainerKind ContainerKind { get; }

    /// <summary>"FLVER2", "BND3" or "BND4".</summary>
    public string ContainerFormat { get; }

    /// <summary>True after an edit and until <see cref="MarkSaved"/> is called.</summary>
    public bool IsDirty { get; private set; }

    public IReadOnlyList<MeshInfo> Meshes => _meshCache ??= BuildMeshes();

    public IReadOnlyList<MaterialInfo> Materials => _materialCache ??= BuildMaterials();

    public IReadOnlyList<BoneInfo> Bones => _boneCache ??= BuildBones();

    public IReadOnlyList<DummyInfo> Dummies => _dummyCache ??= BuildDummies();

    public IReadOnlyList<TextureHandle> Textures => _textures;

    /// <summary>Opens a loose FLVER, .flver.dcx, BND3 or BND4 (including .partsbnd / .chrbnd).</summary>
    public static FlverDocument Open(string path)
    {
        var loaded = FlverDocumentLoader.Load(path);
        return new FlverDocument(
            loaded.Flver,
            loaded.SourcePath,
            loaded.ContainerKind,
            loaded.ContainerFormat,
            loaded.Textures,
            loaded.Container,
            loaded.ContainerEntry);
    }

    /// <summary>Creates an empty in-memory document. Used by previews and tests.</summary>
    public static FlverDocument CreateEmpty() =>
        new(new FLVER2(), null, FlverContainerKind.LooseFlver, "FLVER2");

    /// <summary>Replaces the texture set after the document has loaded its container.</summary>
    internal void SetTextures(IReadOnlyList<TextureHandle> textures)
    {
        _textures = textures;
        Invalidate();
    }

    /// <summary>Finds a texture by material path, matching by file name without extension.</summary>
    public TextureHandle? FindTexture(string materialTexturePath)
    {
        if (string.IsNullOrWhiteSpace(materialTexturePath))
            return null;

        var wanted = Path.GetFileNameWithoutExtension(materialTexturePath.Replace('\\', '/'));
        foreach (var texture in _textures)
        {
            if (string.Equals(texture.Name, wanted, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(Path.GetFileNameWithoutExtension(texture.Name), wanted, StringComparison.OrdinalIgnoreCase))
                return texture;
        }

        return null;
    }

    /// <summary>Builds the renderer input. Decoding failures are skipped, never fatal.</summary>
    public SceneSnapshot CreateScene()
    {
        var meshes = new List<SceneMesh>(_flver.Meshes.Count);
        var allPoints = new List<Vector3>();

        foreach (var mesh in _flver.Meshes)
        {
            var count = mesh.Vertices.Count;
            var positions = new Vector3[count];
            var normals = new Vector3[count];
            var uvs = new Vector2[count];

            for (var i = 0; i < count; i++)
            {
                var v = mesh.Vertices[i];
                positions[i] = v.Position;
                normals[i] = v.Normal;
                uvs[i] = v.UVs.Count > 0 ? new Vector2(v.UVs[0].X, v.UVs[0].Y) : Vector2.Zero;
            }

            var indices = new List<int>();
            foreach (var faceSet in mesh.FaceSets)
            {
                try
                {
                    indices.AddRange(faceSet.Triangulate(true));
                }
                catch
                {
                    // A malformed face set should not stop the whole preview.
                }
            }

            allPoints.AddRange(positions);
            var materialName = mesh.MaterialIndex >= 0 && mesh.MaterialIndex < _flver.Materials.Count
                ? _flver.Materials[mesh.MaterialIndex].Name
                : $"Mesh {meshes.Count}";

            meshes.Add(new SceneMesh
            {
                Name = materialName,
                MaterialIndex = mesh.MaterialIndex,
                Positions = positions,
                Normals = normals,
                Uv0 = uvs,
                Indices = indices.ToArray(),
            });
        }

        // Textures, in the same order as document.Textures; failures get a -1 mapping.
        var sceneTextures = new List<SceneTexture>();
        var textureIndexByHandle = new int[_textures.Count];
        for (var i = 0; i < _textures.Count; i++)
        {
            if (!_textures[i].TryGetPixels(out var pixels) || pixels is null || pixels.Rgba.Length == 0)
            {
                textureIndexByHandle[i] = -1;
                continue;
            }

            textureIndexByHandle[i] = sceneTextures.Count;
            sceneTextures.Add(new SceneTexture
            {
                Name = _textures[i].Name,
                FormatName = pixels.FormatName,
                Width = pixels.Width,
                Height = pixels.Height,
                Rgba = pixels.Rgba,
            });
        }

        var materials = new List<SceneMaterial>(_flver.Materials.Count);
        foreach (var material in _flver.Materials)
        {
            var texturePath = PickBaseColorTexture(material);
            var textureHandleIndex = -1;
            if (texturePath is not null)
            {
                var handle = FindTexture(texturePath);
                if (handle is not null)
                {
                    var i = _textures.ToList().IndexOf(handle);
                    if (i >= 0)
                        textureHandleIndex = textureIndexByHandle[i];
                }
            }

            materials.Add(new SceneMaterial
            {
                Name = material.Name,
                Mtd = material.MTD,
                BaseColorTextureIndex = textureHandleIndex,
            });
        }

        return new SceneSnapshot
        {
            Meshes = meshes,
            Materials = materials,
            Bones = Bones.Select(b => new SceneBone
            {
                Name = b.Name,
                Index = b.Index,
                ParentIndex = b.ParentIndex,
                LocalTranslation = b.Translation,
                WorldPosition = b.WorldPosition,
            }).ToArray(),
            Dummies = Dummies.Select(d => new SceneDummy
            {
                Name = d.Name,
                Index = d.Index,
                Position = d.Position,
                Forward = d.Forward,
                Upward = d.Upward,
                ReferenceId = d.ReferenceId,
                ParentBoneIndex = d.ParentBoneIndex,
            }).ToArray(),
            Textures = sceneTextures,
            Bounds = SceneBounds.FromPoints(allPoints),
        };
    }

    /// <summary>Serializes the document in its original container format.</summary>
    public byte[] Serialize()
    {
        if (_container is not null && _containerEntry is not null)
        {
            // Binder entries hold uncompressed bytes; the binder recompresses each entry from
            // its own flags, so write the FLVER raw and let the container do the rest.
            _containerEntry.Bytes = _flver.Write(DCX.Type.None);
            return _container.Write();
        }

        // Loose FLVER: Compression was captured when the file was read, so a .flver.dcx stays
        // compressed and a plain .flver stays plain.
        return _flver.Write();
    }

    /// <summary>Writes the document back to its original path (or a new one).</summary>
    public void Save(string? path = null)
    {
        var target = path ?? SourcePath
            ?? throw new InvalidOperationException("This document has no source path; pass a target path.");
        File.WriteAllBytes(target, Serialize());
        MarkSaved();
    }

    public void MarkSaved()
    {
        IsDirty = false;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    // ---------------------------------------------------------------------
    // Editing mutators. Every mutator marks the document dirty and notifies
    // observers. Commands capture the previous value before calling these.
    // ---------------------------------------------------------------------

    /// <summary>
    /// Renames a mesh. FLVER meshes have no name of their own, so this renames the material
    /// the mesh uses (the name shown for the mesh everywhere in the editor).
    /// </summary>
    public void RenameMesh(int meshIndex, string name) => SetMaterialName(GetMesh(meshIndex).MaterialIndex, name);

    public void SetMeshMaterial(int meshIndex, int materialIndex)
    {
        ValidateIndex(materialIndex, Materials.Count, nameof(materialIndex));
        GetMesh(meshIndex).MaterialIndex = materialIndex;
        Touch();
    }

    public void DeleteMesh(int meshIndex)
    {
        ValidateIndex(meshIndex, _flver.Meshes.Count, nameof(meshIndex));
        _flver.Meshes.RemoveAt(meshIndex);
        Touch();
    }

    /// <summary>Removes a mesh and returns it so a command can put it back on undo.</summary>
    internal object CaptureMesh(int meshIndex)
    {
        ValidateIndex(meshIndex, _flver.Meshes.Count, nameof(meshIndex));
        return _flver.Meshes[meshIndex];
    }

    internal void InsertMesh(object mesh, int meshIndex)
    {
        if (mesh is not FLVER2.Mesh typed)
            throw new ArgumentException("Expected an FLVER2 mesh captured from this document.", nameof(mesh));
        if (meshIndex < 0 || meshIndex > _flver.Meshes.Count)
            throw new ArgumentOutOfRangeException(nameof(meshIndex));
        _flver.Meshes.Insert(meshIndex, typed);
        Touch();
    }

    public void MoveMesh(int fromIndex, int toIndex)
    {
        ValidateIndex(fromIndex, _flver.Meshes.Count, nameof(fromIndex));
        if (toIndex < 0 || toIndex >= _flver.Meshes.Count)
            throw new ArgumentOutOfRangeException(nameof(toIndex));

        var mesh = _flver.Meshes[fromIndex];
        _flver.Meshes.RemoveAt(fromIndex);
        _flver.Meshes.Insert(toIndex, mesh);
        Touch();
    }

    public void SetMaterialName(int materialIndex, string name)
    {
        GetMaterial(materialIndex).Name = name ?? string.Empty;
        Touch();
    }

    public void SetMaterialMtd(int materialIndex, string mtd)
    {
        GetMaterial(materialIndex).MTD = mtd ?? string.Empty;
        Touch();
    }

    public void SetMaterialTexturePath(int materialIndex, int textureIndex, string path)
    {
        var material = GetMaterial(materialIndex);
        ValidateIndex(textureIndex, material.Textures.Count, nameof(textureIndex));
        material.Textures[textureIndex].Path = path ?? string.Empty;
        Touch();
    }

    public void SetMaterialTextureType(int materialIndex, int textureIndex, string type)
    {
        var material = GetMaterial(materialIndex);
        ValidateIndex(textureIndex, material.Textures.Count, nameof(textureIndex));
        material.Textures[textureIndex].Type = type ?? string.Empty;
        Touch();
    }

    public void SetBoneName(int boneIndex, string name)
    {
        GetBone(boneIndex).Name = name ?? string.Empty;
        Touch();
    }

    public void SetBoneTranslation(int boneIndex, Vector3 translation)
    {
        GetBone(boneIndex).Translation = translation;
        Touch();
    }

    public void SetBoneRotation(int boneIndex, Vector3 rotation)
    {
        GetBone(boneIndex).Rotation = rotation;
        Touch();
    }

    public void SetBoneScale(int boneIndex, Vector3 scale)
    {
        GetBone(boneIndex).Scale = scale;
        Touch();
    }

    public void SetBoneParent(int boneIndex, int parentIndex)
    {
        if (parentIndex == boneIndex)
            throw new ArgumentException("A bone cannot be its own parent.", nameof(parentIndex));
        ValidateIndex(boneIndex, _flver.Bones.Count, nameof(boneIndex));
        if (parentIndex != -1)
            ValidateIndex(parentIndex, _flver.Bones.Count, nameof(parentIndex));
        _flver.Bones[boneIndex].ParentIndex = (short)parentIndex;
        Touch();
    }

    public void SetDummyPosition(int dummyIndex, Vector3 position)
    {
        GetDummy(dummyIndex).Position = position;
        Touch();
    }

    public void SetDummyForward(int dummyIndex, Vector3 forward)
    {
        GetDummy(dummyIndex).Forward = forward;
        Touch();
    }

    public void SetDummyUpward(int dummyIndex, Vector3 upward)
    {
        GetDummy(dummyIndex).Upward = upward;
        Touch();
    }

    public void SetDummyReferenceId(int dummyIndex, int referenceId)
    {
        GetDummy(dummyIndex).ReferenceID = (short)referenceId;
        Touch();
    }

    public void SetDummyParentBone(int dummyIndex, int parentBoneIndex)
    {
        if (parentBoneIndex != -1)
            ValidateIndex(parentBoneIndex, _flver.Bones.Count, nameof(parentBoneIndex));
        GetDummy(dummyIndex).ParentBoneIndex = (short)parentBoneIndex;
        Touch();
    }

    internal FLVER2 Source => _flver;

    /// <summary>
    /// Rebuilds caches and notifies observers after a bulk change made directly on
    /// <see cref="Source"/> (used by the glTF importer to add meshes/materials/bones).
    /// </summary>
    internal void NotifyBulkChanged() => Touch();

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
    }

    // ---------------------------------------------------------------------
    // Snapshot building
    // ---------------------------------------------------------------------

    private MeshInfo[] BuildMeshes()
    {
        var meshes = new MeshInfo[_flver.Meshes.Count];
        for (var i = 0; i < meshes.Length; i++)
        {
            var mesh = _flver.Meshes[i];
            var materialName = mesh.MaterialIndex >= 0 && mesh.MaterialIndex < _flver.Materials.Count
                ? _flver.Materials[mesh.MaterialIndex].Name
                : "(no material)";

            var triangles = 0;
            foreach (var faceSet in mesh.FaceSets)
            {
                // DS1 face sets are triangle strips; the raw index count is not the triangle
                // count. Triangulate with the same rules CreateScene uses so the tree, the
                // glTF exporter and the inspector all agree.
                try
                {
                    triangles += faceSet.Triangulate(true).Count / 3;
                }
                catch
                {
                    triangles += faceSet.Indices.Count / 3;
                }
            }

            meshes[i] = new MeshInfo
            {
                Index = i,
                Name = string.IsNullOrEmpty(materialName) ? $"Mesh {i}" : materialName,
                MaterialIndex = mesh.MaterialIndex,
                MaterialName = materialName,
                VertexCount = mesh.Vertices.Count,
                TriangleCount = triangles,
                Dynamic = mesh.Dynamic,
            };
        }

        return meshes;
    }

    private MaterialInfo[] BuildMaterials()
    {
        var materials = new MaterialInfo[_flver.Materials.Count];
        for (var i = 0; i < materials.Length; i++)
        {
            var material = _flver.Materials[i];
            var textures = new MaterialTextureInfo[material.Textures.Count];
            for (var t = 0; t < textures.Length; t++)
            {
                textures[t] = new MaterialTextureInfo
                {
                    Index = t,
                    Type = material.Textures[t].Type,
                    Path = material.Textures[t].Path,
                };
            }

            materials[i] = new MaterialInfo
            {
                Index = i,
                Name = material.Name,
                Mtd = material.MTD,
                Textures = textures,
            };
        }

        return materials;
    }

    private BoneInfo[] BuildBones()
    {
        var worldPositions = new Vector3[_flver.Bones.Count];
        var resolved = new bool[_flver.Bones.Count];

        Vector3 Resolve(int index, int depth)
        {
            if (index < 0 || index >= _flver.Bones.Count)
                return Vector3.Zero;
            if (resolved[index])
                return worldPositions[index];
            if (depth > 256)
                return _flver.Bones[index].Translation;

            var bone = _flver.Bones[index];
            var world = bone.Translation;
            if (bone.ParentIndex >= 0 && bone.ParentIndex != index)
                world += Resolve(bone.ParentIndex, depth + 1);

            worldPositions[index] = world;
            resolved[index] = true;
            return world;
        }

        var bones = new BoneInfo[_flver.Bones.Count];
        for (var i = 0; i < bones.Length; i++)
        {
            var bone = _flver.Bones[i];
            bones[i] = new BoneInfo
            {
                Index = i,
                Name = bone.Name,
                ParentIndex = bone.ParentIndex,
                Translation = bone.Translation,
                Rotation = bone.Rotation,
                Scale = bone.Scale,
                WorldPosition = Resolve(i, 0),
            };
        }

        return bones;
    }

    private DummyInfo[] BuildDummies()
    {
        var dummies = new DummyInfo[_flver.Dummies.Count];
        for (var i = 0; i < dummies.Length; i++)
        {
            var dummy = _flver.Dummies[i];
            dummies[i] = new DummyInfo
            {
                Index = i,
                Name = $"Dummy {i}",
                Position = dummy.Position,
                Forward = dummy.Forward,
                Upward = dummy.Upward,
                ReferenceId = dummy.ReferenceID,
                ParentBoneIndex = dummy.ParentBoneIndex,
                AttachBoneIndex = dummy.AttachBoneIndex,
            };
        }

        return dummies;
    }

    // ---------------------------------------------------------------------
    // Helpers
    // ---------------------------------------------------------------------

    private static string? PickBaseColorTexture(FLVER2.Material material)
    {
        if (material.Textures.Count == 0)
            return null;

        foreach (var texture in material.Textures)
        {
            if (texture.Type.Contains("Diffuse", StringComparison.OrdinalIgnoreCase) ||
                texture.Type.Contains("Albedo", StringComparison.OrdinalIgnoreCase) ||
                texture.Type.Contains("BaseColor", StringComparison.OrdinalIgnoreCase))
                return texture.Path;
        }

        return material.Textures[0].Path;
    }

    private FLVER2.Mesh GetMesh(int index)
    {
        ValidateIndex(index, _flver.Meshes.Count, nameof(index));
        return _flver.Meshes[index];
    }

    private FLVER2.Material GetMaterial(int index)
    {
        ValidateIndex(index, _flver.Materials.Count, nameof(index));
        return _flver.Materials[index];
    }

    private FLVER.Bone GetBone(int index)
    {
        ValidateIndex(index, _flver.Bones.Count, nameof(index));
        return _flver.Bones[index];
    }

    private FLVER.Dummy GetDummy(int index)
    {
        ValidateIndex(index, _flver.Dummies.Count, nameof(index));
        return _flver.Dummies[index];
    }

    private static void ValidateIndex(int index, int count, string parameterName)
    {
        if (index < 0 || index >= count)
            throw new ArgumentOutOfRangeException(parameterName, index, $"Index must be between 0 and {count - 1}.");
    }

    private void Touch()
    {
        IsDirty = true;
        Invalidate();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void Invalidate()
    {
        _meshCache = null;
        _materialCache = null;
        _boneCache = null;
        _dummyCache = null;
    }
}

public sealed record MeshInfo
{
    public int Index { get; init; }

    /// <summary>Material name (FLVER meshes have no name of their own).</summary>
    public string Name { get; init; } = string.Empty;

    public int MaterialIndex { get; init; }

    public string MaterialName { get; init; } = string.Empty;

    public int VertexCount { get; init; }

    public int TriangleCount { get; init; }

    public byte Dynamic { get; init; }
}

public sealed record MaterialInfo
{
    public int Index { get; init; }

    public string Name { get; init; } = string.Empty;

    public string Mtd { get; init; } = string.Empty;

    public IReadOnlyList<MaterialTextureInfo> Textures { get; init; } = Array.Empty<MaterialTextureInfo>();
}

public sealed record MaterialTextureInfo
{
    public int Index { get; init; }

    public string Type { get; init; } = string.Empty;

    public string Path { get; init; } = string.Empty;
}

public sealed record BoneInfo
{
    public int Index { get; init; }

    public string Name { get; init; } = string.Empty;

    public int ParentIndex { get; init; }

    public Vector3 Translation { get; init; }

    public Vector3 Rotation { get; init; }

    public Vector3 Scale { get; init; }

    public Vector3 WorldPosition { get; init; }
}

public sealed record DummyInfo
{
    public int Index { get; init; }

    public string Name { get; init; } = string.Empty;

    public Vector3 Position { get; init; }

    public Vector3 Forward { get; init; }

    public Vector3 Upward { get; init; }

    public int ReferenceId { get; init; }

    public int ParentBoneIndex { get; init; }

    public int AttachBoneIndex { get; init; }
}
