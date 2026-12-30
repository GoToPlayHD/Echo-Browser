# Entscheidungen

Was in Echo bewusst so ist, wie es ist, und warum. Wer etwas davon ändert, sollte den Grund kennen.

## Sicherheit

Grundannahme: Jede Website und jede Erweiterungsdatei kann bösartig sein.

| Entscheidung | Grund |
|---|---|
| Interne Seiten (`echo://`) dürfen nur Echo selbst und der Nutzer öffnen, Webseiten nicht | Sonst könnte eine Seite Einstellungen einblenden oder überlagern |
| Nachrichten an das Programm gelten nur von `echo://`-Seiten und nur mit dem Einmal-Schlüssel dieses Programmstarts | Eine Webseite kann beides nicht nachmachen |
| Jede interne Seite hat eine Content-Security-Policy ohne fremde Quellen | Eingeschleuster Text wird nie zu ausgeführtem Code |
| Pop-ups zeigen `about:blank`, bis ihre Seite geladen ist | Eine Seite soll nicht unter fremder Adresse zeichnen können |
| „Immer erlauben“ öffnet höchstens drei schon blockierte Pop-ups nach | Schutz vor einer Flut von Fenstern |
| Berechtigungen gelten „dieses Mal“ oder „immer“; Dateien bearbeiten lässt sich nie dauerhaft erlauben | Der Zugriff auf Dateien soll jedes Mal eine bewusste Handlung sein |
| Ausnahmen im Inkognito-Fenster stehen nur im Arbeitsspeicher | Inkognito hinterlässt keine Spuren |
| Vollbild einer Seite nennt immer ihren Namen, auch wenn F11 schon aktiv war | Die Seite könnte einen Desktop samt Browser zeichnen |
| Unten links steht das Ziel eines Links (Statusleiste von Chromium) | Sonst sieht man nicht, wohin ein Link führt |
| Dateien, die etwas ausführen, fragen vor dem Öffnen nach und nennen die Quelle | Ein Klick auf eine Download-Zeile darf kein Programm starten |
| Erweiterungen mit ungültiger Signatur (CRX3) werden abgelehnt. Pakete ohne prüfbare Signatur (CRX2, ZIP) lassen sich nur aus einer Datei und mit deutlicher Warnung installieren | Eigene Erweiterungen sollen möglich bleiben |
| Automatisch zur Installation angeboten wird nur, was im Chrome Web Store angeklickt wurde | Von Googles Server kann jede Seite laden lassen |
| Eine ausgeschaltete Erweiterung ist auch in Inkognito-Fenstern aus | WebView2 merkt sich das nur im normalen Profil; Echo führt deshalb selbst Buch |
| Will eine Erweiterung die geöffnete Seite lesen (`activeTab`), fragt Echo beim ersten Mal nach: nur diese Website, alle oder nicht jetzt | Chrome gibt die Seite mit dem Klick auf das Symbol frei. Diesen Klick gibt es in WebView2 nicht, und ein dauerhaftes Recht auf alle Websites soll niemand unbemerkt vergeben |
| Den Zugriff einer Erweiterung auf Websites regelt Echo über das Manifest seiner Kopie; das Original liegt als `echo-manifest.json` daneben. Bringt ein Paket so eine Datei selbst mit, wird sie entfernt | WebView2 hat dafür keine Schnittstelle. So gilt die Einschränkung wirklich und ist keine bloße Anzeige. Ein Paket könnte sich über die Datei sonst Rechte geben, die niemand gesehen hat |
| Diese Festlegungen stehen in `Extensions/extension-access.json`, nicht in `settings.json` und nicht im Ordner der Erweiterung. Ist die Datei beschädigt, liest Echo sie aus den geänderten Manifesten wieder ab | Eine ältere Version von Echo würde sie beim Speichern der Einstellungen verwerfen, und im Ordner könnte ein Paket sie selbst mitbringen |
| Gibt sich ein Paket mit dem Schlüssel einer installierten Erweiterung aus und belegt das nicht mit seiner Signatur, entfernt Echo zuerst die alte samt Daten; die Nachfrage sagt das. Vorher prüft Echo, ob sich das neue Paket überhaupt laden lässt | Den Schlüssel im Manifest kann jeder abschreiben. WebView2 gäbe dem neuen Paket sonst die gespeicherten Daten und die Freigaben der alten Erweiterung |
| Das Manifest eines neuen Pakets schreibt Echo so neu, wie es selbst es gelesen hat | Chromium deutet kaputte Kommentare und Schlüssel anders. Ein Paket könnte sonst Rechte oder die Kennung einer anderen Erweiterung an der Nachfrage vorbeischmuggeln |
| Nimmt der Nutzer einer Erweiterung mit „optionalen“ Websites eine Freigabe zurück, lädt Echo sie zweimal neu, zuerst ganz ohne diese Rechte | Chromium merkt sich, was schon erlaubt war, und ließe es ihr sonst stillschweigend |
| Was über Echo installiert wurde, steht immer in der Liste der Erweiterungen | Den Namen bestimmt die Erweiterung selbst. Sie könnte sich sonst als Teil von Windows ausgeben und verstecken |
| Eine Shield-Ausnahme gilt der Website, also sofort in allen ihren Tabs | Sonst zeigte jeder Tab etwas anderes |
| Protokolle enthalten nur Hostnamen, nie ganze Adressen | Protokolle werden weitergegeben |
| NuGet-Pakete sind mit Prüfsummen festgeschrieben, Aktionen im Release-Ablauf auf einen Commit. Die Schritte mit Schreibrechten führen keinen Code aus dem Projekt aus | Schutz der Lieferkette |
| Zertifikatsfehler zeigt die Seite von WebView2 | Sie ist geprüft und kennt Fälle wie HSTS, bei denen es kein „Trotzdem weiter“ geben darf |

## Daten

| Entscheidung | Grund |
|---|---|
| Nicht lesbare Dateien werden nie überschrieben, beschädigte beiseitegelegt. Beides meldet Echo beim Start | Lesezeichen gehen sonst still verloren |
| Eine Sicherung (`.bak`) gibt es nur für selbst angelegte Daten, nicht für Verlauf und Sitzung | Gelöschtes bliebe sonst in der Sicherung stehen |
| „Beim Beenden löschen“ umfasst Verlauf, Website-Daten und Cache, nicht Passwörter und Berechtigungen | So steht es im Schalter. Zuerst verschwinden Echos eigene Dateien, dann enden alle Seiten, dann folgt das Browser-Profil. Unfertiges Löschen wird beim nächsten Start nachgeholt |
| Beim Neustart für ein Update bleiben die Tabs auch dann erhalten | Der Nutzer beendet Echo dabei nicht |
| Echo fragt selbst „Seite verlassen?“ | Beim Schließen eines Tabs zeigt WebView2 diese Frage nicht. Gefragt wird nur, wenn der Nutzer auf der Seite etwas getan hat; antwortet sie nicht in 0,5 s, wird geschlossen. Schlafende Seiten weckt Echo dafür kurz auf. Beim Einschlafen selbst fragt es nicht: Viele Seiten räumen dann schon auf, obwohl sie offen bleiben |
| Der Verlauf behält 5000 Einträge | Schnelle Vorschläge und kleine Datei |
| „Zurücksetzen“ lässt Lesezeichen, Kacheln, den Text der Notiz, Erweiterungen und Sprache stehen | Es geht um Einstellungen, nicht um eigene Daten. Die Notiz wird dabei nur ausgeblendet |
| Die Notiz der Startseite steht unverschlüsselt in `settings.json` | Sie ist ein Merkzettel, kein Tresor; Echo schickt sie nirgendwohin |
| Eine Inkognito-Startseite zeigt das gewählte Aussehen, aber weder Name noch Notiz noch „Meistbesucht“, und lässt sich nicht anpassen, auch nicht sortieren. Verknüpfungen hinzufügen und bearbeiten geht wie bisher | Wer daneben sitzt, soll nichts Persönliches sehen. Änderungen träfen die normalen Fenster |
| Ein falscher Wert der Startseite in `settings.json` kostet nur sich selbst | Sonst gälte die ganze Datei als beschädigt |
| Bricht eine Verbindung ab, läuft der Download unter demselben Eintrag weiter | WebView2 meldet jeden der bis zu fünf Neuversuche wie einen neuen Download |

## Bedienung

| Entscheidung | Grund |
|---|---|
| Löschen fragt nicht nach, sondern bietet „Rückgängig“ an | Rückfragen klickt man weg |
| Der Stern löscht kein Lesezeichen mehr, er öffnet es zum Bearbeiten | Ein versehentlicher Klick löschte sonst |
| Bei unwiderruflichen Fragen ist „Abbrechen“ vorausgewählt | Enter darf nichts zerstören |
| Pfeiltasten in der Tab-Leiste bewegen nur den Fokus, Enter wechselt | Jeder Wechsel würde sonst schlafende Tabs laden |
| F6 springt zuerst zu einem neuen Hinweis, dann reihum durch die Bereiche | Sonst wäre „Rückgängig“ mit der Tastatur kaum zu erreichen |
| Eine Seite, die nicht reagiert, meldet ein Hinweis statt eines Dialogs | Die übrigen Tabs bleiben bedienbar |
| Strg+P und Strg+U darf eine Seite zuerst behandeln; Strg+S, Strg+T, Strg+K, Strg+D und ähnliche gehören Echo | Web-Programme drucken und unterstreichen damit, der Nutzer braucht verlässliche Browser-Kürzel. Strg+S führt WebView2 nicht selbst aus und meldet nicht, ob die Seite es behandelt hat |
| Eine Erweiterung ist entweder ein Popup, das beim Klick daneben schließt, oder rechts angedockt. Frei schwebende Fenster gibt es nicht | Sie lagen über der Seite, wanderten nicht mit und ließen sich verlieren |
| Die Fenstergröße ändert man am unsichtbaren Rahmen außerhalb des Inhalts, oben an einem schmalen Streifen | Die Webseite ist ein eigenes Fenster und behielte die Maus sonst für sich |
| Der Hintergrund der Startseite ändert sich nur auf Wunsch: Das eigene Bild bleibt gemerkt, wenn man einen anderen ausprobiert | Ausprobieren soll nichts kosten |
| Echo zeichnet das Fenstermenü selbst | Mit Mica muss das von Windows abgeschaltet sein |
| Beim ersten Start gilt die Sprache von Windows, sonst Englisch | |
| In der Ersteinrichtung gilt jede Auswahl sofort, „Überspringen“ verwirft nichts | Alles ist vorbelegt; niemand soll überlegen müssen, ob etwas verloren geht. Geht der PC mittendrin aus, macht sie beim selben Schritt weiter |
| Der erste Tab öffnet erst nach der Ersteinrichtung | Suchmaschine, Tracking-Schutz und Startverhalten gelten so schon für ihn |
| Die Ersteinrichtung hakt keinen Browser zum Import an | Echo liest erst in fremden Daten, wenn der Nutzer das will |
| Der Import liest je Browser nur ein Profil: das Standardprofil, ohne Lesezeichen dort das zuletzt geänderte | Hinter jedem Profil kann ein anderer Mensch stehen |

## Technik

| Entscheidung | Grund |
|---|---|
| .NET 10 (LTS), im Setup enthalten | Nutzer brauchen nichts zu installieren. Dafür braucht jede Sicherheitskorrektur von .NET eine neue Echo-Version |
| Erweiterungen bekommen ein Skript von Echo vorangestellt (`InternalPages/extension-compat.js`) | Für sie ist in WebView2 jeder Tab ein eigenes Fenster, auch ihr Popup. Ohne das Skript fänden sie den aktiven Tab nicht |
| Neue Tabs aus dem Popup einer Erweiterung öffnet Echo selbst; danach läuft das Popup noch höchstens drei Sekunden unsichtbar weiter. Schließt es sich selbst, endet seine Seite sofort, und an ihrer Stelle bleibt so lange eine leere | Für WebView2 sähe `tabs.create()` wie ein angeklickter Link aus. Das Popup schlösse sich beim ersten Tab, und „Alle öffnen“ käme nicht weiter. Der Hintergrund einer Erweiterung kann Echo außerdem nur über eine offene Seite um einen Tab bitten |
| Schließt sich eine Seite selbst, etwa nach einer Anmeldung, kommt die Seite nach vorne, die sie geöffnet hat | Dort geht es weiter. Der Tab daneben hat damit nichts zu tun |
| Echo meldet einen privaten Handler des WebView2-Steuerelements ab (`Services/PageClosing.cs`) | Das Steuerelement schließt sonst bei `window.close()` das ganze Fenster statt des Tabs, und eine Einstellung dafür gibt es nicht. Ein Test meldet, wenn ein Update den Handler umbenennt |
| Die WebView2-Laufzeit aktualisiert Windows, nicht Echo | Sicherheitslücken in Chromium werden ohne Echo-Update geschlossen |
| Alte Installationsdateien in `Releases/` verwaltet Git nicht mehr, auf der Festplatte bleiben sie | Sie gehören zu den GitHub-Releases |
