# Bauplan: neue Oberfläche für Study Companion

Dieser Plan ordnet die Oberfläche neu: Seiten, Schaltflächen, Abstände, helles und dunkles Windows-Design, neues Symbol. Grundlage ist die Version 1.0.1. Die Klassennamen stammen aus dieser Version und können in deinem aktuellen Quellcode anders heißen.

**Nicht Teil des Plans:** Anmeldung, Abgleich, ISIS-, MOSES- und Mail-Zugriff. Alles unter `Services` bleibt, wie es ist.

**Dateien in diesem Ordner**
- `bilder/`: zehn Entwürfe, fünf Seiten je in Hell und Dunkel. Sie sind gezeichnet und zeigen erfundene Daten.
- `Layout.cs`: getestete Rechenregeln für das Drei-Wochen-Band und den Stundenplan.

## 1. Grundsätze

1. **Nativ bleiben.** Nur WinUI-Steuerelemente, keine Webseite als Oberfläche. PDFs zeichnet weiter `Windows.Data.Pdf`.
2. **Windows gibt die Farben vor.** Hell, Dunkel oder wie im System, mit der Akzentfarbe des Nutzers und Mica wie bisher.
3. **Jede Aktion hat genau einen Platz.** Kein Knopf kommt doppelt vor.
4. **Klick auf die Zeile öffnet.** Seltenes steckt im Menü „…“ und im Rechtsklick.
5. **Eine Liste ist eine Karte.** Zeilen trennt eine dünne Linie, nicht je eine eigene Karte.

## 2. Navigation

Aus neun Einträgen plus Aktionen werden sieben Seiten. Die Namen sind kurz und beschreiben, was man findet.

| Bisher | Neu | Zeichen (Segoe Fluent Icons) |
|---|---|---|
| Dashboard | **Heute** | `E80F` |
| Stundenplan & MOSES | **Stundenplan** | `E787` |
| Abgaben & Aufgaben | **Abgaben** | `E9D5` |
| Kurse & ISIS, PDFs & Dokumente | **Kurse** (zusammengelegt) | `E7BE` |
| Prüfungen & Klausuren | **Prüfungen** | `E7C3` |
| ECTS & Fortschritt | **LP-Konto** | `E9D2` |
| TU-Webmail | **Mail** | `E715` |
| Einstellungen, Hilfe | **Einstellungen** (unten) | `E713` |

- Zahlen (`InfoBadge`) nur bei Abgaben (offen) und Mail (ungelesen). Bei Prüfungen und LP verlangt die Zahl keine Handlung, dort entfällt sie.
- `PaneDisplayMode="Auto"`, Breite offen 236. In schmalen Fenstern klappt die Leiste auf Zeichen zusammen. Die Einstellung „Navigation oben“ bleibt.
- `SwitchSection` vergleicht heute Anzeigetexte. Stell zuerst auf feste Schlüssel um (`heute`, `plan`, `abgaben` …), sonst bricht das Umbenennen die Navigation und die Links vom Dashboard.

## 3. Wohin jede Schaltfläche kommt

| Schaltfläche | Bisher | Neu |
|---|---|---|
| Aktualisieren (`BtnSyncNow`) | Kopfzeile und Navigation | nur unten in der Navigation: Zeichen plus „Aktualisiert 19:15 Uhr“, dreht sich während des Abgleichs |
| Auto-Sync (`TglAutoSync`) | Kopfzeile | Einstellungen |
| Semester (`TxtSemesterPill`) | eigenes Feld im Kopf | Unterzeile des Seitentitels |
| Abmelden | Navigation und Einstellungen | nur Einstellungen, Gruppe „Konto“ |
| Name, Studiengang, Bild | Navigation | Einstellungen, Gruppe „Konto“ |
| Suche | Titelleiste | bleibt dort, mittig, Breite 420, `Strg+F` |
| Zurück | Titelleiste | bleibt dort, dazu Alt+Links und Maustaste |
| Vorwärts (`BtnForward`) | Titelleiste | als Knopf weg, Alt+Rechts und Maustaste bleiben |
| „Alle ansehen“ je Dashboard-Karte | sechsmal | weg, die Überschrift der Gruppe ist anklickbar |
| „Ansehen“ je Datei | jede Zeile | weg, Klick auf die Zeile öffnet |
| „Abgabe öffnen“ | jede Karte | weg, Klick auf die Zeile öffnet ISIS |
| Fortschritts-Regler | jede Abgabe, auch im Dashboard | Kästchen „Erledigt“, siehe Abschnitt 5 |

**Fester Aufbau jeder Seite:** Titel oben links, darunter eine graue Unterzeile. Schaltflächen der Seite rechts auf Höhe des Titels, höchstens drei. Reihenfolge von links: Blättern, Aktion, Umschalter. Eine Akzent-Schaltfläche (`AccentButtonStyle`) nur dort, wo die Seite eine klare Hauptaktion hat, zum Beispiel „Anmelden“ oder „Speichern“.

## 4. Hell und Dunkel

Keine festen Farbwerte im Code. Nimm die Windows-Ressourcen mit `{ThemeResource …}`, dann stimmen Hell, Dunkel und Kontrastdesign von selbst.

| Zweck | Ressource |
|---|---|
| Hintergrund Fenster und Navigation | Mica (wie bisher in `BackdropHelper`) |
| Fläche des Inhalts | `LayerFillColorDefaultBrush` |
| Karte und ihr Rand | `CardBackgroundFillColorDefaultBrush`, `CardStrokeColorDefaultBrush` |
| Linie zwischen Zeilen | `DividerStrokeColorDefaultBrush` |
| Text, Nebentext | `TextFillColorPrimaryBrush`, `TextFillColorSecondaryBrush` |
| Heute, jetzt, ausgewählt | `AccentFillColorDefaultBrush` |
| Heute fällig oder überfällig | `SystemFillColorCriticalBrush` |
| Zeile unter der Maus | `SubtleFillColorSecondaryBrush` |

Einzige eigene Farben sind die **Kursfarben**. Jeder Kurs behält seine Farbe auf allen Seiten. Sie erscheinen nur als 3 px breiter Strich und als blasse Fläche im Stundenplan, nie als Textfarbe. Leg sie in `App.xaml` unter `ThemeDictionaries` mit den Schlüsseln `Light` und `Dark` an:

| Kurs | Hell | Dunkel |
|---|---|---|
| 1 Gold | `#B07A00` | `#F2C661` |
| 2 Pink | `#B4417A` | `#F29AC0` |
| 3 Blau | `#2B6CB0` | `#7FBDF5` |
| 4 Orange | `#C2571A` | `#F5A673` |
| 5 Violett | `#6B4FBB` | `#BDA8F7` |

Ab dem sechsten Kurs beginnt die Reihe von vorn. Im Kontrastdesign nimmst du statt der Kursfarbe die Textfarbe.

**Maße:** Seitenrand 36 links und rechts, 26 oben. Abstand zwischen Gruppen 22, zwischen Überschrift und Karte 8. Ecken: Karte 8, Knopf 4. Zeilenhöhe rund 56, Knopfhöhe 32.
**Schrift:** `TitleTextBlockStyle` für den Seitentitel, `BodyStrongTextBlockStyle` für Gruppen und Zeilentitel, `CaptionTextBlockStyle` für Nebentext. Nichts unter 12 px. Der Stundenplan nutzt heute 10 und 11.

## 5. Die Seiten

### Heute (`bilder/1-heute-*.png`)
Ersetzt die Kacheln und sechs Karten durch drei Fragen: Was kommt? Was muss ich abgeben? Wo muss ich hin?
1. **Drei-Wochen-Band** über die ganze Breite: 21 Tage ab heute, Wochenenden leicht abgesetzt, heute in Akzentfarbe. Abgaben, Prüfungen und Anmeldefristen liegen als Fahnen auf ihrem Tag, Regeln in `Layout.cs` (`BandLayout`). Klick öffnet den Eintrag, der Tooltip zeigt Titel und Uhrzeit.
2. **Als Nächstes abgeben**, links (3 Teile breit): höchstens fünf offene Abgaben, die nächste zuerst.
3. **Nächster Tag mit Terminen**, rechts (2 Teile breit). Läuft heute noch etwas, steht dort „Heute“.

Unter etwa 760 Breite stehen 2 und 3 untereinander. LP, Dateien und Mails haben eigene Seiten und entfallen hier.

### Stundenplan (`bilder/2-stundenplan-*.png`)
- Rechts oben: Woche zurück, „Diese Woche“, Woche vor, Umschalter Woche/Liste.
- Spalten teilen sich die Breite. Heute haben die Blöcke fest 136, deshalb bleibt in breiten Fenstern Platz leer.
- **Gleichzeitige Termine stehen nebeneinander.** Heute liegen sie übereinander. Regeln in `Layout.cs` (`StundenplanLayout`).
- Samstag und Sonntag erscheinen nur, wenn dort etwas liegt. Beginnt etwas vor 8 oder endet nach 20 Uhr, wächst das Raster mit.
- Blockfläche: Kursfarbe mit 20 % Deckkraft über der Karte. Inhalt: Kurs, Art, Raum.
- Eine Linie in Akzentfarbe zeigt die aktuelle Uhrzeit.
- Klick auf einen Block öffnet ein `Flyout` am Block, statt eines festen Feldes unter dem Plan.

### Abgaben (`bilder/3-abgaben-*.png`)
- Gruppen: „Frist vorbei“, „Nächste sieben Tage“, „Später“. Leere Gruppen entfallen.
- Umschalter Offen/Erledigt rechts oben.
- **„Erledigt“ ist ein eigenes Häkchen** und heißt nicht „abgegeben“. Der Regler setzt heute bei 100 % das Feld `IsSubmitted`, obwohl in ISIS nichts liegen muss. Wenn du den Prozentwert magst, leg ihn ins Menü „…“.

### Kurse (`bilder/4-kurse-*.png`)
- Links die Kurse mit Farbstrich, ganz oben „Alle Dateien“. Damit entfällt die eigene Seite für PDFs.
- Rechts der gewählte Kurs, Dateien nach Abschnitt. Status rechts: „Auf dem PC“ oder Zeichen zum Laden.
- Menü „…“: Im Programm öffnen, Im Ordner zeigen, Neu laden.
- Unter etwa 700 Breite wird die Kursliste zu einer `ComboBox` über den Dateien.

### PDF-Anzeige (`bilder/5-pdf-*.png`)
- Füllt den ganzen Inhalt. Eine Leiste: links Zurück und Titel, mittig Seite und Zoom, rechts „Im Programm öffnen“ und „…“.
- `Esc` schließt, `Strg` plus Mausrad zoomt, Bild auf/ab blättert.

### Prüfungen, LP-Konto, Mail, Einstellungen
Dafür gibt es keine Entwürfe, sie folgen denselben Regeln.
- **Prüfungen:** zwei Gruppen, „Angemeldet“ und „Noch nicht angemeldet“. Rechts Termin, darunter die nächste Frist.
- **LP-Konto:** oben große Zahl „33 von 180 LP“ und Schnitt, darunter ein Balken in drei Teilen (bestanden, laufend, geplant), dann die Module als Liste. „Modul eintragen“ rechts oben.
- **Mail:** Liste links, Nachricht rechts, unter 700 Breite nacheinander.
- **Einstellungen:** Gruppen Darstellung (System, Hell, Dunkel), Abgleich, Dateien, Konto, Hilfe.

## 9. Reihenfolge

Nach jedem Schritt bauen, starten, in Hell und Dunkel ansehen, dann committen.

1. Sprache entscheiden (Abschnitt 8).
2. Symbol einsetzen (Abschnitt 7).
3. Feste Schlüssel für die Navigation, dann Navigation und Kopfzeile umbauen (Abschnitte 2 und 3).
4. Farben auf Windows-Ressourcen, Kursfarben anlegen (Abschnitt 4).
5. Heute, dann Stundenplan. `Layout.cs` nach `Helpers` übernehmen.
6. Abgaben, dann Kurse mit PDF-Anzeige.
7. Prüfungen, LP-Konto, Mail, Einstellungen.
8. Links im normalen Browser öffnen (Abschnitt 6).

**Fertig ist es, wenn**
- jede Seite in Hell, Dunkel und Kontrastdesign lesbar ist,
- bei 1280 × 800 und 820 × 600 nichts abgeschnitten ist,
- zwei gleichzeitige Termine nebeneinander stehen,
- alles mit Tab und Enter erreichbar ist und Zeichen-Knöpfe einen Namen haben (`AutomationProperties.Name`),
- Anmeldung und Abgleich arbeiten wie vorher.

## 10. Startaufträge für Gemini


**Für Schritt 1 (Carbon):**
> Lies BAUPLAN.md, Abschnitte 1, 4, 5 „Heute“ und 8, und sieh dir bilder/1-heute-hell.png und bilder/1-heute-dunkel.png an. Bau nur diese eine Seite als eigenes Rust-Projekt mit windows-reactor und festen Beispieldaten, in einem neuen Ordner neben der App. Lies vorher die aktuelle Anleitung der Bibliothek, sie ändert sich noch. Ändere nichts an der bestehenden App. Miss am Ende Programmgröße und Arbeitsspeicher und nenn mir ehrlich, was nicht ging.

**Für jeden weiteren Schritt (Neon):**
> Lies BAUPLAN.md und mach nur Schritt [Nummer] aus Abschnitt 9. Sieh dir zuerst die passenden Bilder und den vorhandenen Code an. Ändere nichts unter Services. Bau und starte die App danach, prüf sie in Hell und Dunkel und zeig mir, was du geändert hast. Wenn der Plan nicht zum Code passt, frag nach, statt zu raten.
