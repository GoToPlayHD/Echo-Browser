# Offene Punkte

- [ ] **Setup und Updates signieren (Authenticode).** Braucht ein Zertifikat des Herausgebers. Bis dahin warnt Windows SmartScreen beim Setup, und Updates sind nur durch HTTPS und das GitHub-Konto geschützt.
- [ ] **Updates zusätzlich mit einem eigenen Schlüssel signieren**, der nicht bei GitHub liegt. Sonst kann, wer das GitHub-Konto übernimmt, Updates an alle verteilen.
- [ ] **ARM64-Version.** Gebaut wird nur für x64.
- [ ] **Übersicht aller gespeicherten Berechtigungen** in den Einstellungen. Bisher gibt es sie nur je Website über das Schild in der Adressleiste.
- [ ] **Strg+S in Web-Programmen.** Echo öffnet immer seinen Speicherdialog, auch wenn die Seite selbst speichern könnte. WebView2 bietet keinen Weg, das zu erkennen.
- [ ] **Tastenkürzel von Erweiterungen** (`commands`). WebView2 zeigt sie zwar an, hat sie im Test aber nicht ausgelöst.
- [ ] **Tabs im Hintergrund** (`tabs.create({ active: false })`) aus dem Hintergrund einer Erweiterung kommen nach vorne, solange weder ihr Popup noch ihre Seitenleiste offen ist. WebView2 sagt Echo dann nicht, wie der Tab gemeint war.

Bewusste Entscheidungen stehen in [docs/ENTSCHEIDUNGEN.md](docs/ENTSCHEIDUNGEN.md).
