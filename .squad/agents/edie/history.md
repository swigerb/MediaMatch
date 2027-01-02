# Edie — History

## Project Context

MediaMatch: .NET 11 WinUI 3 media renamer. Requested by swigerb. Joined 2026-12-12 for the Windows 11 Velopack test prerelease.

## Learnings

- Font size (#376): text sizes come from the type scale in `docs/type-scale.md`. WinUI cannot change XAML-loaded resource keys (E_FAIL), so `TypeRampResources` writes a code-created dictionary in the application resources, then `ThemeRefresh` toggles RequestedTheme to re-read ThemeResource. Never change an element's resources while it is in the window (even adding a merged dictionary): with an explicit Light/Dark theme WinUI then resolves colors from the Windows theme, and on the window root it fails with E_POINTER. Library sizes (`TypeRamp.LibraryKeys`) go on pages only from their constructors; `TemplateTextTypeScale` resizes SettingsCard descriptions, AppBarButton labels, InfoBar text and dialog titles.
- Theme (#386): the cached HomePage keeps VisualState ThemeResource colors (InfoBar backgrounds) after a theme change; `ThemeRefresh.RefreshWhenShown` refreshes it when shown. After a Font size change under Light, the first RequestedTheme toggle of the whole window can fail with E_POINTER while each subtree succeeds, so `ThemeRefresh` falls back to refreshing part by part.
- Check a Font size change with `winapp ui` on an isolated profile: select the Settings ComboBox item through UIA; `devtools set-property SelectedIndex` is rejected.
- Provider rows (#378, #377): put key boxes in `controls:FixedColumnPanel` with `ProviderKeyColumnStyle` (one 360 px column that shrinks in a narrow window; a StackPanel with MinWidth/MaxWidth grows with a long saved key). Cost badges come from `ProviderCosts` in `Services/ProviderCost.cs`; check a provider's own pricing page before changing one. A SettingsCard with an element Header needs an explicit AutomationProperties.Name. Nested static x:Bind paths need `Mode=OneTime, FallbackValue=''`. The Settings list loads lazily: scroll `SettingsScrollViewer` to the bottom before `scroll-into-view` on lower cards.
