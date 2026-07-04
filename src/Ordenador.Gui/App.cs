using System.Windows;

namespace Ordenador.Gui;

internal static class Entry
{
    [STAThread]
    public static void Main()
    {
        var app = new Application();
        app.Run(new MainWindow());
    }
}
