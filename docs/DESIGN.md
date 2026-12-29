# Design-System von Echo

Echo sieht aus wie ein Gerät aus gebürstetem Silber und Anthrazit: ruhige, dunkle Flächen, eine feine helle Kante, eine technische Schrift für Überschriften. Farbe trägt Bedeutung (Zustand, Gruppe, Akzent), nie Dekoration.

## Woher die Werte kommen

| Was | Datei | Benutzung |
|---|---|---|
| Farben aller Designs | `Services/ThemePalettes.cs` | XAML: `{DynamicResource …Brush}`, HTML: `var(--echo-…)` |
| Form, Schrift, Abstand, Bewegung, Symbole | `Themes/Tokens.xaml` | `{StaticResource …}` |
| Komponenten (WPF) | `Themes/Controls.xaml` | `Style="{DynamicResource …}"` |
| Komponenten (interne Seiten) | `InternalPages/components.css` | Klassen, eingesetzt über `##COMPONENTS_CSS##` |

Feste Farben, Schriftgrößen, Radien und Dauern gehören nicht in Fenster, Panels oder Seiten. Eine Farbe im Code setzen: `element.SetResourceReference(…, "…Brush")` statt `FindResource`, sonst bleibt nach einem Designwechsel die alte Farbe stehen.

Designs: Silber & Anthrazit (Standard, dunkel), Midnight OLED (dunkel), Cobalt Slate (dunkel), Titanium Light (hell), dazu „Wie Windows“ und die Kontrastdesigns von Windows. Eine eigene Akzentfarbe wird so weit aufgehellt oder abgedunkelt, bis sie lesbar ist.

## Drei Erkennungszeichen

1. **Silberkante** (`EdgeBrush`, `--echo-edge`): Erhabene Flächen (Flyouts, Dialoge, Menüs) haben oben eine helle Kante, die nach unten ausläuft.
2. **Bahnschrift** (`DisplayFont`, `--echo-font-display`) für Überschriften und die Marke; Text bleibt in Segoe UI.
3. **Silber als Akzent**: Die Hauptaktion ist eine silberne Fläche mit dunkler Schrift, kein Blau.

## Farbrollen

| Token (`…Brush`) | Rolle |
|---|---|
| `TabBarBackground` → `WindowBackground` → `ToolbarBackground` → `Surface` → `SurfaceHover` | Flächen von hinten nach vorn |
| `TextPrimary`, `TextSecondary`, `TextMuted` | Text, alle mindestens 4,5:1 auf jeder Fläche |
| `BorderSubtle`, `Border`, `SurfaceBorder` | Trennlinien, rein optisch |
| `ControlBorder` | Rahmen von Eingabefeldern, Schaltern und Knöpfen, mindestens 3:1 |
| `OmniboxFocusBorder` | Tastaturfokus |
| `AccentSilver`, `…Bright`, `…Dim` | Symbole; hell für Hover, gedämpft für Nebensymbole |
| `AccentForeground`, `AccentBrightForeground` | Schrift auf Akzentflächen |
| `ShieldActive` | Schutz, laufende Vorgänge |
| `StatusSuccess`, `StatusWarning`, `StatusDanger` | Text und Symbole für Zustände |
| `DangerBackground` (+ `Hover`, `Pressed`), `DangerForeground` | Knopf für unwiderrufliche Aktionen |

`ThemePaletteTests` prüft diese Kontraste für alle Designs und für extreme Akzentfarben.

## Schrift und Form

| | WPF | Seiten |
|---|---|---|
| Nebentext | `FontSizeCaption` 11 | `--echo-size-caption` 12 |
| Text | `FontSizeBody` 12,5 | `--echo-size-body` 13 |
| Eingabe | `FontSizeInput` 13,5 | `--echo-size-input` 14 |
| Titel | `FontSizeTitle` 15 | `--echo-size-title` 16 |
| Überschrift | `FontSizeHeadline` 20 | `--echo-size-headline` 22 |
| Große Anzeige | `FontSizeDisplay` 28 | `--echo-size-display` 30 |

Radien: `RadiusSm` 4 Kleinteile, `RadiusMd` 6 Knöpfe und Zeilen, `RadiusLg` 10 Karten und Flyouts, `RadiusXl` 12 Dialoge, `RadiusPill` Suchfelder und Chips, `RadiusTab` nur Tabs.

Innenabstand: `PaddingControl` Knöpfe, `PaddingRow` Listenzeilen, `PaddingCard` 16 Flyouts, `PaddingDialog` 24 Dialoge. Übrige Abstände in Vierer-Schritten. Höhen: `ControlHeight` 32, in Zeilen `ControlHeightSm` 26.

Bewegung: `MotionFast` 120 ms für Hover, `MotionBase` 180 ms für Öffnen und Umschalten, `PopupMotion` für Popups, `MotionSpin` für Ladekreise. Sind in Windows die Animationseffekte aus, sind Dauern 0 und Ladekreise stehen; die Seiten benutzen `prefers-reduced-motion`.

Symbole: `Icon…` in `Tokens.xaml`, einfarbig, 24er-Raster. Ein Symbol, das zweimal vorkommt, gehört dorthin.

## Komponenten

| WPF | Seite | Wofür |
|---|---|---|
| `FlyoutActionButtonStyle` | `.btn` | normaler Knopf |
| `PrimaryButtonStyle` | `.btn .btn-primary` | Hauptaktion, höchstens eine pro Ansicht |
| `DangerButtonStyle` | `.btn .btn-danger` | nur, was sich nicht zurücknehmen lässt |
| `FlyoutSmallButtonStyle` | – | kleine Aktion in einer Zeile |
| `BookmarkChipStyle` | `.btn .btn-quiet` | Nebenaktion ohne Rahmen |
| `RowButtonStyle` | – | ganze Listenzeile als Knopf |
| `IconButtonStyle`, `SmallRoundButtonStyle` | `.icon-btn` | Symbolknopf; Tooltip bzw. `aria-label` ist der Name |
| `FieldTextBoxStyle` (Standard), `OmniboxTextBoxStyle` | `.field` | Eingabe; Platzhalter `c:Look.Placeholder`, Fehler `c:Look.HasError` bzw. `aria-invalid` |
| `EchoComboBoxStyle` (Standard) | `select.field` | Auswahlliste |
| `ModernToggleSwitch` | `.switch` | Schalter |
| `RadioButton` | `.choice` | Auswahlkarte |
| – | `.segments` | wenige kurze Möglichkeiten nebeneinander (Radioknöpfe) |
| – | `.slider` | Regler, daneben der Wert als Text |
| `FlyoutCardStyle` | `.card`, `.dialog` | erhabene Fläche |
| – | `.row` | Zeile einer Einstellung: Text links, Bedienelement rechts |
| `SwatchStyle` | `.swatch` | Farbknopf; gewählt = Ring und Häkchen |
| `EmblemTemplate` | `#emblem` | Emblem in den Farben des Designs, für `<Control Template=…>` |
| `c:BrowserPreview` | – | Echo im Kleinen: zeigt ein Design (`Preset`) oder folgt der Oberfläche |
| `ContextMenu`, `MenuItem` (Standard) | – | Menüs; Kürzel stehen in `InputGestureText`, die Symbolspalte erscheint nur, wenn ein Eintrag sie braucht |
| `c:TabStrip`, `c:TabStripItem` | – | Tab-Leiste: ein Tab-Stopp, Pfeiltasten, Screenreader-Rollen |
| `PermissionPrompt`, `PageNotice`, `popupToast` | – | Hinweise, die von selbst erscheinen |
| `PanelTitleStyle`, `HeadlineStyle`, `BodyTextStyle`, `SecondaryTextStyle`, `CaptionTextStyle` | `h1`–`h3` | Text |
| `ErrorTextStyle`, `EmptyStateTextStyle` | `.field-error` | Fehler am Feld, Leerzustand |

Jede Komponente kennt die Zustände normal, Hover, gedrückt, Fokus und gesperrt. Neue Knopfarten setzen nur Werte (`c:Look.*`) und benutzen die Vorlage `EchoButtonTemplate`.

## Regeln für neue Oberflächen

- **Tastatur:** Alles Klickbare ist ein `Button`, `RadioButton`, `CheckBox`, `<button>`, `<a>` oder `<input>`, nie ein `Border` oder `<div>` mit Klickereignis. Enter bestätigt, Esc schließt. Ob gerade eine Webseite die Tastatur hat, sagt `PageHasFocus`; `IsKeyboardFocusWithin` ist an einer WebView auch dann falsch.
- **Flyouts:** Fokus, Esc und Fokus-Rückgabe erledigt `MainWindow.Flyouts.cs`. Das Panel markiert höchstens das Startelement mit `c:Look.InitialFocus="True"`.
- **Hinweise**, die von selbst erscheinen, nehmen nie den Fokus. F6 springt hinein, Esc schließt sie. Neue gehören in `Notices` (`MainWindow.Flyouts.cs`).
- **Listen** sind ein einziger Tab-Stopp mit Pfeiltasten. Lässt sich ein Eintrag löschen, dann auch mit Entf; der Fokus geht zum Nachbarn.
- **Namen:** Symbolknöpfe brauchen einen Tooltip, Felder `AutomationProperties.LabeledBy` bzw. `<label for>`. Klassen, die in einer `ItemsControl` stehen, überschreiben `ToString()` mit ihrem Namen, sonst liest der Screenreader den Typnamen vor.
- **Schalter:** Umschalter, Auswahlknöpfe und Menüeinträge mit Haken reagieren auf `Checked`/`Unchecked`, nicht auf `Click`. Screenreader schalten um, ohne zu klicken.
- **Größe:** Nichts Klickbares ist kleiner als 24 × 24 (`TargetMin`).
- **Auswahl und Zustand** nie nur über Farbe zeigen: zusätzlich Häkchen, Rahmen, Symbol oder Text.
- **Fehler** stehen als Text direkt am Feld, das Feld bekommt den Fokus. Kein Dialog, kein stilles Nichtstun.
- **Leerzustände** sagen, was hier erscheinen wird, und bieten den nächsten Schritt an.
- **Löschen:** Lieber sofort ausführen und „Rückgängig“ anbieten. Rückfrage nur, wenn es kein Zurück gibt; dann `isDestructive: true` (roter Knopf, „Abbrechen“ vorausgewählt).
- **Texte** stehen in `Localization/*.json`, in allen vier Sprachen. Anführungszeichen: deutsch „…“, englisch “…”, französisch « … », spanisch «…».

## Startseite

Der Nutzer kann sie umgestalten (`InternalPages/start.html`, Werte und Grenzen in `Services/StartPageOptions.cs`). Neue Möglichkeiten halten sich an diese Regeln:

- **Der Standard bleibt, wie er ist.** Jede Eigenschaft in `StartPageSettings` hat als Vorgabe das bisherige Aussehen.
- **Gezeichnete Hintergründe** sind CSS aus `--echo-window`, `--echo-toolbar`, `--echo-border` und den Tönen `--tint…` (höchstens 18 % Akzent). Damit passen sie zu jedem Design, und Text bleibt ohne eigene Fläche lesbar.
- **Eigenes Bild und eigene Farbe** können alles sein. Text steht dort immer auf einer deckenden Fläche (`.plate`).
- **Umgeschaltet wird über Attribute am `body`** (`data-header="clock"`), gesetzt in `applyLayout()` vor dem ersten Zeichnen. So blitzt und springt nichts.
- Die Seitenleiste ist kein modaler Dialog: Die Seite rückt zur Seite, bleibt bedienbar und zeigt jede Änderung sofort. In schmalen Fenstern sitzt sie unten; was sich ändert (`data-shows` an der Gruppe) oder den Fokus bekommt, rollt in das freie Stück darüber.

## Was die Tests bewachen

- `ThemePaletteTests`: Kontraste aller Designs und eigener Akzentfarben
- `StartPageOptionsTests`: Kontraste der gezeichneten Hintergründe; Seite und Programm kennen dieselben Werte
- `Views_HaveNoOwnColorsOrFontSizes`: keine festen Farben oder Schriftgrößen in Fenstern und Panels
- `EveryTextUsedInTheCode_Exists` und die Sprachtests: jeder benutzte Text ist da, in allen Sprachen, mit denselben Platzhaltern
