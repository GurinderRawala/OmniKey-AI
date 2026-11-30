using Xunit;

namespace OmniKey.Windows.Tests;

public sealed class ModelDisplayNameTests
{
    [Theory]
    [InlineData("Custom: vendor/model", "vendor/model")]
    [InlineData("custom:vendor/model", "vendor/model")]
    [InlineData("CUSTOM:  model", "model")]
    [InlineData("vendor/custom:model", "vendor/custom:model")]
    [InlineData("GPT 5.5", "GPT 5.5")]
    [InlineData("", "")]
    public void OnlyDisplayPrefixIsRemoved(string label, string expected) =>
        Assert.Equal(expected, ModelDisplayName.WithoutCustomPrefix(label));
}
