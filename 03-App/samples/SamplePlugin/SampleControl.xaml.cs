using System.Windows.Controls;

namespace MySmartWorkSpace.Samples;

public partial class SampleControl : UserControl
{
    public SampleControl() => InitializeComponent();

    public string HeadingText => Heading.Text;

    public void ShowTarget(string? target) => TargetText.Text = "Ziel: " + target;
}
