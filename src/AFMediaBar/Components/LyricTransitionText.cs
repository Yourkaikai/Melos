using System.Windows.Automation.Peers;
using System.Windows.Controls;

namespace AFMediaBar.Components;

/// <summary>The outgoing visual is decorative; assistive tools read only the current lyric.</summary>
public sealed class LyricTransitionText : TextBlock
{
    protected override AutomationPeer? OnCreateAutomationPeer() => null;
}
