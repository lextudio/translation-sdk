using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using LeXtudio.Translation;
using Xunit;

namespace LeXtudio.Translation.Tests;

public sealed class MarkdownTests : IDisposable
{
	readonly string folder = Directory.CreateTempSubdirectory("markdown").FullName;
	public void Dispose() => Directory.Delete(folder, true);

	const string Page = """
		---
		description: How to begin.
		layout: home
		features:
		  - title: Fast
		    link: /start
		---

		# Start here {#start}

		Run the program with **F5**
		and read [the next page](next.md#top).

		- One item
		  over two lines
		- `code-only`

		| Key | Meaning |
		| --- | --- |
		| `F5` | Run |

		::: warning Take care
		Save first.
		:::

		```bash
		# not a text
		dotnet run
		```

		<!-- made: by a tool -->
		Not a text of ours.
		<!-- /made -->

		## Links

		![Picture](img/a.png) and [absent](absent.md) and [site](/next) and [web](https://example.org/x)

		""";

	string PathOf(string name) => Path.Combine(folder, name.Replace('/', Path.DirectorySeparatorChar));

	void Write(string name, string text)
	{
		Directory.CreateDirectory(Path.GetDirectoryName(PathOf(name))!);
		File.WriteAllText(PathOf(name), text);
	}

	TranslationWorkspace Workspace(int minimum = 80) => new(PathOf("translations/Docs.transproj"), Directory.GetFiles(folder, "*.md").Where(f => !f.EndsWith("absent.md", StringComparison.Ordinal)), "de;fr", null, null, "xliff") { BuildsCultureFiles = true, PageMinimum = minimum };
	TranslationTasks Tasks(int minimum = 80) => new(Workspace(minimum), folder, folder);
	IReadOnlyList<string> Build(int minimum = 80) => CultureFiles.Write(Workspace(minimum), folder, folder, []).Files.Select(f => Path.GetRelativePath(folder, f).Replace('\\', '/')).ToList();

	static readonly TranslationOrigin Model = new(Tool: "Some model");

	// A translation that only shows that it is one.
	(int Written, IReadOnlyList<string> Refused, IReadOnlyList<string> Remarks) TranslateAll(string language)
	{
		var (list, _) = Tasks().Todo(language);
		return Tasks().Apply(list with { Entries = list.Entries.Select(e => e with { Translation = e.Text.StartsWith('|') ? e.Text.Replace("Run", "Start") : "Ü " + e.Text }).ToList() }, Model);
	}

	[Fact]
	public void APage_HasItsTexts_AndIsTheSameWithoutTranslations()
	{
		var page = new MarkdownPage(Page);
		Assert.Equal(Page, page.Write(_ => null));
		Assert.Equal(["How to begin.", "Fast", "Start here", "Run the program with **F5** and read [the next page](next.md#top).", "One item over two lines", "| Key | Meaning |", "| `F5` | Run |",
			"Take care", "Save first.", "Links", "![Picture](img/a.png) and [absent](absent.md) and [site](/next) and [web](https://example.org/x)"], page.Blocks.Where(b => b.IsTranslated).Select(b => b.Text));
		Assert.Equal(["start", "links"], page.Anchors);
	}

	[Fact]
	public void Keys_StayWhenTheTextsChangeOrMove()
	{
		var first = new MarkdownPage("# One\n\nThe first text of the page.\n\nAnother one that stays.\n\n## Two\n\nMoved to the front later.\n");
		var keys = MarkdownKeys.Assign(first, []);
		var known = first.Blocks.Select((b, i) => (keys[i], b.Text)).ToList();
		Assert.Equal(keys, MarkdownKeys.Assign(first, known));

		var second = new MarkdownPage("# One\n\nMoved to the front later.\n\nThe first text of this page.\n\nCompletely different words here.\n\nAnother one that stays.\n\n## Two\n");
		var now = MarkdownKeys.Assign(second, known);
		Assert.Equal([keys[0], keys[4], keys[1], now[3], keys[2], keys[3]], now);
		Assert.DoesNotContain(now[3], keys);
	}

	[Fact]
	public void TheBuild_WritesPagesWithTheLinksOfTheirFolder()
	{
		Write("start.md", Page);
		Write("next.md", "# Next\n\nMore.\n");
		Write("absent.md", "# Absent\n");
		Write("img/a.png", "");
		Assert.Empty(TranslateAll("de").Refused);
		Assert.Equal(["de/next.md", "de/start.md"], Build().Order());
		var text = File.ReadAllText(PathOf("de/start.md"));
		Assert.Contains("description: Ü How to begin.\n", text);
		Assert.Contains("# Ü Start here {#start}\n", text);
		Assert.Contains("[the next page](next.md#top)", text);
		Assert.Contains("![Picture](../img/a.png) and [absent](../absent.md) and [site](/de/next) and [web](https://example.org/x)", text);
		Assert.Contains("    link: /start\n".Replace("/start", "/de/start"), text);
		Assert.Contains("| `F5` | Start |", text);
		Assert.Contains("# not a text\n", text);

		// The part of another tool stays as that tool wrote it.
		File.WriteAllText(PathOf("de/start.md"), text.Replace("Not a text of ours.", "Nicht unser Text."));
		Build();
		Assert.Contains("Nicht unser Text.", File.ReadAllText(PathOf("de/start.md")));
	}

	[Fact]
	public void APageWithTooLittleTranslated_IsNotWritten_AndNoLinkLeadsToIt()
	{
		Write("start.md", "# Start\n\nSee [next](next.md).\n");
		Write("next.md", "# Next\n\nOne.\n\nTwo.\n\nThree.\n");
		var (list, count) = Tasks().Todo("de");
		Assert.Equal(6, count);
		Tasks().Apply(list with { Entries = list.Entries.Where(e => e.Source == "start.md" || e.Text == "Next").Select(e => e with { Translation = "Ü " + e.Text }).ToList() }, Model);
		Assert.Equal(["de/start.md"], Build());
		Assert.Contains("[next](../next.md)", File.ReadAllText(PathOf("de/start.md")));
		Assert.Equal(["de/next.md", "de/start.md"], Build(25).Order());
		Assert.Contains("One.", File.ReadAllText(PathOf("de/next.md"))); // in the source language
		Assert.Contains("[next](next.md)", File.ReadAllText(PathOf("de/start.md")));
		Assert.Contains("de: 3 of 6 translated, 0 to check, 3 missing, 0 reviewed; 1 of 2 pages are written", Tasks().Status());
	}

	[Fact]
	public void AChangedText_ComesBackWithItsOldTextAndTranslation()
	{
		Write("start.md", "# Start\n\nPress the green button to run the program.\n");
		TranslateAll("de");
		TranslateAll("fr");
		Write("start.md", "# Start\n\nPress the blue button to run the program.\n");
		foreach (var language in new[] { "de", "fr" }) {
			var entry = Assert.Single(Tasks().Todo(language).List.Entries);
			Assert.Equal(("Press the green button to run the program.", "Ü Press the green button to run the program."), (entry.OldText, entry.Old));
		}
		// Saved for one language only, the text has the same key in the other one.
		Assert.Equal(1, TranslateAll("de").Written);
		Assert.Empty(Tasks().Todo("de").List.Entries);
		Assert.DoesNotContain("lx:previous-source", File.ReadAllText(PathOf("translations/xliff/de.xlf")));
		Assert.Equal("Press the green button to run the program.", Assert.Single(Tasks().Todo("fr").List.Entries).OldText);
	}

	[Fact]
	public void Apply_RefusesWhatDoesNotFit_AndKeepsWhoTranslatedWhenOnlyLettersChange()
	{
		Write("start.md", "# Start\n\nPress `F5` now.\n");
		var (list, _) = Tasks().Todo("de");
		var text = list.Entries.Single(e => e.Text.Contains("F5"));
		var tasks = Tasks();
		Assert.Contains("UnknownPlaceholder", Assert.Single(tasks.Apply(new("de", [text with { Translation = "`F6` drücken." }]), Model).Refused));
		Assert.Contains("has changed", Assert.Single(tasks.Apply(new("de", [text with { Text = "Other", Translation = "X" }]), Model).Refused));
		Assert.Contains("no such text", Assert.Single(tasks.Apply(new("de", [text with { Name = "x", Translation = "X" }]), Model).Refused));
		Assert.Single(tasks.Apply(new("de", [text with { Translation = "Jetzt `F5` druecken." }]), null).Refused);
		Assert.Equal(1, tasks.Apply(new("de", [text with { Translation = "Jetzt `F5` druecken." }]), new(Person: "Anna")).Written);
		Assert.Equal(1, tasks.Apply(new("de", [text with { Translation = "Jetzt `F5` drücken." }]), null).Written);
		var xliff = File.ReadAllText(PathOf("translations/xliff/de.xlf"));
		Assert.Contains("its:person=\"Anna\"", xliff);
		Assert.Contains("drücken", xliff);
		Assert.Throws<FormatException>(() => tasks.Todo("it"));
		Assert.Throws<FormatException>(() => TranslationTodoList.Parse("{}"));
	}

	[Fact]
	public void Import_TakesPagesMadeByHand_SoThatTheBuildWritesTheSame()
	{
		Write("start.md", Page);
		Write("next.md", "# Next\n\n## Same {#same}\n\nMore.\n\n## Other {#other}\n\nOne.\n");
		Write("absent.md", "# Absent\n");
		Write("img/a.png", "");
		TranslateAll("de");
		Build();
		var written = File.ReadAllText(PathOf("de/start.md"));
		Write("de/next.md", "# Weiter\n\n## Gleich {#same}\n\nMehr.\n\n## Anders {#other}\n\nEins.\n\nZwei.\n");
		File.Delete(PathOf("translations/xliff/de.xlf"));

		var (_, skipped) = Tasks().Import("de", Model);
		Assert.Equal(["next.md, other: the source has nothing more, the page has Paragraph \"Zwei.\""], skipped);
		Build();
		Assert.Equal(written, File.ReadAllText(PathOf("de/start.md")));
		Assert.Equal("# Weiter\n\n## Gleich {#same}\n\nMehr.\n\n## Anders {#other}\n\nOne.\n", File.ReadAllText(PathOf("de/next.md")));
	}

	[Fact]
	public void PagesOfOthers_AreLinkedToAndLeftAlone()
	{
		Write("start.md", "# Start\n\n[Home](index.md), [tour](tours/one.md), [site](/tours/one)\n");
		Write("index.md", "# Home\n\nText.\n");
		Write("tours/one.md", "# One\n");
		TranslateAll("de");
		Build();
		var previous = new[] { PathOf("de/index.md"), PathOf("de/start.md") };
		Assert.All(previous, f => Assert.True(File.Exists(f)));
		Write("de/index.md", "Own.\n");

		var workspace = new TranslationWorkspace(PathOf("translations/Docs.transproj"), ["../start.md", "../index.md"], "de;fr", null, null, "xliff") {
			BuildsCultureFiles = true, Exclusions = [("../index.md", "DE")], OtherPages = ["../tours/one.md"]
		};
		var (files, _, _) = CultureFiles.Write(workspace, folder, folder, previous);
		Assert.Equal([PathOf("de/start.md")], files);
		Assert.Equal("Own.\n", File.ReadAllText(PathOf("de/index.md")));
		var start = File.ReadAllText(PathOf("de/start.md"));
		Assert.Contains("(index.md)", start);
		Assert.Contains("(tours/one.md)", start);
		Assert.Contains("(/de/tours/one)", start);
		var tasks = new TranslationTasks(workspace, folder, folder);
		Assert.DoesNotContain("index.md", string.Join("\n", tasks.Status("de")));
		Assert.Contains("index.md", string.Join("\n", tasks.Status("fr")));
	}

	[Fact]
	public void NamesOfTheProgram_AreListedAndChecked()
	{
		var program = new XliffFile("""
			<xliff version="2.1" srcLang="en" trgLang="de" xmlns="urn:oasis:names:tc:xliff:document:2.0"><file id="a" original="a.resx">
			<unit id="1" name="Tools"><segment><source>&amp;Tools</source><target>E&amp;xtras</target></segment></unit>
			<unit id="2" name="Options"><segment><source>_Options...</source><target>Optionen(&amp;O)...</target></segment></unit>
			<unit id="3" name="Run"><segment><source>Run</source></segment></unit>
			</file></xliff>
			""", "en", "de");
		var names = new InterfaceNames([program]);
		const string text = "Choose **Tools > Options…**, then **Run** or **Something else**.";
		Assert.Equal(["Tools=Extras", "Options=Optionen", "Run=Run"], names.In(text).Select(n => n.Name + "=" + string.Join("|", n.Shown)));
		Assert.Empty(names.Missing(text, "Wählen Sie **Extras > Optionen**, dann **Run**."));
		Assert.Equal(["Tools"], names.Missing(text, "Wählen Sie **Werkzeuge > Optionen**, dann **Run**.").Select(n => n.Name));

		Write("App/DE.xlf", program.ToText());
		Write("start.md", "# Start\n\n" + text + "\n");
		var tasks = new TranslationTasks(Workspace(), folder, folder) { InterfaceFolders = [PathOf("App"), PathOf("absent")] };
		var entry = tasks.Todo("de").List.Entries.Single(e => e.Names != null);
		Assert.Equal("Extras", entry.Names!["Tools"]);
		Assert.Contains("\"Tools\" as \"Extras\"", Assert.Single(tasks.Apply(new("de", [entry with { Translation = "**Werkzeuge > Optionen**, **Run**" }]), Model).Remarks));
		Assert.Single(tasks.CheckNames("de"));
	}
}
