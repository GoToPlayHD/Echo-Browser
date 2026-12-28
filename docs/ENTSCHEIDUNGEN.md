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
| Protokolle enthalten nur Hostnamen, nie ganze Adressen | Protokolle werden weitergegeben |
| NuGet-Pakete sind mit Prüfsummen festgeschrieben, Aktionen im Release-Ablauf auf einen Commit. Der Schritt mit Schreibrechten führt keinen Code aus dem Projekt aus | Schutz der Lieferkette |
| Zertifikatsfehler zeigt die Seite von WebView2 | Sie ist geprüft und kennt Fälle wie HSTS, bei denen es kein „Trotzdem weiter“ geben darf |

## Daten

| Entscheidung | Grund |
|---|---|
| Nicht lesbare Dateien werden nie überschrieben, beschädigte beiseitegelegt. Beides meldet Echo beim Start | Lesezeichen gehen sonst still verloren |
| Eine Sicherung (`.bak`) gibt es nur für selbst angelegte Daten, nicht für Verlauf und Sitzung | Gelöschtes bliebe sonst in der Sicherung stehen |
| „Beim Beenden löschen“ umfasst Verlauf, Website-Daten und Cache, nicht Passwörter und Berechtigungen | So steht es im Schalter. Unfertiges Löschen wird beim nächsten Start nachgeholt |
| Beim Neustart für ein Update bleiben die Tabs auch dann erhalten | Der Nutzer beendet Echo dabei nicht |
| Echo fragt selbst „Seite verlassen?“ | Beim Schließen eines Tabs zeigt WebView2 diese Frage nicht. Gefragt wird nur, wenn der Nutzer auf der Seite etwas getan hat; antwortet sie nicht in 0,5 s, wird geschlossen |
| Der Verlauf behält 5000 Einträge | Schnelle Vorschläge und kleine Datei |
| „Zurücksetzen“ lässt Lesezeichen, Kacheln, Erweiterungen und Sprache stehen | Es geht um Einstellungen, nicht um eigene Daten |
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
| Strg+P, Strg+S und Strg+U darf eine Seite zuerst behandeln; Strg+T, Strg+K, Strg+D und ähnliche gehören Echo | Web-Programme brauchen Drucken und Speichern, der Nutzer braucht verlässliche Browser-Kürzel |
| Echo zeichnet das Fenstermenü selbst | Mit Mica muss das von Windows abgeschaltet sein |
| Beim ersten Start gilt die Sprache von Windows, sonst Englisch | |

## Technik

| Entscheidung | Grund |
|---|---|
| .NET 10 (LTS), im Setup enthalten | Nutzer brauchen nichts zu installieren. Dafür braucht jede Sicherheitskorrektur von .NET eine neue Echo-Version |
| Die WebView2-Laufzeit aktualisiert Windows, nicht Echo | Sicherheitslücken in Chromium werden ohne Echo-Update geschlossen |
| Alte Installationsdateien in `Releases/` verwaltet Git nicht mehr, auf der Festplatte bleiben sie | Sie gehören zu den GitHub-Releases |
