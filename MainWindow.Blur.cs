using System.Windows;
namespace MiyaIsland;
public partial class MainWindow
{
    private void UpdateBlur() { ShadowPlate.SetResourceReference(System.Windows.Controls.Border.BackgroundProperty,"Brush.IslandBase"); }
}
