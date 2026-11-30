using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Xml.Linq;
using Xunit;

namespace OmniKey.Windows.Tests;

/// <summary>
/// A Freezable declared inside template content (a DataTemplate or
/// ControlTemplate) is frozen when the template is sealed, unless it carries
/// an x:Name. Starting a Storyboard against a frozen transform throws
/// "Cannot animate ... on an immutable object instance" — and because the
/// throw happens while the template is being loaded during MeasureCore, it
/// aborts ContextLayoutManager.UpdateLayout for the entire window. The
/// sidebar heartbeat shipped that way: every layout pass died inside the
/// virtualized session list, so the chat transcript stayed unmeasured (zero
/// height) from the moment a turn started until it finished.
/// </summary>
public sealed class TemplateAnimationTests
{
    private static readonly XNamespace X = "http://schemas.microsoft.com/winfx/2006/xaml";
    private static string Root([CallerFilePath] string here = "") => Path.Combine(Path.GetDirectoryName(here)!, "..");

    [Fact]
    public void RenderTransformsDrivenByStoryboardsAreNamedSoTemplatesCannotFreezeThem()
    {
        var checkedOwners = new List<string>();
        foreach (string path in XamlFiles())
        {
            var doc = XDocument.Load(path);
            foreach (var animation in doc.Descendants().Where(IsRenderTransformAnimation))
            {
                var owner = StyledOwnerOf(animation);
                Assert.True(owner is not null,
                    $"{Path.GetFileName(path)}: cannot resolve the element animated by " +
                    $"'{(string?)animation.Attribute("Storyboard.TargetProperty")}'. Animated render " +
                    "transforms must be declared on the styled element so this test can verify they are named.");

                var holder = owner!.Elements().SingleOrDefault(e => e.Name.LocalName == owner.Name.LocalName + ".RenderTransform");
                Assert.True(holder is not null,
                    $"{Path.GetFileName(path)}: <{owner.Name.LocalName}> is animated through RenderTransform but declares none.");

                var transform = Assert.Single(holder!.Elements());
                Assert.True(transform.Attribute(X + "Name") is not null,
                    $"{Path.GetFileName(path)}: <{transform.Name.LocalName}> on <{owner.Name.LocalName}> needs an x:Name. " +
                    "Unnamed transforms in template content are frozen when the template is sealed, and the storyboard " +
                    "then throws from inside the measure pass, blanking every element laid out after it.");
                checkedOwners.Add(Path.GetFileName(path) + ":" + owner.Name.LocalName);
            }
        }

        // Guards the guard: if the heartbeat animations are ever restructured
        // out of this shape the assertions above would silently pass on zero
        // elements.
        Assert.Equal(2, checkedOwners.Count);
    }

    private static IEnumerable<string> XamlFiles() =>
        Directory.EnumerateFiles(Path.Combine(Root(), "windows"), "*.xaml", SearchOption.AllDirectories)
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")
                        && !path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"));

    private static bool IsRenderTransformAnimation(XElement element) =>
        ((string?)element.Attribute("Storyboard.TargetProperty"))?.Contains("RenderTransform") == true;

    /// <summary>The element an inline-style storyboard animates: the owner of
    /// the nearest <c>&lt;Owner.Style&gt;</c> property element.</summary>
    private static XElement? StyledOwnerOf(XElement animation) =>
        animation.Ancestors().FirstOrDefault(e => e.Name.LocalName.EndsWith(".Style"))?.Parent;
}
