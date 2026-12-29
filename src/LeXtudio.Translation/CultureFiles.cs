using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace LeXtudio.Translation;

/// <summary>A file that cannot be read; the message does not name it.</summary>
public sealed class BrokenFileException(string file, FormatException inner) : FormatException(inner.Message, inner)
{
	public string File { get; } = file;

	/// <summary>The file, with the line and the column where they are known, as MSBuild wants it before an error.</summary>
	public string Location => InnerException?.InnerException is System.Xml.XmlException { LineNumber: > 0 } xml ? $"{File}({xml.LineNumber},{xml.LinePosition})" : File;
}

/// <summary>Writes the culture files that programs read (<c>Texts.de.resx</c>, <c>de/string-resources.json</c>) and translated pages (<c>de/manual/start.md</c>) from the XLIFF files.</summary>
public static class CultureFiles
{
	/// <summary>Where the culture files of a source are, in the output folder: as in the sources, below <paramref name="root"/>.</summary>
	public static string OutputPath(TranslationSource source, string language, string root, string output)
	{
		var relative = Path.GetRelativePath(root, source.Path);
		if (Path.IsPathRooted(relative) || relative.StartsWith("..", StringComparison.Ordinal)) throw new FormatException(source.Path + " is not below " + root + ". Set TranslationRoot.");
		if (MarkdownPage.IsPage(relative)) return Path.Combine(output, MarkdownLinks.FolderOf(language), relative);
		var path = Path.Combine(output, relative);
		var folder = Path.GetDirectoryName(path)!;
		return JsonStringsFormat.IsStringsFile(path) ? Path.Combine(folder, language, Path.GetFileName(path))
			: Path.Combine(folder, Path.GetFileNameWithoutExtension(path) + "." + language + ".resx");
	}

	/// <summary>
	/// The text of a culture file; null when nothing is translated. A text that the neutral file does not have is left out, and one
	/// that is not translated is missing, so that the program falls back to the neutral text.
	/// </summary>
	public static string? TextOf(TranslationSource source, string language, IReadOnlyDictionary<string, string> translations)
	{
		var neutral = File.ReadAllText(source.Path);
		if (!JsonStringsFormat.IsStringsFile(source.Path)) ResxFormat.ThrowIfBroken(neutral);
		else if (JsonStringsFormat.ErrorOf(neutral) is { Length: > 0 } error) throw new FormatException(error);
		var file = new TranslationFile("", source.Name, ResourceFormat.For(source.Path, neutral, language), "");
		foreach (var entry in file.Catalog.Entries) entry.MsgStr = translations.GetValueOrDefault(entry.Context ?? "") ?? "";
		if (file.Catalog.Entries.All(e => e.MsgStr.Length == 0)) return null;
		file.IsDirty = true;
		return file.ToText();
	}

	/// <summary>A page with its translations; null when too little of it is translated.</summary>
	internal static TranslationFile? OpenPage(TranslationWorkspace workspace, TranslationSource source, string language, IReadOnlyDictionary<string, string> translations)
	{
		if (translations.Count == 0) return null;
		var text = File.ReadAllText(source.Path);
		var file = new TranslationFile("", source.Name, new MarkdownFormat(text, workspace.KeysOf(source, text), language, null), "");
		foreach (var entry in file.Catalog.Entries) entry.MsgStr = translations.GetValueOrDefault(entry.Context ?? "") ?? "";
		return IsWritten(workspace, file) ? file : null;
	}

	internal static bool IsWritten(TranslationWorkspace workspace, TranslationFile page)
	{
		var entries = page.Catalog.Entries;
		var translated = entries.Count(e => e.MsgStr.Length > 0);
		return translated > 0 && 100L * translated >= (long)workspace.PageMinimum * entries.Count;
	}

	/// <summary>Writes the culture files of all languages, only where they differ, and deletes those of the last time that are no longer wanted.</summary>
	/// <param name="previous">The culture files of the last time. No other file is deleted: the folder may have files of its own. One that the project now leaves to somebody else is kept too.</param>
	/// <returns>All culture files, how many were written, and what the XLIFF files have for a source that the project does not have.</returns>
	/// <exception cref="AggregateException">With a <see cref="BrokenFileException"/> for each broken file that was found.</exception>
	public static (IReadOnlyList<string> Files, int Written, IReadOnlyList<(string Xliff, string Original)> Unknown) Write(TranslationWorkspace workspace, string root, string output, IEnumerable<string> previous)
	{
		var results = workspace.Languages.AsParallel().AsOrdered().Select(language => {
			var files = new List<string>();
			var written = 0;
			var unknown = new List<(string, string)>();
			var path = workspace.XliffPathFor(language) ?? throw new FormatException("The project has no " + TranslationWorkspace.XliffFolderProperty + ".");
			if (!File.Exists(path)) return (files, written, unknown);
			var xliff = In(path, () => new XliffFile(File.ReadAllText(path), workspace.SourceLanguage, language));
			unknown.AddRange(workspace.TextsWithoutSource(xliff).Select(original => (path, original)));
			// Which pages there are has to be known before the first link is written.
			var others = workspace.OtherPages.Concat(workspace.Sources.Where(s => workspace.IsExcluded(s, language)).Select(s => s.Path)).Select(NameOf).ToHashSet(StringComparer.OrdinalIgnoreCase);
			var pages = new Dictionary<string, (TranslationSource Source, TranslationFile File)>(StringComparer.OrdinalIgnoreCase);
			foreach (var source in workspace.Sources.Where(s => MarkdownPage.IsPage(s.Path) && !workspace.IsExcluded(s, language)))
				if (OpenPage(workspace, source, language, In(path, () => xliff.TranslationsOf(workspace.OriginalOf(source)))) is { } page)
					pages.Add(NameOf(source.Path), (source, page));
			foreach (var (name, page) in pages) {
				var file = OutputPath(page.Source, language, root, output);
				var format = (MarkdownFormat)page.File.Format;
				Save(file, format.Write(page.File.Catalog, new MarkdownLinks(root, output, language, name, page => pages.ContainsKey(page) || others.Contains(page)).ToTranslated, File.Exists(file) ? File.ReadAllText(file) : null));
			}
			foreach (var source in workspace.Sources.Where(s => !MarkdownPage.IsPage(s.Path) && !workspace.IsExcluded(s, language))) {
				if (In(path, () => xliff.TranslationsOf(workspace.OriginalOf(source))) is not { Count: > 0 } translations) continue;
				if (In(source.Path, () => TextOf(source, language, translations)) is not { } text) continue;
				Save(OutputPath(source, language, root, output), text);
			}
			return (files, written, unknown);

			void Save(string file, string text)
			{
				files.Add(file);
				if (File.Exists(file) && File.ReadAllText(file) == text) return;
				Directory.CreateDirectory(Path.GetDirectoryName(file)!);
				File.WriteAllText(file, text, new UTF8Encoding(false));
				written++;
			}
		}).ToList();
		var all = results.SelectMany(r => r.files).ToList();
		var kept = workspace.Languages.SelectMany(l => workspace.Sources.Where(s => workspace.IsExcluded(s, l)).Concat(workspace.OtherPages.Select(p => new TranslationSource(p, p))).Select(s => OutputPath(s, l, root, output)));
		foreach (var file in previous.Except(all, StringComparer.Ordinal).Except(kept, StringComparer.Ordinal))
			if (File.Exists(file)) File.Delete(file);
		return (all, results.Sum(r => r.written), results.SelectMany(r => r.unknown).ToList());

		string NameOf(string path) => Path.GetRelativePath(root, path).Replace('\\', '/');

		static T In<T>(string file, Func<T> read)
		{
			try { return read(); }
			catch (FormatException ex) { throw new BrokenFileException(file, ex); }
		}
	}
}
