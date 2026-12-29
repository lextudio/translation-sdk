using System.Diagnostics;
using System.Text.Json;
using System.Xml.Linq;
using LeXtudio.Translation;
using Xunit;

namespace LeXtudio.Translation.Tests;

/// <summary>Builds a translation project with the dotnet that runs the tests.</summary>
public sealed class SdkTests : IDisposable
{
	readonly string folder = Directory.CreateTempSubdirectory("translation-sdk").FullName;
	readonly string project;
	readonly Action<string, string, string> WriteProject;

	public SdkTests()
	{
		var root = AppContext.BaseDirectory;
		while (!File.Exists(Path.Combine(root, "LeXtudio.Translation.slnx"))) root = Path.GetDirectoryName(root)!;
		var sdk = Path.Combine(root, "src", "LeXtudio.Translation.Sdk");
		var configuration = AppContext.BaseDirectory.Contains(Path.Combine("bin", "Release")) ? "Release" : "Debug";
		project = Path.Combine(folder, "App.transproj");
		WriteProject = (path, properties, items) => Write(path, $"""
			<Project>
			  <Import Project="{sdk}/Sdk/Sdk.props" />
			  <PropertyGroup>
			    {properties}
			    <TranslationBuildTool>{sdk}/bin/{configuration}/net10.0/LeXtudio.Translation.Build.dll</TranslationBuildTool>
			  </PropertyGroup>
			  <ItemGroup>{items}</ItemGroup>
			  <Import Project="{sdk}/Sdk/Sdk.targets" />
			</Project>
			""");
		WriteProject("App.transproj", "<Languages>de;fr</Languages>", "<TranslationSource Include=\"src/**/Texts.resx;src/**/string-resources.json\" />");
		Write("src/Texts.resx", "<root><data name=\"Open\"><value>Open</value></data><data name=\"Close\"><value>Close &amp; exit</value></data></root>");
		Write("src/ext/string-resources.json", "{ \"Title\": \"Title\" }");
		Write("xliff/de.xlf", Xliff("Öffnen"));
	}

	public void Dispose() => Directory.Delete(folder, true);

	static string Xliff(string open) => $"""
		<xliff version="2.1" srcLang="en" trgLang="de" xmlns="urn:oasis:names:tc:xliff:document:2.0">
		  <file id="a" original="../src/Texts.resx">
		    <unit id="1" name="Open"><segment state="translated"><source>Open</source><target>{open}</target></segment></unit>
		    <unit id="2" name="Close"><segment state="initial"><source>Close &amp; exit</source></segment></unit>
		    <unit id="3" name="Gone"><segment state="translated"><source>Gone</source><target>Weg</target></segment></unit>
		  </file>
		  <file id="b" original="../src/ext/string-resources.json">
		    <unit id="1" name="Title"><segment state="translated"><source>Title</source><target>„Titel“</target></segment></unit>
		  </file>
		</xliff>
		""";

	void Write(string path, string text)
	{
		path = Path.Combine(folder, path);
		Directory.CreateDirectory(Path.GetDirectoryName(path)!);
		File.WriteAllText(path, text);
	}

	(int ExitCode, string Output) Build(string? target = null) => Run(["msbuild", project, "-nologo", "-v:n", "-nodeReuse:false", .. target == null ? Array.Empty<string>() : ["-t:" + target]]); // without one as a user builds: the default target has to be Build

	(int ExitCode, string Output) Run(params string[] arguments)
	{
		var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet") { RedirectStandardOutput = true, WorkingDirectory = folder };
		foreach (var argument in arguments) start.ArgumentList.Add(argument);
		using var process = Process.Start(start)!;
		var output = process.StandardOutput.ReadToEnd();
		process.WaitForExit();
		return (process.ExitCode, output);
	}

	string Culture(string path) => Path.Combine(folder, "obj", "culture", path);

	[Fact]
	public void Commands_ListAndWriteTranslations_WithoutAnEditor()
	{
		var (code, output) = Run("msbuild", project, "-nologo", "-v:n", "-nodeReuse:false", "-t:TranslationTodo", "-p:TranslationLanguage=de");
		Assert.True(code == 0, output);
		var todo = Path.Combine(folder, "obj", "todo.de.json");
		var list = TranslationTodoList.Parse(File.ReadAllText(todo));
		Assert.Contains("Close & exit", list.Entries.Select(e => e.Text));
		File.WriteAllText(todo, (list with { Entries = list.Entries.Where(e => e.Text == "Close & exit").Select(e => e with { Translation = "Schließen & beenden" }).ToList() }).ToText());

		(code, output) = Run("msbuild", project, "-nologo", "-v:n", "-nodeReuse:false", "-t:TranslationApply", "-p:TranslationLanguage=de");
		Assert.NotEqual(0, code); // nobody said who made it
		Assert.Contains("TranslationPerson", output);
		(code, output) = Run("msbuild", project, "-nologo", "-v:n", "-nodeReuse:false", "-t:TranslationApply;TranslationStatus", "-p:TranslationLanguage=de", "-p:TranslationPerson=Änne Muster");
		Assert.True(code == 0, output);
		Assert.Contains("de: 1 translations written, 0 refused", output);
		var xliff = File.ReadAllText(Path.Combine(folder, "xliff", "de.xlf"));
		Assert.Contains("Schließen &amp; beenden", xliff);
		Assert.Contains("its:person=\"Änne Muster\"", xliff);
	}

	[Fact]
	public void Build_WritesTheCultureFiles_AgainOnlyWhenSomethingChanged()
	{
		var (code, output) = Build();
		Assert.True(code == 0, output);
		var data = Assert.Single(XDocument.Load(Culture("src/Texts.de.resx")).Root!.Elements("data"));
		Assert.Equal(("Open", "Öffnen"), ((string?)data.Attribute("name"), data.Element("value")!.Value));
		using (var json = JsonDocument.Parse(File.ReadAllText(Culture("src/ext/de/string-resources.json"))))
			Assert.Equal("„Titel“", json.RootElement.GetProperty("Title").GetString());
		Assert.False(File.Exists(Culture("src/Texts.fr.resx")));

		Assert.Contains("up-to-date", Build().Output);
		File.WriteAllText(Culture("src/Mine.resx"), "");

		var time = File.GetLastWriteTimeUtc(Culture("src/ext/de/string-resources.json"));
		Write("xliff/de.xlf", Xliff("Aufmachen"));
		Assert.Contains("2 culture files, 1 written", Build().Output);
		Assert.Contains("Aufmachen", File.ReadAllText(Culture("src/Texts.de.resx")));
		Assert.Equal(time, File.GetLastWriteTimeUtc(Culture("src/ext/de/string-resources.json")));

		// A file that has no source any more goes.
		File.Delete(Path.Combine(folder, "src/ext/string-resources.json"));
		(code, output) = Build();
		Assert.Equal(0, code);
		Assert.Matches(@"de\.xlf ?: warning LXTR002: The project has no source \.\./src/ext/string-resources\.json\.", output);
		Assert.False(File.Exists(Culture("src/ext/de/string-resources.json")));

		Assert.Equal(0, Build("Clean").ExitCode);
		Assert.Equal([Culture("src/Mine.resx")], Directory.GetFiles(Culture(""), "*", SearchOption.AllDirectories)); // not the build's
		Assert.True(File.Exists(Path.Combine(folder, "xliff/de.xlf")));
	}

	const string NoTerms = "<tbx type=\"TBX-Basic\" style=\"dca\" xml:lang=\"en\" xmlns=\"urn:iso:std:iso:30042:ed-2\"><text><body/></text></tbx>";

	[Fact]
	public void AProjectReference_BringsTheTermsAndLanguages()
	{
		WriteProject("base/Base.transproj", "<Languages>it</Languages>", "");
		Write("base/Base.tbx", NoTerms);
		WriteProject("main/Main.transproj", "<Languages>de;fr</Languages>", "<ProjectReference Include=\"../base/Base.transproj\" />");
		Write("main/Main.tbx", NoTerms);
		WriteProject("App.transproj", "", "<TranslationSource Include=\"src/Texts.resx\" /><ProjectReference Include=\"main/Main.transproj\" />");
		var (code, output) = Build();
		Assert.True(code == 0, output);
		Assert.Equal(["Main.tbx|de;fr", "Base.tbx|it"], References());
		Assert.True(File.Exists(Culture("src/Texts.de.resx")));
	}

	[Fact]
	public void ATermOfTheReferencedProject_MustNotBeInTheOwnList()
	{
		WriteProject("main/Main.transproj", "<Languages>de</Languages>", "");
		Write("main/Main.tbx", Terms("file"));
		WriteProject("App.transproj", "", "<TranslationSource Include=\"src/Texts.resx\" /><ProjectReference Include=\"main/Main.transproj\" />");
		Write("App.tbx", Terms("script"));
		var (code, output) = Build();
		Assert.True(code == 0, output);

		Write("App.tbx", Terms("File"));
		(code, output) = Build();
		Assert.NotEqual(0, code);
		Assert.Matches("App\\.tbx ?: error LXTR005: The term \"File\" \\(c-file\\) is in Main too\\.", output);

		static string Terms(string word) => NoTerms.Replace("<body/>", $"<body><conceptEntry id=\"c-{word.ToLowerInvariant()}\"><langSec xml:lang=\"en\"><termSec><term>{word}</term></termSec></langSec></conceptEntry></body>");
	}

	[Fact]
	public void APackedProject_IsReferencedAsAPackage()
	{
		Write("NuGet.config", "<configuration><config><add key=\"globalPackagesFolder\" value=\"packages\" /></config><packageSources><clear /><add key=\"local\" value=\"feed\" /></packageSources></configuration>");
		WriteProject("main/Main.transproj", "<Languages>de;fr</Languages><PackageId>Main.Texts</PackageId><Version>1.2.3</Version>", "");
		Write("main/Main.tbx", NoTerms);
		Write("main/xliff/de.xlf", Xliff("Öffnen"));
		var (code, output) = Run("pack", "main/Main.transproj", "-o", "feed");
		Assert.True(code == 0, output);

		WriteProject("App.transproj", "", "<TranslationSource Include=\"src/Texts.resx\" /><PackageReference Include=\"Main.Texts\" Version=\"1.2.3\" />");
		(code, output) = Build();
		Assert.NotEqual(0, code);
		Assert.Contains("error LXTR003", output);
		(code, output) = Run("build", project, "-nodeReuse:false");
		Assert.True(code == 0, output);
		Assert.Equal(["Main.tbx|de;fr"], References());
		Assert.True(File.Exists(Path.Combine(folder, "packages/main.texts/1.2.3/translations/xliff/de.xlf")));
		Assert.Contains("Öffnen", File.ReadAllText(Culture("src/Texts.de.resx")));
	}

	string[] References() => File.ReadLines(Path.Combine(folder, "obj", "App.arguments.txt")).Where(l => l.StartsWith("reference=")).Select(l => l.Substring(l.LastIndexOfAny(['/', '\\']) + 1)).ToArray();

	[Fact]
	public void ABrokenFile_FailsTheBuildAndIsNamed()
	{
		Write("xliff/de.xlf", "<xliff");
		var (code, output) = Build();
		Assert.NotEqual(0, code);
		Assert.Matches(@"de\.xlf\(1,\d+\): error LXTR001: ", output);
	}
}
