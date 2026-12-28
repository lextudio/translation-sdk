using System.Diagnostics;
using System.Text.Json;
using System.Xml.Linq;
using Xunit;

namespace LeXtudio.Translation.Tests;

/// <summary>Builds a translation project with the dotnet that runs the tests.</summary>
public sealed class SdkTests : IDisposable
{
	readonly string folder = Directory.CreateTempSubdirectory("translation-sdk").FullName;
	readonly string project;

	public SdkTests()
	{
		var root = AppContext.BaseDirectory;
		while (!File.Exists(Path.Combine(root, "LeXtudio.Translation.slnx"))) root = Path.GetDirectoryName(root)!;
		var sdk = Path.Combine(root, "src", "LeXtudio.Translation.Sdk");
		var configuration = AppContext.BaseDirectory.Contains(Path.Combine("bin", "Release")) ? "Release" : "Debug";
		project = Path.Combine(folder, "App.transproj");
		File.WriteAllText(project, $"""
			<Project>
			  <Import Project="{sdk}/Sdk/Sdk.props" />
			  <PropertyGroup>
			    <Languages>de;fr</Languages>
			    <TranslationBuildTool>{sdk}/bin/{configuration}/net10.0/LeXtudio.Translation.Build.dll</TranslationBuildTool>
			  </PropertyGroup>
			  <ItemGroup><TranslationSource Include="src/**/Texts.resx;src/**/string-resources.json" /></ItemGroup>
			  <Import Project="{sdk}/Sdk/Sdk.targets" />
			</Project>
			""");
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

	(int ExitCode, string Output) Build(string? target = null)
	{
		var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet") { RedirectStandardOutput = true, WorkingDirectory = folder };
		foreach (var argument in new[] { "msbuild", project, "-nologo", "-v:n", "-nodeReuse:false" }) start.ArgumentList.Add(argument);
		if (target != null) start.ArgumentList.Add("-t:" + target); // without one as a user builds: the default target has to be Build
		using var process = Process.Start(start)!;
		var output = process.StandardOutput.ReadToEnd();
		process.WaitForExit();
		return (process.ExitCode, output);
	}

	string Culture(string path) => Path.Combine(folder, "obj", "culture", path);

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

	[Fact]
	public void ABrokenFile_FailsTheBuildAndIsNamed()
	{
		Write("xliff/de.xlf", "<xliff");
		var (code, output) = Build();
		Assert.NotEqual(0, code);
		Assert.Matches(@"de\.xlf\(1,\d+\): error LXTR001: ", output);
	}
}
