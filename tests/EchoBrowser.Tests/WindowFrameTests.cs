using Xunit;

namespace EchoBrowser.Tests;

/// <summary>Welche Fensterkante unter der Maus liegt (MainWindow.WindowChrome.cs); Werte sind die HT…-Konstanten von Windows.</summary>
public class WindowFrameTests
{
    private const int None = 0, Left = 10, Right = 11, Top = 12, TopLeft = 13, TopRight = 14, Bottom = 15, BottomLeft = 16, BottomRight = 17;

    [Theory]
    [InlineData(0, 300, Left)]
    [InlineData(7, 300, Left)]
    [InlineData(8, 300, None)]
    [InlineData(999, 300, Right)]
    [InlineData(992, 300, Right)]
    [InlineData(991, 300, None)]
    [InlineData(500, 0, Top)]
    [InlineData(500, 4, Top)]
    [InlineData(500, 5, None)] // darunter liegen Tabs und Fensterknöpfe
    [InlineData(500, 599, Bottom)]
    [InlineData(500, 591, None)]
    public void Edges(int x, int y, int expected) => Assert.Equal(expected, MainWindow.ResizeEdge(x, y, 1000, 600, frame: 8));

    [Theory]
    [InlineData(0, 0, TopLeft)]
    [InlineData(15, 2, TopLeft)]
    [InlineData(2, 15, TopLeft)]
    [InlineData(999, 0, TopRight)]
    [InlineData(985, 2, TopRight)]
    [InlineData(998, 15, TopRight)]
    [InlineData(0, 599, BottomLeft)]
    [InlineData(15, 598, BottomLeft)]
    [InlineData(999, 599, BottomRight)]
    [InlineData(985, 598, BottomRight)]
    [InlineData(12, 12, None)] // im Inhalt neben der Ecke
    public void CornersReachAlongBothEdges(int x, int y, int expected) => Assert.Equal(expected, MainWindow.ResizeEdge(x, y, 1000, 600, frame: 8));
}
