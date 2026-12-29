using System.Windows;
using System.Windows.Media;

namespace EchoBrowser.Views.Controls
{
    /// <summary>
    /// Zusätzliche Eigenschaften für die gemeinsame Knopf-Vorlage (Themes/Controls.xaml »EchoButtonTemplate«): So
    /// unterscheiden sich Knopfarten nur in Werten – Zustände, Fokus und Bewegung sind überall dieselben.
    /// </summary>
    public static class Look
    {
        public static readonly DependencyProperty RadiusProperty = Register<CornerRadius>("Radius", default(CornerRadius));
        public static CornerRadius GetRadius(DependencyObject o) => (CornerRadius)o.GetValue(RadiusProperty);
        public static void SetRadius(DependencyObject o, CornerRadius value) => o.SetValue(RadiusProperty, value);

        public static readonly DependencyProperty HoverBackgroundProperty = Register<Brush>("HoverBackground", null);
        public static Brush? GetHoverBackground(DependencyObject o) => (Brush?)o.GetValue(HoverBackgroundProperty);
        public static void SetHoverBackground(DependencyObject o, Brush? value) => o.SetValue(HoverBackgroundProperty, value);

        public static readonly DependencyProperty HoverForegroundProperty = Register<Brush>("HoverForeground", null);
        public static Brush? GetHoverForeground(DependencyObject o) => (Brush?)o.GetValue(HoverForegroundProperty);
        public static void SetHoverForeground(DependencyObject o, Brush? value) => o.SetValue(HoverForegroundProperty, value);

        public static readonly DependencyProperty PressedBackgroundProperty = Register<Brush>("PressedBackground", null);
        public static Brush? GetPressedBackground(DependencyObject o) => (Brush?)o.GetValue(PressedBackgroundProperty);
        public static void SetPressedBackground(DependencyObject o, Brush? value) => o.SetValue(PressedBackgroundProperty, value);

        /// <summary>Hinweistext in leeren Eingabefeldern.</summary>
        public static readonly DependencyProperty PlaceholderProperty = Register<string>("Placeholder", null);
        public static string? GetPlaceholder(DependencyObject o) => (string?)o.GetValue(PlaceholderProperty);
        public static void SetPlaceholder(DependencyObject o, string? value) => o.SetValue(PlaceholderProperty, value);

        /// <summary>Eingabe ist ungültig (roter Rahmen; die Erklärung steht als Text daneben).</summary>
        public static readonly DependencyProperty HasErrorProperty = Register<bool>("HasError", false);
        public static bool GetHasError(DependencyObject o) => (bool)o.GetValue(HasErrorProperty);
        public static void SetHasError(DependencyObject o, bool value) => o.SetValue(HasErrorProperty, value);

        /// <summary>Element eines Flyouts, das beim Öffnen den Fokus bekommt (MainWindow.Flyouts.cs); sonst das erste bedienbare.</summary>
        public static readonly DependencyProperty InitialFocusProperty = Register<bool>("InitialFocus", false);
        public static bool GetInitialFocus(DependencyObject o) => (bool)o.GetValue(InitialFocusProperty);
        public static void SetInitialFocus(DependencyObject o, bool value) => o.SetValue(InitialFocusProperty, value);

        /// <summary>Bild einer Auswahlkarte; der Name der Karte bleibt damit ihr Inhalt (Ersteinrichtung).</summary>
        public static readonly DependencyProperty PictureProperty = Register<UIElement>("Picture", null);
        public static UIElement? GetPicture(DependencyObject o) => (UIElement?)o.GetValue(PictureProperty);
        public static void SetPicture(DependencyObject o, UIElement? value) => o.SetValue(PictureProperty, value);

        private static DependencyProperty Register<T>(string name, object? defaultValue) =>
            DependencyProperty.RegisterAttached(name, typeof(T), typeof(Look), new FrameworkPropertyMetadata(defaultValue));
    }
}
