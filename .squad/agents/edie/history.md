# Edie — History

## Project Context

MediaMatch: .NET 11 WinUI 3 media renamer. Requested by swigerb. Joined 2026-12-12 for the Windows 11 Velopack test prerelease.

## Learnings

- Font size (#376): text sizes come from the type scale in `docs/type-scale.md`. WinUI cannot change XAML-loaded resource keys (E_FAIL), so `TypeRampResources` replaces a merged dictionary and toggles RequestedTheme to re-read ThemeResource. Toolkit SettingsCard, AppBarButton labels, InfoBar text and dialog titles need `AttachTo` or `TemplateTextTypeScale`.
- Check a Font size change with `winapp ui` on an isolated profile: select the Settings ComboBox item through UIA; `devtools set-property SelectedIndex` is rejected.
