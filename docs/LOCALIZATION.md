---
title: Translating PhotoRecull
---

# Translating PhotoRecull

The app's text is in `.resx` files, one per language:
- **Core:** `src/PhotoRecull.Core/Localization/Strings.resx`, the text Core makes itself, such as review captions, sizes, dates and why a photo was skipped.
- **The app:** `src/PhotoRecull.App/Localization/Strings.resx`, everything else the Windows app shows.

A translation is a copy of a file named for its language, such as `Strings.de.resx` or `Strings.uk.resx`, with each `<value>` translated. The app shows Windows' display language, and falls back to English for any string a translation leaves out.

The command line stays in English.

## Languages

| Language | File | Status |
|---|---|---|
| English | `Strings.resx` | Source |
| Pseudo (longer text) | `Strings.qps-ploc.resx` | Generated, for testing |
| Pseudo (mirrored) | `Strings.qps-plocm.resx` | Generated, for testing |

When a language is added, its row says how it was made and checked:
- **Reviewed:** a fluent speaker read every screen.
- **Partly reviewed:** a speaker checked the main screens.
- **Machine-translated:** not yet read by a fluent speaker. Corrections are welcome as a GitHub issue or a pull request.

The planned order is in [issue #68](https://github.com/mykolad/photo-recull/issues/68).

## Rules for strings

- **Every English string has a comment:** where it appears, what it does, and what each `{0}` is. A test fails without one.
- **Placeholders stay as they are:** `{0}` and `{0:N0}`. A translation can move them, but must keep the same ones. A test checks this.
- **Counts: a label where it reads well, plural forms where a sentence reads better.**
  - **Label and number** for counts in stats, lists, tables and summaries: "Files staged: 12", "Space freed: 1.2 GB". There's one string per language, with no plural forms, and it's shorter.
  - **Plural forms** for sentences, which are mostly where people decide what to do:
    - dialog titles: "Delete 5 photos?";
    - buttons: "Stage 12 files";
    - review captions: "1 stays · 4 go";
    - notifications: "3 photos couldn't be moved".

  Each plural string costs every translation one string per form its language has: one in Japanese, four in Ukrainian and Polish, six in Arabic. So a count that reads as well with a label gets one.
- **Plurals have one string per plural form:** `Key_one`, `Key_few`, `Key_many`, `Key_other`, with the count as `{0}`.
  - English needs `_one` and `_other`.
  - Ukrainian and Polish need `_one`, `_few`, `_many` and `_other`.
  - Spanish, French, Italian and Portuguese need `_one`, `_many` (for whole millions: "1 000 000 de photos") and `_other`.
  - Japanese needs only `_other`.

  The forms come from Unicode CLDR (`PluralRules.cs`), and a test checks that each language has the forms it needs.
- **`Pattern_` keys are .NET date patterns, not text:** `d MMM yyyy` writes "6 Jul 2026". Reorder and punctuate them the way the language writes dates: German `d. MMM yyyy`. Keep the letters.
- **Short words need context:** "Stage", "Keep" and "Review" can be verbs, nouns or buttons. The comment says which.

In code, strings come from `AppText.Strings`:
- `Get("Key")`
- `Format("Key", value)`
- `Plural("Key", count)`

In XAML, write `{l:Loc Key=Key}`, with `xmlns:l="using:PhotoRecull.App.Localization"`. A test checks that every key used exists.

## Trying a language without changing Windows

Set `PHOTORECULL_UI_LANGUAGE` before starting the app:

```powershell
$env:PHOTORECULL_UI_LANGUAGE = 'qps-ploc'; dotnet run --project src/PhotoRecull.App
```

- **`qps-ploc`:** accented English, 40% to 100% longer, in brackets: `[Ļîƀŕåŕý ~~~~~~~]`. Text that's cut off, or a bracket that's missing, shows where a translation won't fit.
- **`qps-plocm`:** the same, with the layout mirrored, as Arabic or Hebrew would be.
- **A real language:** use its name, such as `de` or `uk`.

The pseudo-language files are generated from English. After changing English, run the tests once with `PHOTORECULL_UPDATE_PSEUDO=1` to rewrite them; a test fails while they're out of date.

## Glossary

Names of things in other products' interfaces must match what the user sees in their own Windows, OneDrive and Synology exactly, or they can't find them.

Look each one up when adding a language:
- Microsoft's terms: the Microsoft Terminology Collection. Its search site, the Language Portal, closed in 2023, but the collection is still downloadable as a `.tbx` file per language, from Microsoft's language resources.
- Synology's terms: Synology's own help pages in that language.

Add a column for each language as it's translated, with the source.

**Other products' names:**

| English | Where it appears |
|---|---|
| Recycle Bin | Windows' Recycle Bin |
| File Explorer | Windows |
| Pictures | Windows' Pictures folder |
| Camera Roll | OneDrive's folder for phone uploads, under Pictures |
| OneDrive | Product name, not translated |
| Google Photos | Product name, not translated |
| Photos Picker | Google's window for choosing photos |
| Google Takeout | Product name, not translated |
| Synology Photos | Product name, not translated |
| Shared Folder | Synology DSM, Control Panel |
| Enable Recycle Bin | Synology DSM, a shared folder's settings |
| `#recycle`, `@Recycle` | Folder names on a NAS, never translated |
| Microsoft Store | Product name, Microsoft translates its surroundings |

**PhotoRecull's own words** (choose one translation for each, and use it everywhere):

| English | Meaning |
|---|---|
| cleanup | One date range, cleaned up in the backups |
| target | A backup folder PhotoRecull cleans up |
| pick | The photos chosen in the Photos Picker |
| stage | Move photos to a review folder, from which they can be moved back |
| keep | Mark a photo so it stays, though it looks deleted |
| review | The timeline of what will stay and what will go |
| stays, goes, to remove | Captions in review |

## Not translated

The privacy policy and the terms stay in English: a wrong translation of legal text is worse than none.
