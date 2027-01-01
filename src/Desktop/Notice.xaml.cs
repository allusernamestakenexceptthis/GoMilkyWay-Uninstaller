using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;

namespace BetterUninstaller.Desktop;

public partial class Notice : UserControl
{
    public static readonly DependencyProperty MessageProperty = DependencyProperty.Register(
        nameof(Message), typeof(string), typeof(Notice), new PropertyMetadata("", MessageChanged));

    public Notice() => InitializeComponent();

    public string Message
    {
        get => (string)GetValue(MessageProperty);
        set => SetValue(MessageProperty, value);
    }

    public event EventHandler? Dismissed;

    private static void MessageChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is Notice notice && notice.MessageText is { } text)
            UIElementAutomationPeer.FromElement(text)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    private void Copy_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Clipboard.SetText(Message);
            CopyButton.ToolTip = "Copy message";
        }
        catch (ExternalException)
        {
            CopyButton.ToolTip = "The clipboard is busy. Try Copy again.";
        }
    }

    private void Dismiss_Click(object sender, RoutedEventArgs e)
    {
        Message = "";
        Dismissed?.Invoke(this, EventArgs.Empty);
    }
}
