using System.Linq;
using System.Windows;
using System.Windows.Threading;
using EchoBrowser.Services;
using EchoBrowser.Views;

namespace EchoBrowser
{
    /// <summary>Ersteinrichtung: beim ersten Start vor dem ersten Tab, später auf Wunsch aus den Einstellungen.</summary>
    public partial class MainWindow
    {
        /// <summary>Ist die Einrichtung gerade offen, auch über einem anderen Fenster?</summary>
        internal static bool IsSettingUp => Application.Current.Windows.OfType<FirstRunWindow>().Any();

        /// <summary>Vor dem ersten Tab einrichten? Fragt schon ein anderes Fenster, geht es in diesem gleich weiter.</summary>
        private bool NeedsSetup => !_isIncognito && FirstRunSetup.IsNeeded(AppSettingsService.Instance.Settings) && !IsSettingUp;

        /// <returns>false, wenn Echo währenddessen beendet wird. Die Einrichtung geht dann beim nächsten Start weiter.</returns>
        private bool ShowSetup()
        {
            var setup = new FirstRunWindow { Owner = this };
            setup.ShowDialog();
            if (_isClosingForGood || IsSessionEnding) return false;

            // Schließen zählt wie »Überspringen«
            FirstRunSetup.Complete();
            if (setup.MessageAfterwards is { } message)
            {
                _ = Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () => ShowToast(message));
            }
            return true;
        }

        // Nicht aus dem Ereignis der Seite heraus: WebView2 wartet darauf, dass es endet
        private void OnShowSetupMessage(WebMessageContext ctx) => Dispatcher.BeginInvoke(() =>
        {
            // Ein Doppelklick auf den Knopf meldet sich zweimal
            if (IsSettingUp || !ShowSetup()) return;
            if (ctx.Tab == ActiveTab) ctx.Tab.WebView?.Focus(); // zurück zum Knopf auf der Seite
        });
    }
}
