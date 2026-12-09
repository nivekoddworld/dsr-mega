using System.Numerics;
using System.Security.Cryptography;
using FluentAssertions;
using KilnEditor.Core.Documents;
using KilnEditor.Core.Editing;
using KilnEditor.Core.Interchange;
using SoulsFormats;
using Xunit;

namespace KilnEditor.Tests;

/// <summary>
/// Structure-based round trips against real FLVER/BND files. Sample paths come from
/// <c>KILN_FLVER_SAMPLES</c> (separated by semicolons). Without it the real-file tests return
/// immediately, so CI and local builds without game assets still pass.
/// </summary>
public class DocumentRoundtripTests
{
    private static IReadOnlyList<string> Samples()
    {
        var setting = Environment.GetEnvironmentVariable("KILN_FLVER_SAMPLES");
        if (!string.IsNullOrWhiteSpace(setting))
            return setting.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        return Array.Empty<string>();
    }

    private static void SkipWithoutSamples()
    {
        if (Samples().Count == 0)
            Console.WriteLine("SKIP: set KILN_FLVER_SAMPLES to run real-file roundtrip tests.");
    }

    [SampleFact]
    public void RealFiles_OpenSaveReopen_PreservesStructure()
    {
        SkipWithoutSamples();
        foreach (var sample in Samples())
            VerifyRoundtrip(sample);
    }

    [SampleFact]
    public void RealFiles_SourceFileIsNotModified()
    {
        SkipWithoutSamples();
        foreach (var sample in Samples())
        {
            var before = SHA256.HashData(File.ReadAllBytes(sample));
            var document = FlverDocument.Open(sample);
            var temp = Path.Combine(Path.GetTempPath(), $"kiln-{Guid.NewGuid():N}.out");
            try
            {
                document.Save(temp);
                SHA256.HashData(File.ReadAllBytes(sample)).Should().Equal(before);
            }
            finally
            {
                File.Delete(temp);
                document.Dispose();
            }
        }
    }

    [SampleFact]
    public void RealFiles_TextureDecodesToRgba()
    {
        SkipWithoutSamples();
        foreach (var sample in Samples())
        {
            var document = FlverDocument.Open(sample);
            var decoded = 0;
            foreach (var texture in document.Textures)
            {
                if (!texture.TryGetPixels(out var pixels) || pixels is null)
                    continue;
                pixels.Width.Should().BeGreaterThan(0);
                pixels.Height.Should().BeGreaterThan(0);
                pixels.Rgba.Length.Should().Be(pixels.Width * pixels.Height * 4);
                decoded++;
            }

            if (document.Textures.Count > 0)
                decoded.Should().BeGreaterThan(0, $"{Path.GetFileName(sample)} has textures");
            document.Dispose();
        }
    }

    [SampleFact]
    public void Serialize_IsDeterministic()
    {
        SkipWithoutSamples();
        foreach (var sample in Samples())
        {
            var document = FlverDocument.Open(sample);
            document.Serialize().Should().Equal(document.Serialize());
            document.Dispose();
        }
    }

    [SampleFact]
    public void Commands_UndoAndRedo_RestoreExactValues()
    {
        SkipWithoutSamples();
        var sample = Samples().FirstOrDefault(File.Exists);
        if (sample is null)
            return;

        var document = FlverDocument.Open(sample);
        var history = new EditHistory();
        try
        {
            var meshCount = document.Meshes.Count;
            if (meshCount > 0)
            {
                var originalName = document.Meshes[0].Name;
                history.Execute(DocumentCommands.RenameMesh(document, 0, "Kiln Test Mesh"));
                document.Meshes[0].Name.Should().Be("Kiln Test Mesh");
                history.Undo();
                document.Meshes[0].Name.Should().Be(originalName);
                history.Redo();
                document.Meshes[0].Name.Should().Be("Kiln Test Mesh");
                history.Undo();

                if (meshCount > 1)
                {
                    var before = document.Meshes.Select(m => m.Name).ToArray();
                    history.Execute(DocumentCommands.MoveMesh(document, 0, 1));
                    document.Meshes[0].Name.Should().Be(before[1]);
                    document.Meshes[1].Name.Should().Be(before[0]);
                    history.Undo();
                    document.Meshes.Select(m => m.Name).Should().Equal(before);
                }

                var bytesBeforeDelete = document.Serialize();
                history.Execute(DocumentCommands.DeleteMesh(document, 0));
                document.Meshes.Count.Should().Be(meshCount - 1);
                history.Undo();
                document.Meshes.Count.Should().Be(meshCount);
                document.Serialize().Should().Equal(bytesBeforeDelete);
            }

            if (document.Materials.Count > 0 && document.Materials[0].Textures.Count > 0)
            {
                var original = document.Materials[0].Textures[0].Path;
                history.Execute(DocumentCommands.SetMaterialTexturePath(document, 0, 0, "kiln_test_path"));
                document.Materials[0].Textures[0].Path.Should().Be("kiln_test_path");
                history.Undo();
                document.Materials[0].Textures[0].Path.Should().Be(original);
            }

            if (document.Bones.Count > 0)
            {
                var original = document.Bones[0].Translation;
                var changed = original + new Vector3(0.125f, 0.25f, 0.5f);
                history.Execute(DocumentCommands.SetBoneTranslation(document, 0, changed));
                Approx(document.Bones[0].Translation, changed);
                history.Undo();
                Approx(document.Bones[0].Translation, original);
            }

            if (document.Dummies.Count > 0)
            {
                var original = document.Dummies[0].ReferenceId;
                history.Execute(DocumentCommands.SetDummyReferenceId(document, 0, 1234));
                document.Dummies[0].ReferenceId.Should().Be(1234);
                history.Undo();
                document.Dummies[0].ReferenceId.Should().Be(original);
            }
        }
        finally
        {
            document.Dispose();
        }
    }

    [SampleFact]
    public void GlTF_ExportThenImport_PreservesMeshAndTriangleCounts()
    {
        SkipWithoutSamples();
        var sample = Samples().FirstOrDefault(File.Exists);
        if (sample is null)
            return;

        var document = FlverDocument.Open(sample);
        var tempGlb = Path.Combine(Path.GetTempPath(), $"kiln-{Guid.NewGuid():N}.glb");
        var tempFlver = Path.Combine(Path.GetTempPath(), $"kiln-{Guid.NewGuid():N}.flver");
        try
        {
            var glb = GltfExporter.ExportToGlbBytes(document);
            glb.Length.Should().BeGreaterThan(128);
            File.WriteAllBytes(tempGlb, glb);

            GltfImporter.Import(tempGlb, tempFlver);
            var reopened = FlverDocument.Open(tempFlver);
            reopened.Meshes.Count.Should().Be(document.Meshes.Count);
            reopened.Materials.Count.Should().Be(document.Materials.Count);
            reopened.Meshes.Sum(m => m.VertexCount).Should().Be(document.Meshes.Sum(m => m.VertexCount));
            reopened.Meshes.Sum(m => m.TriangleCount).Should().Be(document.Meshes.Sum(m => m.TriangleCount));
            reopened.Dispose();
        }
        finally
        {
            File.Delete(tempGlb);
            File.Delete(tempFlver);
            document.Dispose();
        }
    }

    [Fact]
    public void SyntheticBnd4_Roundtrip_PreservesContainerAndEntries()
    {
        var flver = new FLVER2();
        flver.Header.Version = 0x2000D;
        var binder = new BND4 { Version = "kiln0001" };
        var originalBytes = new byte[] { 1, 2, 3, 4 };
        binder.Files.Add(new BinderFile(Binder.FileFlags.Flag1, "name.flver", flver.Write()));
        binder.Files.Add(new BinderFile(Binder.FileFlags.Flag1, "other.bin", originalBytes));

        var temp = Path.Combine(Path.GetTempPath(), $"kiln-{Guid.NewGuid():N}.bnd4");
        var saved = Path.Combine(Path.GetTempPath(), $"kiln-{Guid.NewGuid():N}.out.bnd4");
        try
        {
            binder.Write(temp);
            BND4.Is(temp).Should().BeTrue();

            var document = FlverDocument.Open(temp);
            document.ContainerKind.Should().Be(FlverContainerKind.Bnd4);
            document.Save(saved);

            var reopened = BND4.Read(saved);
            reopened.Files.Should().HaveCount(2);
            reopened.Files[0].Name.Should().Be("name.flver");
            reopened.Files[1].Name.Should().Be("other.bin");
            reopened.Files[1].Bytes.Should().Equal(originalBytes);
        }
        finally
        {
            File.Delete(temp);
            File.Delete(saved);
        }
    }

    private static void VerifyRoundtrip(string sample)
    {
        var document = FlverDocument.Open(sample);
        var temp = Path.Combine(Path.GetTempPath(), $"kiln-{Guid.NewGuid():N}.out");
        try
        {
            var meshes = document.Meshes.Select(m => (m.Name, m.MaterialIndex, m.VertexCount, m.TriangleCount)).ToArray();
            var materials = document.Materials.Select(m => MaterialSignature(m.Name, m.Mtd, m.Textures)).ToArray();
            var bones = document.Bones.Select(b => (b.Name, b.ParentIndex, b.Translation)).ToArray();
            var dummies = document.Dummies.Select(d => (d.Position, d.ReferenceId)).ToArray();
            var kind = document.ContainerKind;

            document.Save(temp);
            var reopened = FlverDocument.Open(temp);

            reopened.ContainerKind.Should().Be(kind);
            reopened.Meshes.Select(m => (m.Name, m.MaterialIndex, m.VertexCount, m.TriangleCount))
                .Should().Equal(meshes);
            reopened.Materials
                .Select(m => MaterialSignature(m.Name, m.Mtd, m.Textures))
                .Should().Equal(materials);
            reopened.Bones.Select(b => (b.Name, b.ParentIndex, b.Translation)).Should().Equal(bones);
            reopened.Dummies.Select(d => (d.Position, d.ReferenceId)).Should().Equal(dummies);
            reopened.Dispose();
        }
        finally
        {
            File.Delete(temp);
            document.Dispose();
        }
    }

    private static string MaterialSignature(string name, string mtd, IReadOnlyList<MaterialTextureInfo> textures) =>
        string.Join("|", name, mtd, string.Join(";", textures.Select(t => $"{t.Type}={t.Path}")));

    private static void Approx(Vector3 actual, Vector3 expected)
    {
        actual.X.Should().BeApproximately(expected.X, 0.0001f);
        actual.Y.Should().BeApproximately(expected.Y, 0.0001f);
        actual.Z.Should().BeApproximately(expected.Z, 0.0001f);
    }
}

