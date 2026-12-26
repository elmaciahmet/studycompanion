# Datenschutzrichtlinie – TU Companion

*Stand: Dezember 2026*

## 1. Allgemeines

**TU Companion** (StudyCompanion) ist eine inoffizielle, kostenlose Desktop-Anwendung für Windows für Studierende der Technischen Universität Berlin zur gebündelten Darstellung von **ISIS**, **MOSES** und **TU-Webmail**. Die Anwendung ist ein unabhängiges, nicht-kommerzielles Studierendenprojekt und steht in keiner offiziellen Verbindung zur Technischen Universität Berlin.

## 2. Verarbeitete Daten

Bei der Nutzung der App werden folgende personenbezogene Daten ausschließlich lokal auf dem Gerät des Nutzers verarbeitet:

- **Zugangsdaten und Sitzungscookies** für die Dienste der TU Berlin (Shibboleth / TU-Account)
- **Kurs-, Termin-, Abgabe- und Dokumentendaten** aus ISIS (`isis.tu-berlin.de`)
- **Stundenplan-, Studiengangs- und Prüfungsdaten** aus MOSES (`moseskonto.tu-berlin.de`)
- **E-Mail-Daten** aus TU-Webmail (`mail.tu-berlin.de` über IMAP/TLS)
- **Lokale Nutzereinstellungen**, Abgabefortschritte und ECTS-Planungen

## 3. Datenübertragung und Drittanbieter

Die App kommuniziert ausschließlich direkt mit den offiziellen Servern der TU Berlin:

- `isis.tu-berlin.de`
- `moseskonto.tu-berlin.de`
- `shibboleth.tubit.tu-berlin.de`
- `mail.tu-berlin.de`

Es gibt **kein eigenes Backend**, keine Cloud-Synchronisation durch den Entwickler, kein Tracking, keine Analyse-Tools, keine Werbung und keine Weitergabe von Daten an Dritte.

## 4. Lokale Speicherung und Sicherheit

Alle Daten werden ausschließlich lokal auf dem Gerät des Nutzers gespeichert:

- **Zugangsdaten und Sitzungscookies** (`credentials.dpapi`, `session_cookies.dpapi`) werden mit der Windows Data Protection API (DPAPI, benutzergebunden / `LOCAL=user`) verschlüsselt im lokalen Anwendungsdatenordner der App abgelegt. Nur das angemeldete Windows-Benutzerkonto kann diese entschlüsseln.
- **Einstellungen und Studienfortschritte** (`assignment_progress.json`, `ects_plan.json`, `ui_prefs.json`) werden lokal im Anwendungsdatenordner gespeichert.
- **Heruntergeladene Kursdokumente und PDFs** werden im Ordner `%USERPROFILE%\Downloads\StudyCompanion` abgelegt.

## 5. Löschung von Daten

- Durch das **Abmelden** in der App werden die gespeicherten Zugangsdaten und Sitzungscookies unmittelbar gelöscht.
- Durch die **Deinstallation** der App werden die lokalen Anwendungsdaten entfernt. Heruntergeladene Dokumente im Ordner `Downloads\StudyCompanion` bleiben erhalten und können jederzeit manuell gelöscht werden.

## 6. Kontakt

Bei Fragen zum Datenschutz oder zur Anwendung können Sie den Entwickler (**Izuuno**) über das GitHub-Repository erreichen:

- GitHub: https://github.com/elmaciahmet/studycompanion/issues
