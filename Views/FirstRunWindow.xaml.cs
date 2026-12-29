using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using EchoBrowser.Models;
using EchoBrowser.Services;

namespace EchoBrowser.Views
{
    /// <summary>
    /// Ersteinrichtung in vier kurzen Schritten: Sprache, Aussehen, Suche und Datenschutz, Umzug. Alles ist vorbelegt, und
    /// jede Auswahl gilt sofort – über dieselben Wege wie auf der Einstellungsseite. »Überspringen« und Schließen verwerfen
    /// deshalb nichts. Ob sie noch einmal kommt, entscheidet <see cref="FirstRunSetup"/>.
    /// </summary>
    public partial class FirstRunWindow : Window
    {
        public static readonly DependencyProperty IsCompactProperty = DependencyProperty.Register(
            nameof(IsCompact), typeof(bool), typeof(FirstRunWindow), new PropertyMetadata(false));

        /// <summary>Kleiner oder stark vergrößerter Bildschirm: engere Abstände.</summary>
        public bool IsCompact
        {
            get => (bool)GetValue(IsCompactProperty);
            set => SetValue(IsCompactProperty, value);
        }

        private readonly AppSettings _settings = AppSettingsService.Instance.Settings;
        /// <summary>Aus den Einstellungen noch einmal geöffnet: Echo läuft schon.</summary>
        private readonly bool _isRepeat;
        private int _step;
        private bool _isFinished;

        /// <summary>
        /// Was der Nutzer nach dem Schließen noch wissen soll; das Hauptfenster zeigt es: das Ergebnis eines Imports, den erst
        /// »Echo starten« ausgelöst hat, oder wo die übersprungene Einrichtung zu finden ist.
        /// </summary>
        public string? MessageAfterwards { get; private set; }

        public FirstRunWindow()
        {
            _isRepeat = !FirstRunSetup.IsNeeded(_settings);
            InitializeComponent();

            AddLanguages();
            for (int i = 0; i < FirstRunSetup.StepCount; i++)
            {
                panelProgress.Children.Add(new Border { Style = (Style)FindResource("StepBarStyle") });
            }
            ShowBrowsers();
            ShowCurrentChoices();
            ShowStep(FirstRunSetup.StartStep(_settings));
            LocalizationService.Instance.LanguageChanged += UpdateTexts;
            // Vorher ist das Fenster nicht zu sehen
            Loaded += (s, e) => Animate(forward: true, ringsFrom: 0);
        }

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            FitToScreen();
        }

        protected override void OnClosed(EventArgs e)
        {
            LocalizationService.Instance.LanguageChanged -= UpdateTexts;
            if (!_isRepeat && !_isFinished) MessageAfterwards = Tr.Get("Setup_SkippedHint");
            base.OnClosed(e);
        }

        private void FitToScreen()
        {
            Rect owner = NativeScreen.WindowBounds(new WindowInteropHelper(Owner ?? this).Handle);
            var (workArea, scale) = NativeScreen.MonitorAt(new Point(owner.Left + owner.Width / 2, owner.Top + owner.Height / 2));
            Apply(FirstRunSetup.Layout(owner, workArea, scale));
        }

        internal void Apply(FirstRunLayout layout)
        {
            Width = layout.Bounds.Width;
            Height = layout.Bounds.Height;
            Left = layout.Bounds.Left;
            Top = layout.Bounds.Top;
            panelRoot.Margin = new Thickness(layout.Margin);
            panelPicture.Visibility = layout.ShowsPicture ? Visibility.Visible : Visibility.Collapsed;
            panelQuestions.Margin = layout.IsCompact ? new Thickness(28, 18, 28, 16) : new Thickness(32, 28, 32, 24);
            scrollSteps.Margin = scrollSteps.Margin with { Top = layout.IsCompact ? 10 : 16 };
            IsCompact = layout.IsCompact;
        }

        private void Card_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ButtonState == MouseButtonState.Pressed) DragMove();
        }

        #region Schritte

        private void BtnBack_Click(object sender, RoutedEventArgs e) => ShowStep(_step - 1);

        // Ein gehaltenes Enter liefe sonst in einer Sekunde durch alle Schritte und schlösse das Fenster
        private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.IsRepeat && e.Key == Key.Enter) e.Handled = true;
        }

        /// <summary>Seit wann der Schritt zu sehen ist (Environment.TickCount64); MaxValue, bis er gezeichnet ist.</summary>
        private long _stepShownAt = long.MaxValue;

        private async void BtnNext_Click(object sender, RoutedEventArgs e)
        {
            // Der zweite Klick eines Doppelklicks gilt nicht dem neuen Schritt: Er überspränge ihn, und im letzten schlösse er
            // das Fenster. Gezählt wird ab dem Zeichnen – auf einem langsamen PC wartet der zweite Klick so lange in der Schlange.
            if (Environment.TickCount64 - _stepShownAt < GetDoubleClickTime()) return;

            if (_step < FirstRunSetup.StepCount)
            {
                ShowStep(_step + 1);
                return;
            }

            // Browser angehakt, aber noch nicht importiert: jetzt nachholen. Klappt etwas nicht, bleibt das Fenster mit der Meldung offen
            if (ChosenBrowsers.Any() || _import is { IsCompleted: false })
            {
                if (!await ImportAsync()) return;
                MessageAfterwards = txtImport.Text;
            }
            _isFinished = true;
            Close();
        }

        private void ShowStep(int step)
        {
            int previous = _step;
            _step = step;
            _stepShownAt = long.MaxValue;
            FirstRunSetup.Reached(step);

            for (int i = 0; i < FirstRunSetup.StepCount; i++)
            {
                var visibility = i == step - 1 ? Visibility.Visible : Visibility.Collapsed;
                panelSteps.Children[i].Visibility = visibility;
                panelPictures.Children[i].Visibility = visibility;
                ((Border)panelProgress.Children[i]).Tag = i < step - 1 ? "done" : i == step - 1 ? "current" : null;
            }
            btnBack.Visibility = step > 1 ? Visibility.Visible : Visibility.Hidden;
            scrollSteps.ScrollToTop();
            UpdateTexts();
            if (step == FirstRunSetup.StepCount) UpdateDefaultBrowser();

            if (IsLoaded) Animate(forward: step >= previous);
            // Nach dem Zeichnen: Der Fokus steht auf der ersten Frage. Pfeiltasten ändern sie, Enter geht weiter
            _ = Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
            {
                _stepShownAt = Environment.TickCount64;
                panelSteps.Children[_step - 1].MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
            });
            if (previous != 0) UIElementAutomationPeer.CreatePeerForElement(txtProgress)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        }

        /// <summary>Texte, die von Schritt oder Zustand abhängen. Alle anderen ({loc:Loc …}) wechseln die Sprache selbst.</summary>
        private void UpdateTexts()
        {
            txtProgress.Text = Tr.Format("Setup_Step", _step, FirstRunSetup.StepCount);
            stepPrivacy.Tag = Tr.Get(_settings.IsAdBlockerEnabled ? "Setup_PrivacyText" : "Setup_PrivacyTextNoAdBlocker");
            btnNext.Content = Tr.Get(_step < FirstRunSetup.StepCount ? "Setup_Continue" : _isRepeat ? "Common_Done" : "Setup_Finish");
            btnSkip.Content = Tr.Get(_isRepeat ? "Common_Close" : "Setup_Skip");
            txtDefaultBrowser.Text = Tr.Get(_defaultBrowserText);
            ShowImportMessage();
        }

        /// <summary>
        /// Fragen gleiten in Leserichtung herein, das Bild blendet um, und die Ringe breiten sich von innen nach außen aus.
        /// Sind in Windows die Animationseffekte aus, stehen in den Token Nullen – dann erscheint alles sofort.
        /// </summary>
        /// <param name="ringsFrom">Anfangsstärke der Ringe; beim Öffnen entstehen sie, danach laufen sie nur noch einmal nach.</param>
        private void Animate(bool forward, double ringsFrom = 0.4)
        {
            TimeSpan duration = ((Duration)FindResource("MotionBase")).TimeSpan;
            if (duration == TimeSpan.Zero) return;

            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            // Die Scrollfläche statt des Inhalts: In ihr liegt auch der Fokusrahmen, sonst bliebe er stehen
            var slide = new TranslateTransform();
            scrollSteps.RenderTransform = slide;
            slide.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(forward ? 16 : -16, 0, duration * 1.5) { EasingFunction = ease });
            var fade = new DoubleAnimation(0, 1, duration * 1.5);
            scrollSteps.BeginAnimation(OpacityProperty, fade);
            panelPictures.Children[_step - 1].BeginAnimation(OpacityProperty, fade);

            for (int i = 0; i < panelRings.Children.Count; i++)
            {
                var ring = panelRings.Children[i];
                double opacity = (double)ring.GetAnimationBaseValue(OpacityProperty);
                double from = opacity * ringsFrom;
                TimeSpan delay = duration * (0.4 * i);
                var grow = new ScaleTransform();
                ring.RenderTransformOrigin = new Point(0.5, 0.5);
                ring.RenderTransform = grow;
                var scale = new DoubleAnimation(ringsFrom == 0 ? 0.86 : 0.94, 1, duration * 4) { BeginTime = delay, EasingFunction = ease };
                grow.BeginAnimation(ScaleTransform.ScaleXProperty, scale);
                grow.BeginAnimation(ScaleTransform.ScaleYProperty, scale);
                ring.BeginAnimation(OpacityProperty, new DoubleAnimationUsingKeyFrames
                {
                    KeyFrames =
                    {
                        new DiscreteDoubleKeyFrame(from, TimeSpan.Zero), new DiscreteDoubleKeyFrame(from, delay),
                        new LinearDoubleKeyFrame(opacity, delay + duration * 3)
                    }
                });
            }
        }

        [DllImport("user32.dll")]
        private static extern uint GetDoubleClickTime();

        #endregion

        #region Auswahl

        /// <summary>Gruppen, deren Tag der Schlüssel einer Einstellung ist und deren Karten den Wert im Tag tragen.</summary>
        private Panel[] ChoicePanels =>
            new Panel[] { panelLanguages, panelThemes, panelAccents, panelTabs, panelEngines, panelLevels, panelStartup };

        private void AddLanguages()
        {
            foreach (string code in LocalizationService.Instance.AvailableLanguages)
            {
                panelLanguages.Children.Add(new RadioButton { Style = (Style)FindResource("LanguageStyle"), Content = NativeName(code), Tag = code });
            }
        }

        /// <summary>Name der Sprache in der Sprache selbst, damit sie jeder findet: »Français« statt »Französisch«.</summary>
        private static string NativeName(string code)
        {
            var culture = CultureInfo.GetCultureInfo(code);
            return culture.TextInfo.ToTitleCase(culture.NativeName);
        }

        private bool _isShowingChoices;

        /// <summary>Die geltenden Einstellungen ankreuzen, ohne sie dabei neu zu setzen.</summary>
        private void ShowCurrentChoices()
        {
            _isShowingChoices = true;
            foreach (var panel in ChoicePanels)
            {
                string key = (string)panel.Tag;
                var choices = panel.Children.OfType<RadioButton>().ToList();
                if (key == nameof(AppSettings.AccentColor)) OfferCustomAccent(choices);

                // Unbekannte Werte aus einer von Hand geänderten settings.json gelten überall in Echo wie der Standard
                var choice = Find(choices, ValueOf(_settings, key)) ?? Find(choices, ValueOf(new AppSettings(), key)) ?? choices[0];
                choice.Visibility = Visibility.Visible;
                choice.IsChecked = true;
            }
            chkSuggestions.IsChecked = _settings.EnableSearchSuggestions;
            _isShowingChoices = false;
        }

        private static RadioButton? Find(IEnumerable<RadioButton> choices, string? value) =>
            choices.FirstOrDefault(c => string.Equals((string?)c.Tag, value, StringComparison.OrdinalIgnoreCase));

        private static string? ValueOf(AppSettings settings, string key) =>
            typeof(AppSettings).GetProperty(key)!.GetValue(settings)?.ToString();

        /// <summary>Eine in den Einstellungen selbst gewählte Farbe steht als eigener Farbknopf daneben.</summary>
        private void OfferCustomAccent(List<RadioButton> choices)
        {
            if (ThemeManager.TryParseHex(_settings.AccentColor) is not { } color || Find(choices, ThemeManager.ToHex(color)) != null) return;
            choiceCustomAccent.Content = _settings.AccentColor;
            choiceCustomAccent.Foreground = new SolidColorBrush(Contrast.TextOn(color));
        }

        // Checked statt Click: Screenreader wählen aus, ohne zu klicken
        private void Choice_Checked(object sender, RoutedEventArgs e)
        {
            if (_isShowingChoices || e.OriginalSource is not RadioButton { Parent: Panel panel } choice) return;

            string key = (string)panel.Tag, value = (string)choice.Tag;
            switch (key)
            {
                case nameof(AppSettings.ThemePreset): ThemeManager.Instance.ApplyAndSavePreset(value); break;
                case nameof(AppSettings.AccentColor): ThemeManager.Instance.ApplyAndSaveAccentColor(value); break;
                case nameof(AppSettings.VerticalTabs): ApplySetting(key, bool.Parse(value)); break;
                default: ApplySetting(key, value); break;
            }
        }

        private void Suggestions_Changed(object sender, RoutedEventArgs e)
        {
            if (!_isShowingChoices) ApplySetting(nameof(AppSettings.EnableSearchSuggestions), chkSuggestions.IsChecked == true);
        }

        /// <summary>Derselbe Weg wie von der Einstellungsseite: prüfen, speichern, alle Fenster folgen.</summary>
        private static void ApplySetting<T>(string key, T value)
        {
            if (MainWindow.SetSettingFromPage(key, JsonSerializer.SerializeToElement(value))) AppSettingsService.Instance.Changed(key);
        }

        /// <summary>
        /// Pfeiltasten wechseln die Auswahl in der Gruppe. WPF verschöbe nur den Fokus und bliebe an Karten hängen, die kein
        /// Tab-Stopp sind.
        /// </summary>
        private void Choice_KeyDown(object sender, KeyEventArgs e)
        {
            int direction = e.Key switch { Key.Left or Key.Up => -1, Key.Right or Key.Down => 1, _ => 0 };
            if (direction == 0 || e.OriginalSource is not RadioButton { Parent: Panel panel } current) return;

            var choices = panel.Children.OfType<RadioButton>().Where(c => c.IsVisible).ToList();
            var next = choices[(choices.IndexOf(current) + direction + choices.Count) % choices.Count];
            next.IsChecked = true;
            next.Focus();
            e.Handled = true;
        }

        #endregion

        #region Lesezeichen übernehmen

        private Task<bool>? _import;
        /// <summary>Hinweis, dann die Ergebnisse je Browser – als Schlüssel und Werte, damit sie einem Sprachwechsel folgen.</summary>
        private List<(string Key, object[] Args)> _importMessage = Message("Setup_ImportHint");

        private static List<(string Key, object[] Args)> Message(string key) => new() { (key, Array.Empty<object>()) };

        private IEnumerable<CheckBox> ChosenBrowsers => panelBrowsers.Children.OfType<CheckBox>().Where(c => c.IsChecked == true);

        /// <summary>
        /// Nur Browser, in denen auf diesem PC Lesezeichen liegen. Angehakt ist keiner: Echo liest in fremden Daten erst, wenn
        /// der Nutzer das will.
        /// </summary>
        private void ShowBrowsers()
        {
            foreach (string browser in BookmarkImportService.InstalledBrowsers())
            {
                panelBrowsers.Children.Add(new CheckBox
                {
                    Style = (Style)FindResource("PickStyle"),
                    Content = BookmarkImportService.BrowserName(browser),
                    Tag = browser
                });
            }
            if (panelBrowsers.Children.Count > 0) return;
            panelImport.Visibility = Visibility.Collapsed;
            _importMessage = Message("Setup_ImportNoBrowser");
        }

        private void Browser_Changed(object sender, RoutedEventArgs e) => btnImport.IsEnabled = ChosenBrowsers.Any();

        private async void BtnImport_Click(object sender, RoutedEventArgs e)
        {
            await ImportAsync();
            // Der Knopf ist jetzt gesperrt und verlöre den Fokus ins Leere
            if (!btnImport.IsEnabled && IsActive) btnNext.Focus();
        }

        /// <summary>Angehakte Browser übernehmen; läuft schon ein Import, auf ihn warten.</summary>
        /// <returns>false, wenn ein Browser nicht gelesen werden konnte.</returns>
        private Task<bool> ImportAsync() => _import is { IsCompleted: false } ? _import : _import = ImportChosenAsync();

        private async Task<bool> ImportChosenAsync()
        {
            var chosen = ChosenBrowsers.ToList();
            var results = new List<(string Key, object[] Args)>();
            bool complete = true;
            _importMessage = Message("Setup_ImportBusy");
            iconImport.Visibility = Visibility.Collapsed;
            ShowImportMessage();
            foreach (var choice in chosen)
            {
                string browser = (string)choice.Tag, name = (string)choice.Content;
                try
                {
                    int added = await BookmarkImportService.ImportFromBrowserAsync(browser, BookmarkService.Instance)
                        ?? throw new System.IO.FileNotFoundException("Lesezeichen-Datei nicht mehr da");
                    results.Add(added > 0 ? ("Setup_ImportDone", new object[] { name, added }) : ("Setup_ImportNothingNew", new object[] { name }));
                    if (added > 0) previewStart.HasImport = true;
                }
                catch (Exception ex)
                {
                    Log.Warn($"Lesezeichen-Import aus '{browser}' fehlgeschlagen", ex);
                    results.Add(("Setup_ImportFailed", new object[] { name }));
                    complete = false;
                }
                choice.IsChecked = false;
            }
            _importMessage = results;
            iconImport.SetResourceReference(Path.DataProperty, complete ? "IconCheck" : "IconWarning");
            iconImport.SetResourceReference(Shape.FillProperty, complete ? "StatusSuccessBrush" : "StatusWarningBrush");
            iconImport.Visibility = Visibility.Visible;
            ShowImportMessage();
            UIElementAutomationPeer.CreatePeerForElement(txtImport)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
            return complete;
        }

        private void ShowImportMessage() =>
            txtImport.Text = string.Join("  ·  ", _importMessage.Select(m => Tr.Format(m.Key, m.Args)));

        #endregion

        #region Standardbrowser

        private string _defaultBrowserText = "Settings_DefaultBrowserIsNot";

        // Zurück aus den Windows-Einstellungen: zeigen, ob es geklappt hat
        private void Window_Activated(object? sender, EventArgs e)
        {
            if (_step == FirstRunSetup.StepCount) UpdateDefaultBrowser();
        }

        private void UpdateDefaultBrowser()
        {
            bool isDefault = DefaultBrowserService.IsDefault();
            _defaultBrowserText = isDefault ? "Settings_DefaultBrowserIs" : "Settings_DefaultBrowserIsNot";
            txtDefaultBrowser.Text = Tr.Get(_defaultBrowserText);
            btnMakeDefault.Visibility = isDefault ? Visibility.Collapsed : Visibility.Visible;
            iconIsDefault.Visibility = isDefault ? Visibility.Visible : Visibility.Collapsed;
        }

        /// <summary>Öffnet die Windows-Einstellungen – die Wahl selbst lässt Windows nur den Nutzer treffen.</summary>
        private void BtnMakeDefault_Click(object sender, RoutedEventArgs e)
        {
            if (!DefaultBrowserService.AskToMakeDefault()) return;
            _defaultBrowserText = "Settings_ToastDefaultBrowser";
            txtDefaultBrowser.Text = Tr.Get(_defaultBrowserText);
        }

        #endregion
    }
}
