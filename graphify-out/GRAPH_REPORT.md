# Graph Report - StudyCompanion  (2027-01-01)

## Corpus Check
- Corpus is ~45,737 words - fits in a single context window. You may not need a graph.

## Summary
- 1443 nodes · 3308 edges · 94 communities (54 shown, 40 thin omitted)
- Extraction: 95% EXTRACTED · 5% INFERRED · 0% AMBIGUOUS · INFERRED: 169 edges (avg confidence: 0.86)
- Token cost: 0 input · 0 output

## Community Hubs (Navigation)
- Documents Viewer XAML Shell
- ECTS Module Data Model
- Webmail View XAML Layout
- WebView2 Overlay & Cookie Capture
- PDF Canvas & Pointer Animations
- PDF Text Interaction & Selection
- Login View XAML UI
- Courses View XAML Layout
- HTML & German Date Parsing
- Shibboleth Auth Result & Cookies
- License, Privacy & Bauplan Docs
- UI Preferences & Credential Store
- Webmail Summary & Body Model
- App Icons, Logos & Splash Assets
- PDF Jump-Back & Page Input
- Shared UI Factory Controls
- PDFium Document Stream & Cache
- PDF Page Rendering & External Open
- Models, Helpers & NavKeys
- Stored Cookies & Title Normalization
- Timetable View XAML Layout
- ISIS Course Scanner & Moses ICS
- Views, Services & WinUI Controls
- ISIS Service & Document Downloads
- TU Dashboard Aggregate Data
- Moses Timetable & Recurrence
- Course Color & External SplitButtons
- NavigationView & Dispatcher Timers
- WinUI Media & WebView2 Namespaces
- Timetable View Interaction Logic
- Timetable Entry Model
- PDFium Bookmark & Outline Walking
- ECTS View XAML Layout
- ISIS Course Exam Scanning
- Exam Item Data Model
- Auth Mode & User Credentials
- WinUI Dispatching & Windowing
- Mica System Backdrop Helper
- Bauplan Heute & Timeline Mockups
- Course Color Bars & Brushes
- Document Item Data Model
- App Launch & Shell Theme/Nav
- Navigation History Stack
- Assignment Item Data Model
- TU Sync Coordinator & Auth Lifecycle
- Bauplan Kurse & PDF Mockups
- Assignments View Logic
- NewAssets UI Screenshots
- Course Item Data Model
- Settings & Help View
- AOT JSON Serialization Context
- MainWindow Navigation Items
- PDF Link Kind & Bounds Model
- Assignments View XAML Layout
- PDF Thumbnail Item Model
- ECTS View Interaction Logic
- Exams View XAML Layout
- Project SDK & NuGet Dependencies
- Study Program Detector
- PDF Sidebar Visibility & Scroll
- Exams View Rendering Logic
- PDF Outline Entry Model
- Timetable Band Layout Helper
- Moodle Enrolled Courses Args
- Bauplan Timetable Layout Prototype
- PDF Outline & Thumbnail Clicks
- PDFium Library Init & Open
- PDFium Text Selection Rects
- Moodle Action Events Args
- Application Entry Point
- Login Screen UI Concept
- External Link Mode Parsing
- Navigation InfoBadges
- MainWindow RootGrid
- App TitleBar
- Sync FontIcon
- Sync Status InfoBar
- LoginScreen Overlay
- Main NavigationView
- TitleBar SearchBox
- Main SectionHost
- Sync Icon RotateTransform
- Sync Spin Storyboard
- TitleBar ImageIconSource
- WebView Overlay Host
- AppStyles ResourceDictionary

## God Nodes (most connected - your core abstractions)
1. `DocumentsView` - 135 edges
2. `MainWindow` - 64 edges
3. `TuDashboardData` - 55 edges
4. `TuSyncCoordinator` - 51 edges
5. `UserControl` - 45 edges
6. `PdfiumInterop` - 43 edges
7. `PdfiumDocument` - 40 edges
8. `TimetableEntry` - 35 edges
9. `StudyCompanion.Models` - 32 edges
10. `DocumentItem` - 30 edges

## Surprising Connections (you probably didn't know these)
- `Bauplan: neue Oberfläche für Study Companion (v1.0.1)` --conceptually_related_to--> `StudyCompanion (TU Companion) README`  [INFERRED]
  TUCompanion-Bauplan/BAUPLAN.md → README.md
- `CredentialStore (DPAPI Credentials, Cookies & Local JSON State)` --semantically_similar_to--> `Windows DPAPI User-Bound Encryption`  [INFERRED] [semantically similar]
  README.md → PRIVACY.md
- `Next Class Day Schedule Panel` --semantically_similar_to--> `Color-Coded Session Cards (Vorlesung, Übung, Tutorium, Praktikum)`  [INFERRED] [semantically similar]
  StudyCompanion/Assets/NewAssets/Today.png → StudyCompanion/Assets/NewAssets/TimeTable.png
- `TU Berlin University Branding` --conceptually_related_to--> `StudyCompanion Red Graduation Cap & Open Book Brand Icon`  [INFERRED]
  StudyCompanion/Assets/TuLogo.png → StudyCompanion/Assets/PrimaryAppIcon.png
- `App` --inherits--> `Application`  [EXTRACTED]
  StudyCompanion/App.xaml.cs → StudyCompanion/App.xaml

## Import Cycles
- None detected.

## Communities (94 total, 40 thin omitted)

### Community 0 - "Documents Viewer XAML Shell"
Cohesion: 0.06
Nodes (40): AutoScrollOverlayCanvas, BdrAutoScrollAnchor, BdrSidebar, BtnBack, BtnMore, BtnTabOutlines, BtnTabPages, BtnZoomReset (+32 more)

### Community 1 - "ECTS Module Data Model"
Cohesion: 0.08
Nodes (30): EctsModuleItem, Credits, Grade, Id, IsUserEdited, SemesterLabel, Source, Status (+22 more)

### Community 2 - "Webmail View XAML Layout"
Cohesion: 0.07
Nodes (29): BdrDetail, BtnBackToList, ColDetail, ColList, PnlMailList, PnlState, PrgLoading, ScrlBody (+21 more)

### Community 3 - "WebView2 Overlay & Cookie Capture"
Cohesion: 0.08
Nodes (14): BtnCapture, BtnClose, PnlStarting, PrgStarting, TxtTitle, TxtUrl, UserControl, WebViewHost (+6 more)

### Community 4 - "PDF Canvas & Pointer Animations"
Cohesion: 0.08
Nodes (14): PageSlot, PdfPageSurfaceGrid, RealizedPageControl, BoundHighResBucket, BoundPageIndex, HighlightStoryboard, HighResImg, JumpHighlightBar (+6 more)

### Community 6 - "Login View XAML UI"
Cohesion: 0.07
Nodes (21): BtnLoginDirect, BtnLoginWebView, ChkRememberMe, ImgLogo, InfStatus, PnlLogoFallback, PrgBusy, PwdPassword (+13 more)

### Community 7 - "Courses View XAML Layout"
Cohesion: 0.07
Nodes (30): CmbCoursePicker, ColCourseList, PdfViewer, PnlBrowserView, PnlCourseFiles, PnlCourseList, ScrlCourseList, SplitGrid (+22 more)

### Community 8 - "HTML & German Date Parsing"
Cohesion: 0.11
Nodes (14): HtmlParsingHelper, SemesterHelper, SemesterInfo, CurrentLectureWeek, DisplayName, EndDate, ExamWindowEnd, ExamWindowStart (+6 more)

### Community 9 - "Shibboleth Auth Result & Cookies"
Cohesion: 0.13
Nodes (10): ShibbolethAuthResult, FinalUri, InvalidCredentials, Message, RequiresInteractiveLogin, Success, ShibbolethAuthService, Client (+2 more)

### Community 10 - "License, Privacy & Bauplan Docs"
Cohesion: 0.08
Nodes (26): Copyright 2026 Ahmet Elmaci, Noncommercial Purposes (Personal Uses & Noncommercial Organizations), PolyForm Noncommercial License 1.0.0, Datenschutzrichtlinie – TU Companion, Downloads\StudyCompanion Folder, Windows DPAPI User-Bound Encryption, Local-Only Data Processing (No Third-Party Backend), Official TU Berlin Servers (ISIS, MOSES, Shibboleth, Webmail) (+18 more)

### Community 11 - "UI Preferences & Credential Store"
Cohesion: 0.12
Nodes (9): UiPreferences, LinkTarget, NavigationMode, PdfViewMode, Theme, CredentialStore, AppDataDirectory, DownloadsDirectory (+1 more)

### Community 12 - "Webmail Summary & Body Model"
Cohesion: 0.11
Nodes (13): MailSummary, Date, DateText, From, FullBody, HasFullBody, IsUnread, Preview (+5 more)

### Community 13 - "App Icons, Logos & Splash Assets"
Cohesion: 0.10
Nodes (27): LockScreenLogo.scale-200.png (monochrome notebook glyph), StudyCompanion Monochrome Notebook & Checkmark Glyph, NewAssets/LockScreenLogo.scale-200.png (monochrome notebook glyph), NewAssets/OptionalMonochrome-TaskbarGlyph.jpeg (dark background taskbar glyph), NewAssets/OptionalMonochrome-TaskbarGlyph.png (transparent taskbar glyph), NewAssets/PrimaryAppIcon.png (red graduation cap & book icon), NewAssets/SplashScreen1240-600.jpg (1240x600 splash screen), NewAssets/SplashScreen.jpeg (wide splash screen with UI cards) (+19 more)

### Community 14 - "PDF Jump-Back & Page Input"
Cohesion: 0.12
Nodes (4): BtnJumpBack, TxtPageInput, PdfScrollPosition, TextBox

### Community 16 - "PDFium Document Stream & Cache"
Cohesion: 0.10
Nodes (5): PdfiumDocument, CachedTextPage, Outlines, PageCount, PageSizes

### Community 17 - "PDF Page Rendering & External Open"
Cohesion: 0.12
Nodes (5): BtnOpenExternal, MainCacheEntry, EstimatedBytes, Image, MainCacheKey

### Community 18 - "Models, Helpers & NavKeys"
Cohesion: 0.22
Nodes (3): StudyCompanion.Models, StudyCompanion.Helpers, NavKeys

### Community 19 - "Stored Cookies & Title Normalization"
Cohesion: 0.16
Nodes (9): StoredCookie, Domain, ExpiresUtc, HttpOnly, Name, Path, Secure, Value (+1 more)

### Community 20 - "Timetable View XAML Layout"
Cohesion: 0.10
Nodes (23): BdrWeekCard, BtnNextWeek, BtnPrevWeek, BtnThisWeek, ModeSelectorBar, MosesSplitHost, PnlHeader, PnlList (+15 more)

### Community 24 - "TU Dashboard Aggregate Data"
Cohesion: 0.09
Nodes (22): TuDashboardData, Assignments, Courses, CurrentSemester, DisplayName, Documents, EctsPlan, EctsSummary (+14 more)

### Community 29 - "WinUI Media & WebView2 Namespaces"
Cohesion: 0.10
Nodes (3): StudyCompanion, Page, MainPage

### Community 31 - "Timetable Entry Model"
Cohesion: 0.11
Nodes (17): TimetableEntry, CourseUrl, DayLabel, DayOfWeek, EndMinutes, EndTimeText, EventType, IsRecurringWeekly (+9 more)

### Community 32 - "PDFium Bookmark & Outline Walking"
Cohesion: 0.18
Nodes (3): PdfiumInterop, FsRectF, FsSizeF

### Community 33 - "ECTS View XAML Layout"
Cohesion: 0.15
Nodes (18): CmbTargetCredits, ColInProgress, ColPassed, ColPlanned, ColRemaining, PnlModules, SegBarGrid, TxtGpa (+10 more)

### Community 35 - "Exam Item Data Model"
Cohesion: 0.11
Nodes (18): ExamItem, CourseName, DateText, EctsCredits, ExamDate, ExamType, Grade, IsPassed (+10 more)

### Community 36 - "Auth Mode & User Credentials"
Cohesion: 0.12
Nodes (16): AuthMode, DirectShibboleth, WebViewShibboleth, UserCredentials, AutoSyncEnabled, DetectedStudyProgram, DisplayName, MosesIcsUrl (+8 more)

### Community 39 - "Bauplan Heute & Timeline Mockups"
Cohesion: 0.16
Nodes (16): Study Companion Navigation Sidebar and Titlebar Search, Next Lecture Day Schedule Preview (Montag, 28. Dezember), Three-Week Horizontal Deadline Timeline (Die naechsten drei Wochen), Heute View Mockup (Dark Theme), Upcoming Submissions Summary (Als Naechstes abgeben), Light Theme Surface and Accent Palette, Heute View Mockup (Light Theme), Course Color-Coding System Across Views (+8 more)

### Community 40 - "Course Color Bars & Brushes"
Cohesion: 0.20
Nodes (3): CourseColorHelper, UiFactory, PdfLinkHitTarget

### Community 41 - "Document Item Data Model"
Cohesion: 0.14
Nodes (12): DocumentItem, CourseName, DownloadUrl, Extension, FileName, FileSizeText, IsDownloaded, LocalPath (+4 more)

### Community 42 - "App Launch & Shell Theme/Nav"
Cohesion: 0.20
Nodes (3): PdfViewMode, Continuous, SinglePage

### Community 44 - "Navigation History Stack"
Cohesion: 0.16
Nodes (4): NavigationHistory, CanGoBack, CanGoForward, Current

### Community 45 - "Assignment Item Data Model"
Cohesion: 0.14
Nodes (14): AssignmentItem, ActionLabel, CourseName, Description, DueDate, DueText, Id, IsCompleted (+6 more)

### Community 46 - "TU Sync Coordinator & Auth Lifecycle"
Cohesion: 0.15
Nodes (7): TuSyncCoordinator, AppDataDirectory, CurrentCredentials, CurrentData, DownloadsDirectory, Ects, WebViewDataDirectory

### Community 47 - "Bauplan Kurse & PDF Mockups"
Cohesion: 0.15
Nodes (14): Study Companion Desktop App Shell (Dark), Color-Coded Course List (Alle Dateien, Analysis, Signale, Bauelemente, Messtechnik), Local vs Remote File State (Auf dem PC vs Download Action), ISIS Course Portal & Local Folder Actions (In ISIS öffnen, Ordner öffnen), Master-Detail Course & File Browser Layout, Kurse View Mockup (Dark Theme), Categorized Course Materials (Skript & Übungen Sections), Light Theme Surface & Card Contrast Pattern (+6 more)

### Community 49 - "NewAssets UI Screenshots"
Cohesion: 0.18
Nodes (13): Course List Sidebar (6 Courses, 235 Files), ISIS Course Materials & Local Sync Status (In ISIS öffnen / Auf dem PC), Master-Detail Course & File Browser Layout, Courses.png (Kurse View UI), TU Companion Top Navigation Shell (Heute, Stundenplan, Abgaben, Kurse, Prüfungen, LP-Konto, Mail), Color-Coded Session Cards (Vorlesung, Übung, Tutorium, Praktikum), MOSES Timetable Integration & Week/List View Toggle, TimeTable.png (Stundenplan Weekly View UI) (+5 more)

### Community 51 - "Course Item Data Model"
Cohesion: 0.15
Nodes (13): CourseItem, Category, CourseUrl, DetectedEcts, ExamInfoSummary, FullName, HasProgress, Id (+5 more)

### Community 52 - "Settings & Help View"
Cohesion: 0.20
Nodes (4): PnlContent, UserControl, SettingsHelpView, StackPanel

### Community 54 - "AOT JSON Serialization Context"
Cohesion: 0.18
Nodes (8): AppJsonContext, MoodleAjaxRequest, Args, Index, MethodName, UpcomingViewArgs, CategoryId, CourseId

### Community 55 - "MainWindow Navigation Items"
Cohesion: 0.31
Nodes (10): NavAbgaben, NavHeute, NavKurse, NavLp, NavMail, NavPlan, NavPruefungen, NavSync (+2 more)

### Community 56 - "PDF Link Kind & Bounds Model"
Cohesion: 0.18
Nodes (11): PdfLinkKind, ExternalUri, InternalDest, PdfPageLink, Bounds, Kind, TargetNormalizedX, TargetNormalizedY (+3 more)

### Community 57 - "Assignments View XAML Layout"
Cohesion: 0.20
Nodes (10): ModeSelectorBar, PnlGroups, SelDone, SelOpen, TxtSubtitle, UserControl, SelectorBar, SelectorBarItem (+2 more)

### Community 59 - "PDF Thumbnail Item Model"
Cohesion: 0.24
Nodes (7): PdfThumbnailItem, IsCurrentPage, PageIndex, PageNumber, PreviewHeight, PreviewWidth, Thumbnail

### Community 62 - "Exams View XAML Layout"
Cohesion: 0.25
Nodes (8): MosesSplitHost, PnlRegistered, PnlUnregistered, TxtSubtitle, UserControl, ContentPresenter, StackPanel, TextBlock

### Community 64 - "Project SDK & NuGet Dependencies"
Cohesion: 0.25
Nodes (6): net10.0-windows10.0.26100.0, bblanchon.PDFium.Win32 (162.0.8244), Microsoft.Windows.SDK.BuildTools (*), Microsoft.Windows.SDK.BuildTools.WinApp (*), Microsoft.WindowsAppSDK (*), Microsoft.NET.Sdk

### Community 66 - "PDF Sidebar Visibility & Scroll"
Cohesion: 0.25
Nodes (3): BtnToggleSidebar, ScrlPdf, ToggleButton

### Community 68 - "PDF Outline Entry Model"
Cohesion: 0.25
Nodes (7): PdfOutlineEntry, Depth, IndentMargin, PageLabel, TargetNormalizedY, TargetPageIndex, Title

### Community 69 - "Timetable Band Layout Helper"
Cohesion: 0.38
Nodes (4): BandLayout, BandPlatz, SpurPlatz, StundenplanLayout

### Community 70 - "Moodle Enrolled Courses Args"
Cohesion: 0.29
Nodes (7): EnrolledCoursesArgs, Classification, CustomFieldName, CustomFieldValue, Limit, Offset, Sort

### Community 71 - "Bauplan Timetable Layout Prototype"
Cohesion: 0.38
Nodes (4): BandLayout, BandPlatz, SpurPlatz, StundenplanLayout

### Community 72 - "PDF Outline & Thumbnail Clicks"
Cohesion: 0.40
Nodes (3): LstOutlines, LstThumbnails, ListView

### Community 75 - "Moodle Action Events Args"
Cohesion: 0.40
Nodes (5): ActionEventsArgs, LimitNum, LimitToNonSuspendedEvents, TimeSortFrom, TimeSortTo

### Community 78 - "Login Screen UI Concept"
Cohesion: 0.67
Nodes (4): Centered Dark Card Authentication Layout, Windows DPAPI Encrypted Local Credential Storage, LoginScreen.png (Shibboleth Login UI), TU Berlin tubIT / Shibboleth & Browser 2FA/SSO Login

### Community 79 - "External Link Mode Parsing"
Cohesion: 0.50
Nodes (3): ExternalLinkMode, SystemBrowser, WebView

### Community 80 - "Navigation InfoBadges"
Cohesion: 0.67
Nodes (3): BdgAssignments, BdgWebmail, InfoBadge

## Knowledge Gaps
- **331 isolated node(s):** `Current`, `CanGoBack`, `CanGoForward`, `PageCount`, `PageSizes` (+326 more)
  These have ≤1 connection - possible missing edges or undocumented components. (Counts symbols only; 455 node(s) total have ≤1 connection when file, concept and rationale nodes are included.)
- **40 thin communities (<3 nodes) omitted from report** — run `graphify query` to explore isolated nodes.

## Suggested Questions
_Questions this graph is uniquely positioned to answer:_

- **Why does `DocumentsView` connect `PDF Text Interaction & Selection` to `Documents Viewer XAML Shell`, `PDF Canvas & Pointer Animations`, `PDF Jump-Back & Page Input`, `PDFium Document Stream & Cache`, `PDF Page Rendering & External Open`, `Moses Timetable & Recurrence`, `MainWindow Keyboard Accelerators`, `NavigationView & Dispatcher Timers`, `ISIS Course Exam Scanning`, `WinUI Dispatching & Windowing`, `Course Color Bars & Brushes`, `Document Item Data Model`, `App Launch & Shell Theme/Nav`, `Navigation History Stack`, `TU Sync Coordinator & Auth Lifecycle`, `Settings & Help View`, `PDF Thumbnail Item Model`, `PDF Thumbnail Frame Styling`, `PDF Sidebar Visibility & Scroll`, `PDF Outline & Thumbnail Clicks`, `PDFium Text Selection Rects`?**
  _High betweenness centrality (0.209) - this node is a cross-community bridge._
- **Are the 2 inferred relationships involving `TuDashboardData` (e.g. with `TuSyncCoordinator.LogoutAsync()` and `TuSyncCoordinator.SyncAllAsync()`) actually correct?**
  _`TuDashboardData` has 2 INFERRED edges - model-reasoned connections that need verification._
- **What connects `Current`, `CanGoBack`, `CanGoForward` to the rest of the system?**
  _331 weakly-connected nodes found - possible documentation gaps or missing edges._
- **Should `Documents Viewer XAML Shell` be split into smaller, more focused modules?**
  _Cohesion score 0.06363636363636363 - nodes in this community are weakly interconnected._
- **Why does `TuSyncCoordinator` connect `TU Sync Coordinator & Auth Lifecycle` to `ECTS Module Data Model`, `Webmail View XAML Layout`, `WebView2 Overlay & Cookie Capture`, `PDF Text Interaction & Selection`, `Shibboleth Auth Result & Cookies`, `UI Preferences & Credential Store`, `Webmail Summary & Body Model`, `Shared UI Factory Controls`, `Models, Helpers & NavKeys`, `Stored Cookies & Title Normalization`, `ISIS Course Scanner & Moses ICS`, `ISIS Service & Document Downloads`, `TU Dashboard Aggregate Data`, `Moses Timetable & Recurrence`, `NavigationView & Dispatcher Timers`, `Timetable View Interaction Logic`, `Auth Mode & User Credentials`, `Mica System Backdrop Helper`, `Document Item Data Model`, `Settings & Help View`, `ECTS View Interaction Logic`?**
  _High betweenness centrality (0.131) - this node is a cross-community bridge._
- **Should `ECTS Module Data Model` be split into smaller, more focused modules?**
  _Cohesion score 0.07549361207897794 - nodes in this community are weakly interconnected._
- **Why does `MainWindow` connect `NavigationView & Dispatcher Timers` to `Webmail View XAML Layout`, `Shared UI Factory Controls`, `MainWindow Keyboard Accelerators`, `Course Color & External SplitButtons`, `Timetable View Interaction Logic`, `WinUI Dispatching & Windowing`, `Mica System Backdrop Helper`, `App Launch & Shell Theme/Nav`, `Navigation History Stack`, `TU Sync Coordinator & Auth Lifecycle`, `Assignments View Logic`, `Settings & Help View`, `MainWindow Settings Getters`, `MainWindow Navigation Items`, `MainWindow Auth & Color Rebuild`, `ECTS View Interaction Logic`, `Exams View Rendering Logic`, `External Link Mode Parsing`, `MainWindow RootGrid`?**
  _High betweenness centrality (0.126) - this node is a cross-community bridge._