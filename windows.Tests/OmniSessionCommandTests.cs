using Xunit;

namespace OmniKey.Windows.Tests;

public sealed class OmniSessionCommandTests
{
    [Theory]
    [InlineData("/OmniSession", "")]
    [InlineData("/omnisession\t Do this\nThen that", "Do this\nThen that")]
    [InlineData("/OmniSessionMore", null)]
    [InlineData("Tell me about /OmniSession", null)]
    public void OnlyRecognizesStandaloneCommandAtStart(string text, string? request)
    {
        Assert.Equal(request is not null, OmniSessionCommand.TryParse(text, out var parsed));
        Assert.Equal(request ?? "", parsed);
    }
}
