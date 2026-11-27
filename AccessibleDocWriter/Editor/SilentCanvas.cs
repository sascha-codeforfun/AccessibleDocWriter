using System.Collections.Generic;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;

namespace AccessibleDocWriter.Editor;

/// <summary>
/// A canvas a screen reader passes by, with all that is drawn on it. It holds what is shown over
/// the page for the eye only: the previews of header, footer and footnotes, the page labels, the
/// language tags, the find highlights. Each of them is said elsewhere (a footnote at its number,
/// the page count in the status bar, a phrase's language on the phrase), and met here they would
/// be loose words without a place.
/// </summary>
public sealed class SilentCanvas : Canvas
{
    protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);

    private sealed class Peer(FrameworkElement owner) : FrameworkElementAutomationPeer(owner)
    {
        protected override List<AutomationPeer> GetChildrenCore() => null!; // nothing below is offered

        protected override bool IsControlElementCore() => false;

        protected override bool IsContentElementCore() => false;

        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Custom;

        protected override string GetClassNameCore() => nameof(SilentCanvas);
    }
}
