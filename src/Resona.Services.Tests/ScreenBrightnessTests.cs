using Resona.Services.OS;

namespace Resona.Services.Tests;

public sealed class ScreenBrightnessTests
{
    private readonly ScreenBrightness brightness = new();

    [Fact]
    public void Manual_ByDefault_IsNull() => Assert.Null(this.brightness.Manual);

    [Theory]
    [InlineData(-1D, ScreenBrightness.Minimum)]
    [InlineData(0D, ScreenBrightness.Minimum)]
    [InlineData(0.5D, 0.5D)]
    [InlineData(1D, 1D)]
    [InlineData(2D, 1D)]
    public void Manual_IsLimitedToTheVisibleRange(double value, double expected)
    {
        this.brightness.Manual = value;

        Assert.Equal(expected, this.brightness.Manual);
    }

    [Fact]
    public void ManualChanged_EmitsCurrentValueThenDistinctChanges()
    {
        this.brightness.Manual = 0.5D;
        var values = new List<double?>();
        using var _ = this.brightness.ManualChanged.Subscribe(values.Add);

        this.brightness.Manual = 0.5D;
        this.brightness.Manual = 0.7D;
        this.brightness.Manual = null;

        Assert.Equal([0.5D, 0.7D, null], values);
    }
}
