using System;
using System.Windows.Data;
using System.Windows.Markup;

namespace EchoBrowser.Services
{
    /// <summary>
    /// XAML-Markup-Erweiterung für übersetzte Texte: Text="{loc:Loc Nav_Back}".
    /// Bindet an den Indexer des LocalizationService, ein Sprachwechsel aktualisiert die Oberfläche sofort.
    /// </summary>
    [MarkupExtensionReturnType(typeof(object))]
    public class LocExtension : MarkupExtension
    {
        public LocExtension() { }

        public LocExtension(string key)
        {
            Key = key;
        }

        [ConstructorArgument("key")]
        public string Key { get; set; } = "";

        public override object ProvideValue(IServiceProvider serviceProvider)
        {
            var binding = new Binding($"[{Key}]")
            {
                Source = LocalizationService.Instance,
                Mode = BindingMode.OneWay
            };
            return binding.ProvideValue(serviceProvider);
        }
    }

    /// <summary>
    /// Tastenkürzel eines Befehls in der gewählten Sprache: InputGestureText="{loc:Gesture newTab}". Quelle ist der
    /// <see cref="CommandCatalog"/>, damit Menüs nie ein anderes Kürzel zeigen, als wirklich gilt.
    /// </summary>
    [MarkupExtensionReturnType(typeof(object))]
    public class GestureExtension : MarkupExtension
    {
        public GestureExtension() { }

        public GestureExtension(string command)
        {
            Command = command;
        }

        [ConstructorArgument("command")]
        public string Command { get; set; } = "";

        public override object ProvideValue(IServiceProvider serviceProvider) =>
            // Bindung an einen Tastennamen, damit ein Sprachwechsel auch das Kürzel aktualisiert
            new Binding("[Key_Ctrl]")
            {
                Source = LocalizationService.Instance,
                Mode = BindingMode.OneWay,
                Converter = GestureConverter.Instance,
                ConverterParameter = Command
            }.ProvideValue(serviceProvider);

        private sealed class GestureConverter : IValueConverter
        {
            public static readonly GestureConverter Instance = new();

            public object Convert(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) =>
                CommandCatalog.Find((string)parameter)?.GestureText ?? "";

            public object ConvertBack(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) =>
                throw new NotSupportedException();
        }
    }
}
