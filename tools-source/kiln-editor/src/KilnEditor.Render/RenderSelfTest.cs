using System.Runtime.InteropServices;
using System.Text;
using KilnEditor.Core.Documents;
using KilnEditor.Render.Scene;
using KilnEditor.Render.Vulkan;
using Veldrid;

namespace KilnEditor.Render;

/// <summary>
/// Headless proof that the renderer works: creates a GPU device with no swapchain, renders the
/// hard-coded sample scene to an offscreen texture, reads it back and reports what it found.
/// No window and no Avalonia are required.
/// </summary>
public static class RenderSelfTest
{
    private static readonly RgbaFloat Background = new(0.09f, 0.10f, 0.12f, 1f);

    /// <summary>Runs the self-test at 256x256 and returns a human-readable report.</summary>
    public static string Run() => Run(256, 256);

    /// <summary>Renders a real document scene offscreen and reports whether geometry is drawn.</summary>
    public static string RunScene(IRenderScene scene, int width = 256, int height = 256) =>
        RunCore(() => scene, width, height, true);

    /// <summary>Runs the self-test and returns a human-readable report.</summary>
    public static string Run(int width, int height, bool preferVulkan = true) =>
        RunCore(SampleScenes.CreateCubeScene, width, height, preferVulkan);

    private static string RunCore(Func<IRenderScene> sceneFactory, int width, int height, bool preferVulkan)
    {
        width = Math.Max(32, width);
        height = Math.Max(32, height);

        var report = new StringBuilder();
        report.AppendLine("KilnEditor.Render self-test");
        report.AppendLine("  offscreen: " + width + "x" + height + " BGRA8 + D32_Float, no swapchain");

        var log = new List<string>();
        DeviceCreationResult? created = null;
        var vulkanError = string.Empty;

        try
        {
            created = GraphicsDeviceFactory.CreateOffscreen(preferVulkan, log.Add);
        }
        catch (Exception ex)
        {
            report.AppendLine("  device: FAILED - " + GraphicsDeviceFactory.Flatten(ex));
            return report.ToString();
        }

        foreach (var line in log)
        {
            if (line.Contains("failed", StringComparison.OrdinalIgnoreCase))
                vulkanError = line;
        }

        var device = created.Device;
        try
        {
            report.AppendLine("  backend: " + created.Backend);
            report.AppendLine("  description: " + created.Description);
            report.AppendLine("  device features: fillModeNonSolid=" + device.Features.FillModeWireframe +
                              ", samplerAnisotropy=" + device.Features.SamplerAnisotropy);
            if (!string.IsNullOrEmpty(vulkanError))
                report.AppendLine("  fallback note: " + vulkanError);

            return RunPasses(report, device, created.Backend, width, height, sceneFactory());
        }
        catch (Exception ex)
        {
            report.AppendLine("  render: FAILED - " +
                (Environment.GetEnvironmentVariable("KILN_RENDER_STACK") == "1"
                    ? ex.ToString()
                    : GraphicsDeviceFactory.Flatten(ex)));
            report.AppendLine("  result: FAIL");
            return report.ToString();
        }
        finally
        {
            try { device.WaitForIdle(); } catch { /* ignore */ }
            device.Dispose();
        }
    }

    private static string RunPasses(
        StringBuilder report,
        GraphicsDevice device,
        RenderBackend backend,
        int width,
        int height,
        IRenderScene scene)
    {
        var factory = device.ResourceFactory;
        var color = factory.CreateTexture(TextureDescription.Texture2D(
            (uint)width, (uint)height, 1, 1, PixelFormat.B8_G8_R8_A8_UNorm,
            TextureUsage.RenderTarget | TextureUsage.Sampled));
        var depth = factory.CreateTexture(TextureDescription.Texture2D(
            (uint)width, (uint)height, 1, 1, PixelFormat.D32_Float_S8_UInt, TextureUsage.DepthStencil));
        var framebuffer = factory.CreateFramebuffer(new FramebufferDescription(depth, color));
        var commandList = factory.CreateCommandList();
        var core = new SceneRendererCore(device);

        try
        {
            var gpu = new GpuScene(device, core.MeshLayout, core.FrameBuffer, core.Sampler, core.WhiteView, scene);

            var camera = new OrbitCamera();
            camera.Frame(gpu.Bounds, (float)width / height);

            report.AppendLine("  scene: " + string.Join(", ", scene.Meshes.Select(m => m.Name)) +
                              " (" + gpu.Meshes.Sum(m => m.IndexCount / 3) + " triangles, " +
                              gpu.TextureCount + " texture, " + gpu.MaterialCount + " materials, " +
                              scene.Bones.Count + " bones, " + scene.Dummies.Count + " dummies)");

            var textured = RenderPass(device, commandList, core, framebuffer, camera, gpu, width, height, new ViewSettings
            {
                Textures = true,
                Grid = false,
            });

            var untextured = RenderPass(device, commandList, core, framebuffer, camera, gpu, width, height, new ViewSettings
            {
                Textures = false,
                Grid = false,
            });

            var overlays = RenderPass(device, commandList, core, framebuffer, camera, gpu, width, height, new ViewSettings
            {
                Textures = true,
                Wireframe = true,
                Bones = true,
                Dummies = true,
                Grid = true,
            });

            var empty = RenderPass(device, commandList, core, framebuffer, camera, null, width, height, new ViewSettings
            {
                Textures = true,
                Grid = true,
            });

            var textureDelta = CountChangedPixels(textured.Pixels, untextured.Pixels);
            var textureFraction = textureDelta / (double)(width * height);

            var background = PixelAt(textured.Pixels, width, 0, 0);
            var centerDifferent = PixelAt(textured.Pixels, width, width / 2, height / 2) != background;

            report.AppendLine("  pass 1 (textured):  non-background=" + textured.NonBackground + "/" + (width * height) +
                              " (" + Percent(textured.NonBackground, width * height) + "), distinct-colours=" + textured.DistinctColors);
            report.AppendLine("    samples: " + textured.Samples);
            report.AppendLine("  pass 2 (untextured): distinct-colours=" + untextured.DistinctColors +
                              ", pixels changed vs textured=" + textureDelta +
                              " (" + textureFraction.ToString("P1") + ")");
            report.AppendLine("  pass 3 (wireframe + bones + dummies + grid): non-background=" +
                              overlays.NonBackground + " (" + Percent(overlays.NonBackground, width * height) + ")");
            report.AppendLine("  pass 4 (empty scene + grid): non-background=" + empty.NonBackground +
                              " (" + Percent(empty.NonBackground, width * height) + ")");

            var checks = new List<(string Name, bool Ok)>
            {
                ("device created", true),
                ("scene geometry drawn", textured.NonBackground > width * height / 100),
                ("centre pixel is not background", centerDifferent),
                ("texture sampling changes the image", textureFraction > 0.005),
                ("overlays draw extra pixels", overlays.NonBackground > textured.NonBackground),
                ("empty scene renders without throwing", empty.NonBackground >= 0),
            };

            report.AppendLine("  checks:");
            foreach (var (name, ok) in checks)
                report.AppendLine("    [" + (ok ? "PASS" : "FAIL") + "] " + name);

            var allPassed = checks.All(c => c.Ok);
            report.AppendLine("  backend used: " + (backend == RenderBackend.Vulkan ? "Vulkan (requested backend)" : backend + " (Vulkan was unavailable)"));
            report.AppendLine("  result: " + (allPassed ? "PASS" : "FAIL"));
            return report.ToString();
        }
        finally
        {
            core.Dispose();
            commandList.Dispose();
            framebuffer.Dispose();
            depth.Dispose();
            color.Dispose();
        }
    }

    private sealed class PassResult
    {
        public byte[] Pixels = Array.Empty<byte>();

        public int NonBackground;

        public int DistinctColors;

        public string Samples = string.Empty;
    }

    private static PassResult RenderPass(
        GraphicsDevice device,
        CommandList commandList,
        SceneRendererCore core,
        Framebuffer framebuffer,
        OrbitCamera camera,
        GpuScene? scene,
        int width,
        int height,
        ViewSettings settings)
    {
        core.Prepare(scene, settings);

        commandList.Begin();
        core.Draw(commandList, framebuffer, camera.ViewProjection, scene, settings, Background);
        commandList.End();
        device.SubmitCommands(commandList);
        device.WaitForIdle();

        var pixels = ReadPixels(device, commandList, framebuffer.ColorTargets[0].Target, width, height);
        return Analyse(pixels, width, height);
    }

    private static PassResult Analyse(byte[] pixels, int width, int height)
    {
        var background = PixelAt(pixels, width, 0, 0);
        var distinct = new HashSet<int>();
        var nonBackground = 0;

        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var color = PixelAt(pixels, width, x, y);
                if (Differs(color, background))
                    nonBackground++;

                distinct.Add(((color >> 3) & 0x1F) | (((color >> 11) & 0x1F) << 5) | (((color >> 19) & 0x1F) << 10));
            }
        }

        var samples = new StringBuilder();
        foreach (var (x, y) in new[] { (width / 4, height / 4), (width / 2, height / 2), (width * 3 / 4, height / 2), (width / 2, height * 3 / 4) })
            samples.Append("(" + x + "," + y + ")=" + FormatColor(PixelAt(pixels, width, x, y)) + (x == width * 3 / 4 ? "" : " "));

        return new PassResult
        {
            Pixels = pixels,
            NonBackground = nonBackground,
            DistinctColors = distinct.Count,
            Samples = samples.ToString(),
        };
    }

    private static byte[] ReadPixels(GraphicsDevice device, CommandList commandList, Texture source, int width, int height)
    {
        var staging = device.ResourceFactory.CreateTexture(TextureDescription.Texture2D(
            (uint)width, (uint)height, 1, 1, PixelFormat.B8_G8_R8_A8_UNorm, TextureUsage.Staging));

        try
        {
            commandList.Begin();
            commandList.CopyTexture(source, staging);
            commandList.End();
            device.SubmitCommands(commandList);
            device.WaitForIdle();

            var mapped = device.Map(staging, MapMode.Read);
            var bytes = new byte[width * height * 4];
            try
            {
                for (var y = 0; y < height; y++)
                    Marshal.Copy(IntPtr.Add(mapped.Data, (int)(y * mapped.RowPitch)), bytes, y * width * 4, width * 4);
            }
            finally
            {
                device.Unmap(staging);
            }

            return bytes;
        }
        finally
        {
            staging.Dispose();
        }
    }

    /// <summary>BGRA pixel packed into 0x00RRGGBB.</summary>
    private static int PixelAt(byte[] pixels, int width, int x, int y)
    {
        var index = (y * width + x) * 4;
        if (index + 3 >= pixels.Length)
            return 0;

        var b = pixels[index];
        var g = pixels[index + 1];
        var r = pixels[index + 2];
        return (r << 16) | (g << 8) | b;
    }

    private static bool Differs(int a, int b)
    {
        var dr = Math.Abs(((a >> 16) & 0xFF) - ((b >> 16) & 0xFF));
        var dg = Math.Abs(((a >> 8) & 0xFF) - ((b >> 8) & 0xFF));
        var db = Math.Abs((a & 0xFF) - (b & 0xFF));
        return dr > 2 || dg > 2 || db > 2;
    }

    private static int CountChangedPixels(byte[] a, byte[] b)
    {
        var changed = 0;
        var length = Math.Min(a.Length, b.Length);
        for (var i = 0; i + 3 < length; i += 4)
        {
            if (Math.Abs(a[i] - b[i]) > 2 || Math.Abs(a[i + 1] - b[i + 1]) > 2 || Math.Abs(a[i + 2] - b[i + 2]) > 2)
                changed++;
        }

        return changed;
    }

    private static string FormatColor(int color) => "#" + color.ToString("X6");

    private static string Percent(int value, int total) =>
        total <= 0 ? "0.0%" : (100.0 * value / total).ToString("F1") + "%";
}
