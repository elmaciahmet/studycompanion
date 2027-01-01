# StudyCompanion (TU Companion)

A native Windows desktop study companion for **TU Berlin** students that brings **ISIS**, **MOSES**, and **TU-Webmail** together in one fast, Fluent 2 WinUI 3 app.

> **Unofficial Project:** StudyCompanion is an independent, non-commercial student project and is not affiliated with or endorsed by Technische Universität Berlin.

## Features

- **Unified Dashboard** — Overview of your current semester, sync status, upcoming deadlines, and quick access across all services.
- **Timetable & MOSES** — Syncs your schedule (iCal/HTML) and detects your study program from `moseskonto.tu-berlin.de`.
- **Courses & ISIS** — Lists your enrolled courses from `isis.tu-berlin.de` with automatic current-semester detection.
- **Assignments & Deadlines** — Pulls upcoming ISIS action events and lets you track completion progress locally.
- **Exams** — Combines registered exams and passed historical exams from MOSES with exam candidates detected in ISIS courses.
- **ECTS & Progress** — Automatically merges passed exams, registered exams, and current-semester ISIS courses into an editable credit plan with automatic target ECTS suggestions.
- **PDFs & Documents** — Scans current-semester ISIS courses and folders for course materials and saves downloads to `Downloads\StudyCompanion`.
- **TU-Webmail** — Connects directly to `mail.tu-berlin.de:993` over IMAP/TLS to view unread counts, inbox summaries, and message bodies.
- **Shibboleth & MFA Support** — Supports direct Shibboleth login as well as an interactive embedded WebView login flow when Entra ID, 2FA, or WebAuthn is required.
- **Search & Keyboard Navigation** — Global search bar (`Ctrl+F`) across ISIS, MOSES, PDFs, and emails, plus `Alt+Left` / `Alt+Right` navigation history.
- **Native Windows UI** — Built with WinUI 3 and Fluent 2 design principles, supporting both light and dark system themes.

## Privacy & Local Storage

StudyCompanion communicates **directly** with TU Berlin services (`isis.tu-berlin.de`, `moseskonto.tu-berlin.de`, `shibboleth.tubit.tu-berlin.de`, and `mail.tu-berlin.de`). There is no third-party backend or cloud sync.

All local data is stored in the app's local data folder (MSIX `LocalFolder` when packaged, or `%LocalAppData%\StudyCompanion` when unpackaged):

- `credentials.dpapi` & `session_cookies.dpapi` — Encrypted using Windows DPAPI (`LOCAL=user`) so only your Windows account can decrypt them. Cleared when you log out.
- `assignment_progress.json`, `ects_plan.json`, `ui_prefs.json` — Local study tracking and UI preferences.
- `%USERPROFILE%\Downloads\StudyCompanion` — Downloaded course documents and PDFs.

## Tech Stack

- **.NET 10** (`net10.0-windows10.0.26100.0`)
- **WinUI 3 / Windows App SDK** (packaged MSIX app)
- **Targets:** `x64`, `x86`, `ARM64`
- **Minimum OS:** Windows 10 version 1809 (`10.0.17763.0`)
- **UI Language:** German (`de-DE`)

## Project Structure

```text
StudyCompanion/
├── Assets/                # App icons, tiles, splash screen, and logos
├── Properties/            # Launch settings and publish profiles (x64, x86, arm64)
├── Services/
│   ├── CredentialStore.cs       # DPAPI-encrypted credentials, cookies & local JSON state
│   ├── EctsService.cs           # ECTS plan merging and summary calculation
│   ├── IsisCourseScanner.cs     # Per-course and folder scanning for documents/exams
│   ├── IsisService.cs           # ISIS courses, action events & calendar sync
│   ├── MosesService.cs          # MOSES profile, timetable & exam sync
│   ├── ShibbolethAuthService.cs # Shibboleth auth flow and cookie management
│   ├── TuSyncCoordinator.cs     # Coordinates login, session restore & full sync
│   └── WebmailService.cs        # Direct IMAP/TLS client for TU-Webmail
├── Styles/
│   └── AppStyles.xaml     # Shared Fluent 2 styles and theme resources
├── Views/                 # XAML views for Dashboard, Courses, Exams, ECTS, Webmail, etc.
├── App.xaml(.cs)          # Application entry point
├── MainWindow.xaml(.cs)   # TitleBar, NavigationView shell & page routing
└── Package.appxmanifest   # MSIX packaging manifest
```

## Getting Started

### Prerequisites

- Windows 10 (1809+) or Windows 11
- [.NET 10 SDK](https://dotnet.microsoft.com/download)
- Visual Studio with the **Windows application development** workload (recommended for building and debugging MSIX packages)

### Build & Run

**Option 1 — Visual Studio**

1. Open `StudyCompanion.slnx`.
2. Select your platform (`x64`, `x86`, or `ARM64`).
3. Build and run the `StudyCompanion` project.

**Option 2 — .NET CLI**

The project uses `Microsoft.Windows.SDK.BuildTools.WinApp`, which enables `dotnet run` for packaged WinUI 3 apps:

```powershell
dotnet run --project StudyCompanion/StudyCompanion.csproj
```

Publish profiles for `win-x64`, `win-x86`, and `win-arm64` are available under `StudyCompanion/Properties/PublishProfiles/`.

## License

Code in this repository is licensed under the PolyForm Noncommercial License 1.0.0 (see [`LICENSE.txt`](LICENSE.txt)). Documentation and media are licensed under CC BY-NC 4.0.

For commercial licensing inquiries, contact: hundert011@outlook.de