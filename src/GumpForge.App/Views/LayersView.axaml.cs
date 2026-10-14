using Avalonia.Controls;

namespace GumpForge.App.Views;

public partial class LayersView : UserControl
{
    public LayersView()
    {
        InitializeComponent();
    }

    private void LayerElement_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        (this.VisualRoot as MainWindow)?.LayerElement_SelectionChanged(sender, e);
    }
}
