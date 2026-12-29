# LeXtudio.Translation.Sdk

An MIT MSBuild SDK for translation projects (`.transproj`). The translations of a program live in XLIFF 2.1 files, one for
each language. The build writes the files that the program reads from them:

| Neutral file | Written for German |
|---|---|
| `Texts.resx` | `Texts.de.resx` |
| `string-resources.json` (Visual Studio extensions) | `de/string-resources.json` |
| `manual/start.md` (Markdown) | `de/manual/start.md` |

The written files need not be in the repository. The program that uses them does not change: it reads `.resx` satellite
assemblies or `string-resources.json` as before.

An XLIFF file has more than a `.resx` file can hold. For each text it keeps the source, the translation, who or which tool
translated it, who reviewed it, whether the source has changed since, and which words come from the list of terms (a TBX
file). Other XLIFF 2 tools can open it. [OpenDevelop](https://github.com/lextudio/OpenDevelop) has an editor for these
projects, and is translated with one.

## The project file

```xml
<Project Sdk="LeXtudio.Translation.Sdk/0.1.0-preview.7.1">
  <PropertyGroup>
    <Languages>de;fr;zh-Hans</Languages>
    <TranslationRoot>..</TranslationRoot>
  </PropertyGroup>
  <ItemGroup>
    <TranslationSource Include="../src/**/Texts.resx" />
  </ItemGroup>
</Project>
```

The SDK is on [nuget.org](https://www.nuget.org/packages/LeXtudio.Translation.Sdk). It is a preview, so its version is written in full.

`dotnet build App.transproj` writes the culture files below `obj/culture/`, in the same folders as their neutral files below
`TranslationRoot`. It writes a file only when its text has changed, and deletes a file
of its own whose source or translations are gone. Files that it did not write stay as they are.

| Property | Default | Meaning |
|---|---|---|
| `Languages` | those of the projects it refers to | The languages, with `;` between them |
| `SourceLanguage` | `en` | The language of the neutral files |
| `XliffFolder` | `xliff` | The folder with `<language>.xlf` |
| `Termbase` | `<project name>.tbx` | The list of terms, a TBX file; it may be missing |
| `TranslationRoot` | the project's folder | A folder that has all sources below it |
| `TranslationOutputPath` | `obj/culture/` | Where the culture files are written |
| `TranslationPageMinimum` | `80` | How much of a Markdown page must be translated, in percent, before it is written |

## Referring to another translation project

The extensions of a program have translation projects of their own, and should use the words of the program. So a translation
project can refer to another one, as a project or as a NuGet package:

```xml
<ItemGroup>
  <ProjectReference Include="../../App/translations/App.transproj" />
  <!-- or -->
  <PackageReference Include="App.Translations" Version="1.0.0" />
</ItemGroup>
```

- The terms of the other project are used too. The own list has only words that the other one does not have: a word in both stops
  the build with error `LXTR005`. In an editor, that of the other project counts.
- Without `Languages`, the project has the languages of the other one.
- The texts of the other project stay there: they are neither built nor counted here.

In an XLIFF file a term of the other project is named `urn:lextudio:termbase:App#<id>`, after the name of its TBX file and not its
path, so the file is the same on every computer.

A translation project with a `PackageId` can be packed with `dotnet pack`. The package has its TBX file and its XLIFF files. Set
`Version`, `Authors`, `Description` and the other properties of a package as in a C# project. A `Directory.Build.props` or a
`Directory.Packages.props` is not read, so a `PackageReference` has its version with it.

## Using the culture files

The `Build` target returns the culture files, so a program can take them before its resources are compiled:

```xml
<Target Name="AddTranslations" BeforeTargets="AssignTargetPaths">
  <MSBuild Projects="../translations/App.transproj" RemoveProperties="TargetFramework;RuntimeIdentifier;OutputPath">
    <Output TaskParameter="TargetOutputs" ItemName="Translation" />
  </MSBuild>
  <ItemGroup>
    <EmbeddedResource Include="@(Translation)" Link="Resources\%(Filename)%(Extension)" />
  </ItemGroup>
</Target>
```

Delete the old culture files beside the neutral ones, such as `Texts.de.resx`, once their translations are in the XLIFF files. The
program would compile both, and its build stops with `MSB3577`, two output files with the same name.

A text without a translation is left out of the culture file, so the program shows the neutral text. A broken file stops the
build with error `LXTR001`, which names the file and the line. A `<file original="...">` in an XLIFF file whose source the
project does not have gives the warning `LXTR002`; the path starts at the folder of the XLIFF file. Its translations stay in the file, because the
source may only be missing in this checkout. To drop them, remove the `<file>` element.

Error `LXTR003` says that the packages of the project are not restored, and `LXTR004` that a project to pack has no list of terms.
`LXTR005` names a term that a project referred to has too; remove it from the own list.

The generator runs with the `dotnet` of the build and needs .NET 10 or later.

## Markdown pages

A Markdown page is translated by its headings, paragraphs, list items, table rows, the titles of `:::` boxes and the texts of its
front matter (`title`, `description`, `text`, `tagline`, `details`, `alt`, `linkText`). Everything else is copied from the
source: code blocks, HTML blocks, comments, link definitions.

- The pages of a language are in a folder of their own: `<TranslationOutputPath>/<language in lower case>/<path below TranslationRoot>`.
- A text without a translation is written in the source language. A page of which less than `TranslationPageMinimum` is translated
  is not written at all.
- A link leads to the page of the same language when that one is written, and else to the source page: `/start` becomes `/de/start`,
  and `next.md` becomes `../next.md` or stays.
- Give headings a fixed address, `## Start {#start}`. Then links to it work in every language.
- A page that has a version of its own in some languages is left to it with `ExcludeLanguages`:
  `<TranslationSource Update="../index.md" ExcludeLanguages="zh-hans;zh-hant" />`. The build neither writes nor deletes that version.
- Pages that another tool writes in every language are named with `<TranslationPage Include="../walkthroughs/**/*.md" />`, so that
  links lead to them.
- A part between `<!-- name: ... -->` and `<!-- /name -->` belongs to another tool. It stays as it is in the written page.

The texts of a page have no names, so each gets a key when it is first seen. A text that is moved or changed keeps its key and so
its translation. After a change, the translation has to be checked.

## Translating without an editor

These targets need only the .NET SDK, for example in a script or for a translation program:

```bash
dotnet build App.transproj -t:TranslationStatus
dotnet build App.transproj -t:TranslationTodo -p:TranslationLanguage=de
dotnet build App.transproj -t:TranslationApply -p:TranslationLanguage=de -p:TranslationTool="Name of the program"
```

| Target | What it does |
|---|---|
| `TranslationStatus` | Shows how far each language is; with `TranslationLanguage`, also the files that are not done |
| `TranslationTodo` | Writes the texts to translate or to check into `obj/todo.<language>.json`, each with its terms, the texts around it, a similar text that is translated, and the old text when the source has changed |
| `TranslationApply` | Writes the `translation` of each entry of that file into the XLIFF file. A translation with a wrong placeholder, or of a text that has changed since, is refused with the warning `LXTR006` |
| `TranslationCheckNames` | Shows the translations that call a menu, a window or a button otherwise than the program does |
| `TranslationImport` | Takes over Markdown pages that were translated by hand and lie where the build would write them. A section that is not built like the source is named and left out |

| Property | Meaning |
|---|---|
| `TranslationPerson`, `TranslationTool` | Who or which program made the translations; one of them is needed to write any |
| `TranslationLettersOnly` | `true` for a repair of letters: the translation stays that of its translator and reviewer |
| `TranslationFile` | Another file than `obj/todo.<language>.json` |
| `TranslationOnly` | Only sources with this in their name |
| `TranslationMaximum` | How many texts `TranslationTodo` writes, 200 by default |

A manual names menus and buttons in bold, `**Tools > Options**`. Tell the project where the XLIFF files of the program are, and
`TranslationTodo` lists what these names are in the language, `TranslationApply` shows where a translation has another word, and
`TranslationCheckNames` looks at all translations:

```xml
<ItemGroup>
  <TranslationInterface Include="../../App/translations/xliff" />
</ItemGroup>
```

## The marks in the XLIFF files

State, source and target are standard XLIFF 2.1; persons and tools use its ITS module. What the standard has no place for
is in the namespace `urn:lextudio:translation:1`, prefix `lx`.

## The library

The package `LeXtudio.Translation` has the code that reads, writes and checks these files, for a program that edits them. Its API is
not stable yet.

## Building this repository

```bash
dotnet test --project tests/LeXtudio.Translation.Tests
dotnet pack src/LeXtudio.Translation -c Release -o artifacts/packages
dotnet pack src/LeXtudio.Translation.Sdk -c Release -o artifacts/packages
```

The tests need .NET 11.
