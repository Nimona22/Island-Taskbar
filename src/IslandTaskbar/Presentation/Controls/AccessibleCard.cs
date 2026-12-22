using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;

namespace IslandTaskbar.Presentation.Controls
{
    /// <summary>Non-focusable card container that exposes a UIA Group peer for screen readers and automated verification.</summary>
    public sealed class AccessibleCard : ContentControl
    {
        public AccessibleCard()
        {
            IsTabStop = false;
            HorizontalContentAlignment = Microsoft.UI.Xaml.HorizontalAlignment.Stretch;
            VerticalContentAlignment = Microsoft.UI.Xaml.VerticalAlignment.Stretch;
        }

        protected override AutomationPeer OnCreateAutomationPeer() => new AccessibleCardAutomationPeer(this);

        private sealed class AccessibleCardAutomationPeer : FrameworkElementAutomationPeer
        {
            public AccessibleCardAutomationPeer(AccessibleCard owner) : base(owner) { }
            protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Group;
            protected override string GetClassNameCore() => nameof(AccessibleCard);
            protected override bool IsControlElementCore() => true;
            protected override bool IsContentElementCore() => true;
        }
    }
}
