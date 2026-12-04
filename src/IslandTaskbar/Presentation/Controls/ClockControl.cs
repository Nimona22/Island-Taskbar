using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;

namespace IslandTaskbar.Presentation.Controls
{
    /// <summary>A keyboard-readable clock, without implying a calendar action outside R1.</summary>
    public sealed class ClockControl : ContentControl
    {
        protected override AutomationPeer OnCreateAutomationPeer() => new ClockAutomationPeer(this);

        private sealed class ClockAutomationPeer : FrameworkElementAutomationPeer
        {
            internal ClockAutomationPeer(FrameworkElement owner) : base(owner) { }
            protected override string GetClassNameCore() => "Clock";
            protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Text;
            protected override string GetNameCore() => AutomationProperties.GetName(Owner);
            protected override bool IsControlElementCore() => true;
            protected override bool IsContentElementCore() => true;
        }
    }
}
