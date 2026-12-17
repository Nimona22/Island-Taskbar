using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;

namespace IslandTaskbar.Presentation.Controls
{
    /// <summary>A keyboard-readable clock presenter; Taskbar Mode now wraps clock content in an interactive US-018 Button.</summary>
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
