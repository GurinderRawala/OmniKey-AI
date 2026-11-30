using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Xml.Linq;
using Xunit;

namespace OmniKey.Windows.Tests;

public sealed class ChatTypingIndicatorTests
{
    private static string Root([CallerFilePath] string here = "") => Path.Combine(Path.GetDirectoryName(here)!, "..");

    [Fact]
    public void WaitingIndicatorUsesToolAwarePresentationPolicy()
    {
        string source = File.ReadAllText(Path.Combine(Root(), "windows", "ViewModels", "ChatViewModel.cs"));
        Assert.Contains("IsAssistant && ChatThinkingPresentation.IsAwaitingTool", source);
        var page = XDocument.Load(Path.Combine(Root(), "windows", "Views", "Pages", "ChatPage.xaml"));
        Assert.Contains(page.Descendants(), e => (string?)e.Attribute("Visibility") ==
            "{Binding IsAwaitingTool, Converter={StaticResource BooleanToVisibilityConverter}}");
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        Assert.DoesNotContain(page.Descendants(), e => (string?)e.Attribute(x + "Name") == "TypingDot1");
    }
}
