using Xunit;

namespace KilnEditor.Tests;

/// <summary>
/// A fact that reports as skipped when no real FLVER samples have been configured. The paths
/// come from <c>KILN_FLVER_SAMPLES</c> so local builds and CI never fail for lack of game assets.
/// </summary>
public sealed class SampleFactAttribute : FactAttribute
{
    public SampleFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("KILN_FLVER_SAMPLES")))
        {
            Skip = "Set KILN_FLVER_SAMPLES to one or more FLVER / BND paths to run real-file tests.";
        }
    }
}
