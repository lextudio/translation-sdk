# LeXtudio.Translation.Sdk

An MIT MSBuild SDK for translation projects (`.transproj`). The translations of a program live in XLIFF 2.1 files, one for
each language. The build writes the files that the program reads from them:

| Neutral file | Written for German |
|---|---|
| `Texts.resx` | `Texts.de.resx` |
| `string-resources.json` (Visual Studio extensions) | `de/string-resources.json` |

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
| `Languages` | none | The languages, with `;` between them |
| `SourceLanguage` | `en` | The language of the neutral files |
| `XliffFolder` | `xliff` | The folder with `<language>.xlf` |
| `Termbase` | `<project name>.tbx` | The list of terms, a TBX file; it may be missing |
| `TranslationRoot` | the project's folder | A folder that has all sources below it |
| `TranslationOutputPath` | `obj/culture/` | Where the culture files are written |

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
project does not have gives the warning `LXTR002`; the path starts at the folder of the XLIFF file.

The generator runs with the `dotnet` of the build and needs .NET 10 or later.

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
