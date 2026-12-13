# Project instructions

- Use the SDK on D: and run build commands through scripts/dev.ps1. Project-owned caches, temporary files, and outputs belong in .local and artifacts.
- Keep app startup in App, window and frame setup in MainWindow, and page content in the page XAML. Keep application logic independent of the window when it grows beyond a page.
- Update Directory.Packages.props and regenerate packages.lock.json with scripts/dev.ps1 UpdateLock when changing dependencies.
- Verify changes with scripts/dev.ps1 Build. Use scripts/dev.ps1 Run for changes that affect the desktop UI and scripts/dev.ps1 Publish for changes that affect deployment.
