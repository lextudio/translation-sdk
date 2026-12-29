using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using LeXtudio.Translation;

// LeXtudio.Translation.Build <arguments file> [<arguments file of a command>]: run by Sdk.targets. The file has a "name=value" line for each property of the
// project, a "source=path" line for each neutral file, and a "reference=termbase|languages" line for each project it refers to; "list" is where the paths of the culture files are kept. A command line would be too long for them.
try {
	var lines = args.SelectMany(File.ReadAllLines).Select(l => l.Split('=', 2)).Where(p => p.Length == 2).ToLookup(p => p[0], p => p[1]);
	string Value(string name) => lines[name].FirstOrDefault() ?? "";
	var workspace = new TranslationWorkspace(Value("project"), lines["source"], Value("languages"), Value("termbase"), Value("sourceLanguage"), Value("xliffFolder"),
		lines["reference"].Select(r => r.Split('|', 2)).Select(r => new TranslationReference(r[0], r.ElementAtOrDefault(1) ?? ""))) {
		BuildsCultureFiles = true, OtherPages = lines["page"], Exclusions = lines["exclude"].Select(r => r.Split('|', 2)).Select(r => (r[0], r.ElementAtOrDefault(1) ?? "")), PageMinimum = Value("pageMinimum") is { Length: > 0 } minimum ? Number(minimum, "TranslationPageMinimum") : 80
	};
	string root = Path.GetFullPath(Value("root")), output = Path.GetFullPath(Value("output"));
	if (Value("command") is { Length: > 0 } command) return Run(command, new TranslationTasks(workspace, root, output) { InterfaceFolders = lines["interface"].ToList() }, Value);
	// A word has one place where it is decided: the project that this one refers to.
	var duplicates = workspace.OpenTermbase().Duplicates;
	foreach (var (concept, word, reference) in duplicates)
		Console.Error.WriteLine($"{workspace.TermbasePath}: error LXTR005: The term \"{word}\" ({concept.Id}) is in {reference.Name} too. Remove it here; that of {reference.Name} is used.");
	if (duplicates.Count > 0) return 1;
	var (files, written, unknown) = CultureFiles.Write(workspace, root, output, File.Exists(Value("list")) ? File.ReadAllLines(Value("list")) : []);
	File.WriteAllLines(Value("list"), files);
	foreach (var (xliff, original) in unknown) Console.WriteLine($"{xliff}: warning LXTR002: The project has no source {original}. Its translations stay in this file. Its path starts at the folder of this file.");
	Console.WriteLine($"{Path.GetFileName(workspace.ProjectFile)}: {files.Count} culture files, {written} written");
	return 0;
} catch (Exception ex) when (Errors(ex).All(e => e is IOException or UnauthorizedAccessException or FormatException)) {
	// MSBuild shows such a line as an error of the build, and an IDE opens the file from it.
	foreach (var error in Errors(ex)) Console.Error.WriteLine((error is BrokenFileException broken ? broken.Location : "LeXtudio.Translation.Build") + ": error LXTR001: " + error.Message);
	return 1;
}

static int Run(string command, TranslationTasks tasks, Func<string, string> value)
{
	string language = value("language"), file = value("file");
	switch (command) {
		case "todo": {
			var (list, count) = tasks.Todo(language, value("only"), Number(value("maximum"), "TranslationMaximum"));
			Directory.CreateDirectory(Path.GetDirectoryName(file)!);
			File.WriteAllText(file, list.ToText());
			Console.WriteLine($"{list.Language}: {list.Entries.Count} of {count} texts to translate in {file}");
			return 0;
		}
		case "apply": {
			TranslationTodoList list;
			try { list = TranslationTodoList.Parse(File.ReadAllText(file)); }
			catch (FormatException ex) { throw new BrokenFileException(file, ex); }
			var keeps = string.Equals(value("lettersOnly"), "true", StringComparison.OrdinalIgnoreCase);
			var (written, refused, remarks) = tasks.Apply(list, keeps ? null : Origin());
			foreach (var remark in remarks) Console.WriteLine(remark);
			foreach (var error in refused) Console.WriteLine($"{file}: warning LXTR006: Not written: {error}");
			Console.WriteLine($"{list.Language}: {written} translations written, {refused.Count} refused");
			return 0;
		}
		case "import": {
			var (written, skipped) = tasks.Import(language, Origin());
			foreach (var place in skipped) Console.WriteLine($"Not taken over, because it is not built like the source: {place}");
			Console.WriteLine($"{language}: {written} translations taken over");
			return 0;
		}
		case "names": {
			var different = tasks.CheckNames(language, value("only"));
			foreach (var line in different) Console.WriteLine(line);
			Console.WriteLine($"{language}: {different.Count} names differ from the program");
			return 0;
		}
		case "status":
			foreach (var line in tasks.Status(language)) Console.WriteLine(line);
			return 0;
		default:
			throw new FormatException("Unknown command " + command);
	}

	TranslationOrigin Origin() => value("person").Length + value("tool").Length > 0 ? new TranslationOrigin(value("person"), value("tool"))
		: throw new FormatException("Say who made the translations: TranslationPerson for a person, TranslationTool for a program.");
}

static int Number(string text, string property) => int.TryParse(text, out var number) && number >= 0 ? number : throw new FormatException(property + " is no number: " + text);

static IEnumerable<Exception> Errors(Exception ex) => ex is AggregateException all ? all.Flatten().InnerExceptions : [ex];
