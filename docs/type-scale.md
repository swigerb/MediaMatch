# Type scale and the Font size setting

Settings > Appearance > **Font size** (Small, Medium, Large, Extra large) changes the size of all text
and icons in the Windows app, both at startup and immediately when the user changes it. This
guide explains how the text sizes work and which sizes to use when you add or change XAML in
`src/MediaMatch.App`.

## Rule

Never give text or an icon a fixed size. Do not write `FontSize="13"`, or
`FontSize="{StaticResource …}"`, in `src/MediaMatch.App`. Instead:

1. Give text a **text style**. This is the normal choice.
2. If the text can't use a style (a control, a `Run`, a `FontIcon`, or a `Setter`), read a **type scale key** through
   `ThemeResource`, for example `FontSize="{ThemeResource BodyTextBlockFontSize}"`.
3. Plain text with no style and no size inherits the size of the control around it, and that size already follows
   the setting.

The UX static audit reports a `hardcoded-font-size` finding for a fixed size, and
`TypeRampTests.WindowsAppXaml_FontSizes_ComeFromTheTypeScale` fails the build. The Uno heads
(`src/MediaMatch.App.Linux`, `.macOS`, `.Web`) don't have this setting, so the rule doesn't
apply to them.

## Text styles

| Use for | Style | Medium size | Extra large |
|---|---|---|---|
| Secondary text, hints, metadata, counts | `CaptionTextBlockStyle` | 12 | 15 |
| Normal text | `BodyTextBlockStyle` | 14 | 18 |
| Labels, column headers, emphasis | `BodyStrongTextBlockStyle` | 14 | 18 |
| Lead text | `BodyLargeTextBlockStyle` | 18 | 23 |
| Section headings | `SubtitleTextBlockStyle` | 20 | 26 |
| Page titles | `TitleTextBlockStyle` | 28 | 36 |
| Empty-state headlines | `TitleLargeTextBlockStyle` | 40 | 51 |
| Hero numbers | `DisplayTextBlockStyle` | 68 | 87 |

`App.xaml` overrides these Windows styles so that they read their size through `ThemeResource`. A
style `BasedOn` one of them follows the setting too. If you write your own `Style` with a
`FontSize` setter, the setter must also use `ThemeResource`.

## Type scale keys

Use these keys only when a text style doesn't fit. Each one resizes with the setting in proportion
to the base size: Small 12, Medium 14, Large 16, Extra large 18.

| Key | Medium | Use for |
|---|---|---|
| `ControlContentThemeFontSize` | 14 | A control's own text, such as a `NavigationView` or pane, when it needs the base size set |
| `CaptionTextBlockFontSize` … `DisplayTextBlockFontSize` | as above | The same sizes as the text styles, for `Run`, `Span` or a control |
| `MediaMatchIconTinyFontSize` | 10 | Chevrons and glyphs inside small badges |
| `MediaMatchIconSmallFontSize` | 12 | Icons next to caption text |
| `MediaMatchIconFontSize` | 14 | Icons next to body text and in buttons |
| `MediaMatchIconMediumFontSize` | 16 | Command and toolbar icons |
| `MediaMatchIconLargeFontSize` | 20 | Icons next to section headings |
| `MediaMatchIconExtraLargeFontSize` | 24 | Large status icons |
| `MediaMatchPlaceholderIconFontSize` | 32 | Placeholder artwork glyphs |
| `MediaMatchEmptyStateIconFontSize` | 36 | Empty-state icons |
| `MediaMatchEmptyStateLargeIconFontSize` | 48 | Large empty-state icons |
| `MediaMatchSmallCodeFontSize` | 11 | Dense monospace text (log timestamps, code chips) |
| `MediaMatchBadgeFontSize` | 10 | Text inside small pills and badges |

To add a size, add the key to `TypeRamp.DefaultSizes` (`src/MediaMatch.App/Services/TypeRamp.cs`)
and to the type scale dictionary in `App.xaml` with the same Medium value.
`TypeRampTests.AppXaml_TypeScaleDictionary_HoldsTheMediumSizes` checks that the two match.

## How it works

- `TypeRamp` calculates every key's size for a setting: the Medium size × base ÷ 14, rounded to a
  whole pixel.
- `App.xaml` holds the Medium sizes in a type scale dictionary after `XamlControlsResources`.
  WinUI can't change keys loaded from XAML, so at startup, before the main window exists,
  `TypeRampResources.Apply` merges a dictionary created in code after it. When the setting
  changes, it writes the new sizes into that dictionary, resizes the template parts described
  below, and makes the window read its `ThemeResource` values again (`ThemeRefresh.Refresh`).
- Change sizes only in the application resources while the window is open. Changing the
  resources of an element that is in the window, even adding a dictionary to them, makes WinUI
  take theme colors from the Windows theme instead of the app's Light or Dark setting at the
  next theme change. On the window root the change fails with E_POINTER.
- Pages kept in the navigation cache (Rename, Episodes, Subtitles and Tools) miss both Font size
  and theme changes: `ThemeResource` values, and colors that templates set in visual states such
  as the InfoBar background, keep their old values. `ThemeRefresh.RefreshWhenShown` in
  `MainWindow.NavFrame_Navigated` refreshes such a page the next time it is shown.
- Controls from other libraries look up their own defaults before the application resources, but
  they check the resources of the elements above them first. `TypeRamp.LibraryKeys` lists the
  sizes a library also defines, such as the Community Toolkit `SettingsCardDescriptionFontSize`.
  A page that shows such controls, and any element that merges a library dictionary (the Settings
  `ProviderCardsFooter`), calls `TypeRampResources.AttachTo` in the page constructor, before it
  is shown; `TypeRampTests` checks that. That copy is never changed, so `TemplateTextTypeScale`
  sets the size of the setting card descriptions on a page that stays open through a change.- Some Windows templates use fixed sizes: command bar button labels, InfoBar title and message, and the ContentDialog
  title. The attached property `TemplateTextTypeScale.IsEnabled` resizes those template parts. `App.xaml` turns it on
  for `AppBarButton`, `AppBarToggleButton` and `InfoBar`, and `DialogService` turns it on for dialogs. If you write
  your own style for one of these controls, base it on the implicit style or set the property yourself.
- `NumberBox` passes its own size to its header, so an implicit style gives it
  `ControlContentThemeFontSize`.

## Checking a change

Set Font size to Extra large in Settings and open the screen you changed. Its text should be about
28% larger than at Medium (14 → 18). It should not clip at the minimum window size (520 × 640) or
when maximized. Check again after restarting the app.
