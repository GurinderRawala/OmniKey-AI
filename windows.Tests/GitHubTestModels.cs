using System.Collections.Generic;
namespace OmniKey.Windows
{
    internal sealed class ChatMessage { public string Text { get; set; } = ""; public List<ChatBlock> Blocks { get; } = new(); }
    internal sealed class ChatBlock { public string Text { get; set; } = ""; }
}
