using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using LeXtudio.Translation;

// LeXtudio.Translation.Build <arguments file>: run by Sdk.targets. The file has a "name=value" line for each property of the
// project, and a "source=path" line for each neutral file; "list" is where the paths of the culture files are kept. A command line would be too long for them.
try {
	var lines = File.ReadAllLines(args.Single()).Select(l => l.Split('=', 2)).Where(p => p.Length == 2).ToLookup(p => p[0], p => p[1]);
	string Value(string name) => lines[name].FirstOrDefault() ?? "";
	var workspace = new TranslationWorkspace(Value("project"), lines["source"], Value("languages"), Value("termbase"), Value("sourceLanguage"), Value("xliffFolder"));
	var (files, written, unknown) = CultureFiles.Write(workspace, Path.GetFullPath(Value("root")), Path.GetFullPath(Value("output")),
		File.Exists(Value("list")) ? File.ReadAllLines(Value("list")) : []);
	File.WriteAllLines(Value("list"), files);
	foreach (var (xliff, original) in unknown) Console.WriteLine($"{xliff}: warning LXTR002: The project has no source {original}. Its path starts at the folder of this file.");
	Console.WriteLine($"{Path.GetFileName(workspace.ProjectFile)}: {files.Count} culture files, {written} written");
	return 0;
} catch (Exception ex) when (Errors(ex).All(e => e is IOException or UnauthorizedAccessException or FormatException)) {
	// MSBuild shows such a line as an error of the build, and an IDE opens the file from it.
	foreach (var error in Errors(ex)) Console.Error.WriteLine((error is BrokenFileException broken ? broken.Location : "LeXtudio.Translation.Build") + ": error LXTR001: " + error.Message);
	return 1;
}

static IEnumerable<Exception> Errors(Exception ex) => ex is AggregateException all ? all.Flatten().InnerExceptions : [ex];
