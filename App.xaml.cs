using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using EchoBrowser.Services;
using EchoBrowser.Views;
using Velopack;

namespace EchoBrowser;

/// <summary>
/// Interaction logic for App.xaml
/// </summary>
public partial class App : Application
{
    private static readonly TimeSpan ErrorDialogInterval = TimeSpan.FromSeconds(30);
    private DateTime _lastErrorDialog = DateTime.MinValue;
    private bool _isShowingErrorDialog;

    private static string WindowsLanguage =>
        LocalizationService.PreferredLanguage(CultureInfo.CurrentUICulture, LocalizationService.Instance.AvailableLanguages);

    [STAThread]
    public static void Main(string[] args)
    {
        // 1. Velopack-Lebenszyklus ganz am Anfang ausführen, noch vor dem Laden des Hauptfensters.
        //    Bei Installation/Update meldet sich Echo bei Windows als Browser an (Standard-Apps), bei Deinstallation ab.
        VelopackApp.Build()
            .OnAfterInstallFastCallback(v => DefaultBrowserService.Register(DefaultBrowserService.ExecutablePath))
            .OnAfterUpdateFastCallback(v => DefaultBrowserService.Register(DefaultBrowserService.ExecutablePath))
            .OnBeforeUninstallFastCallback(v => DefaultBrowserService.Unregister())
            .Run();

        // Bis die Einstellungen gelesen sind, gilt die Sprache von Windows
        LocalizationService.Instance.SetLanguage(WindowsLanguage);

        // 2. Nur eine Echo-Instanz pro Benutzer: weitere Starts reichen ihre Adressen weiter
        var startupUrls = CommandLineParser.GetUrls(args);
        using var instance = SingleInstance.Acquire();
        if (!instance.IsPrimary)
        {
            if (SingleInstance.SendToPrimaryWithRetry(startupUrls)) return;

            // Nie zwei Echo-Prozesse mit denselben Daten: Sie würden sich Lesezeichen, Verlauf und Sitzung
            // gegenseitig überschreiben. Nur wenn die andere Instanz inzwischen beendet ist, geht es weiter.
            if (!instance.TryBecomePrimary())
            {
                MessageBox.Show(Tr.Get("App_AlreadyRunningMessage"), Tr.Get("App_AlreadyRunningTitle"),
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
        }

        // Daten früherer Versionen lagen im Installationsordner, den Velopack bei Updates aufräumt – einmalig umziehen.
        // Erst hier: Nur die eine laufende Instanz darf die Dateien verschieben, und noch hat kein Dienst sie geöffnet.
        AppPaths.MigrateLegacyDataFolder();

        var settings = AppSettingsService.Instance.Settings;
        // Noch keine Sprache gewählt (erster Start, auch direkt als Inkognito-Fenster)
        if (FirstRunSetup.UsesWindowsLanguage(settings)) settings.Language = WindowsLanguage;
        LocalizationService.Instance.SetLanguage(settings.Language);

        if (args.Any(a => string.Equals(a, "--restored-after-update", StringComparison.OrdinalIgnoreCase)))
        {
            SessionService.Instance.IsRestoredAfterUpdate = true;
        }

        // 3. WPF-Anwendung initialisieren und Hauptfenster starten
        var app = new App();
        app.InitializeComponent();
        app.LoadTheme();
        app.RegisterGlobalExceptionHandlers();

        SessionService.Instance.SetCollector(() => app.Windows.OfType<MainWindow>()
            .Where(w => w.IsPartOfSession)
            .Select(w => w.CaptureSession()));
        SessionService.Instance.MarkRunning();
        app.SessionEnding += (s, e) => global::EchoBrowser.MainWindow.OnSessionEnding();
        app.Exit += (s, e) =>
        {
            // Sitzung und Einstellungen werden im Hintergrund geschrieben – vor dem Beenden abwarten
            BackgroundFileWriter.Flush();
            SessionService.Instance.MarkCleanExit();
            UpdateService.Instance.ApplyPendingUpdateOnExit();
        };

        instance.StartListening(urls => app.Dispatcher.BeginInvoke(() => app.OpenFromOtherInstance(urls)));

        app.Run(new MainWindow { IsInitialWindow = true, StartupUrls = startupUrls });
    }

    /// <summary>
    /// Farben und Komponenten laden. In dieser Reihenfolge: Die Komponenten lesen Dauer und Art der Bewegungen beim
    /// Laden aus den Tokens – sind in Windows die Animationseffekte aus, stehen dort Nullen.
    /// </summary>
    internal void LoadTheme()
    {
        if (!SystemParameters.ClientAreaAnimation)
        {
            Resources["MotionFast"] = new Duration(TimeSpan.Zero);
            Resources["MotionBase"] = new Duration(TimeSpan.Zero);
            Resources["PopupMotion"] = System.Windows.Controls.Primitives.PopupAnimation.None;
            // Der Ladering steht dann still
            Resources["MotionSpin"] = new Duration(TimeSpan.Zero);
            Resources["MotionSpinRepeat"] = new System.Windows.Media.Animation.RepeatBehavior(1);
        }
        Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("pack://application:,,,/EchoBrowser;component/Themes/Controls.xaml")
        });
        ThemeManager.Instance.Initialize(AppSettingsService.Instance.Settings);
    }

    /// <summary>
    /// Ein weiterer Start (z.B. Klick auf einen Link in einer anderen App): Adressen als Tabs im zuletzt
    /// benutzten Fenster öffnen. Ohne Adressen wird – wie bei Chrome – ein neues Fenster geöffnet.
    /// </summary>
    private void OpenFromOtherInstance(List<string> urls)
    {
        var target = global::EchoBrowser.MainWindow.LastActive is { AcceptsExternalUrls: true } last
            ? last
            : Windows.OfType<MainWindow>().LastOrDefault(w => w.AcceptsExternalUrls);

        if (target == null && global::EchoBrowser.MainWindow.ReopenAfterClearing(urls)) return;

        // Kein zweites Fenster, solange die Ersteinrichtung aussteht oder offen ist
        bool isSettingUp = FirstRunSetup.IsNeeded(AppSettingsService.Instance.Settings) || global::EchoBrowser.MainWindow.IsSettingUp;
        if (target == null || (urls.Count == 0 && !isSettingUp))
        {
            var window = new MainWindow { StartupUrls = urls };
            window.Show();
            window.Activate();
            return;
        }

        target.OpenExternalUrls(urls);
        target.BringToFront();
    }

    private void RegisterGlobalExceptionHandlers()
    {
        // Fehler in Ereignis-Handlern sollen nicht den ganzen Browser (mit allen Tabs) beenden
        DispatcherUnhandledException += OnDispatcherUnhandledException;

        AppDomain.CurrentDomain.UnhandledException += (s, e) =>
            Log.Error("Schwerer Fehler, Echo wird beendet", e.ExceptionObject as Exception);

        TaskScheduler.UnobservedTaskException += (s, e) =>
        {
            Log.Warn("Unbeobachteter Fehler in einer Hintergrundaufgabe", e.Exception);
            e.SetObserved();
        };
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Log.Error("Unbehandelter Fehler", e.Exception);
        e.Handled = true;

        // Höchstens ein Hinweis alle 30 Sekunden, und nie mehrere übereinander
        if (_isShowingErrorDialog || DateTime.Now - _lastErrorDialog < ErrorDialogInterval) return;

        _isShowingErrorDialog = true;
        _lastErrorDialog = DateTime.Now;
        try
        {
            ThemedDialogWindow.ShowMessage(
                global::EchoBrowser.MainWindow.LastActive,
                Tr.Get("Error_UnexpectedTitle"),
                Tr.Format("Error_UnexpectedMessage", e.Exception.Message, AppPaths.LogFolder),
                MessageBoxImage.Error);
        }
        catch (Exception dialogError)
        {
            Log.Error("Fehlerhinweis konnte nicht angezeigt werden", dialogError);
        }
        finally
        {
            _isShowingErrorDialog = false;
        }
    }
}
