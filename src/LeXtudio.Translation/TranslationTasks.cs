using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace LeXtudio.Translation;

/// <summary>One text to translate, with what a translator or a translation program needs to know about it.</summary>
public sealed record TranslationTodo(string Source, string Name, string Text)
{
	/// <summary>What the source says about the text: a comment, or the kind of a text in a page.</summary>
	public string? Comment { get; init; }
	/// <summary>The translation that has to be checked, and the source it was made for when that is known.</summary>
	public string? Old { get; init; }
	public string? OldText { get; init; }
	/// <summary>The terms in the text and how they are translated.</summary>
	public IReadOnlyDictionary<string, string>? Terms { get; init; }
	/// <summary>What the menus, windows and buttons that the text names are called in the program; see <see cref="InterfaceNames"/>.</summary>
	public IReadOnlyDictionary<string, string>? Names { get; init; }
	/// <summary>The texts around it in the source.</summary>
	public string? Before { get; init; }
	public string? After { get; init; }
	/// <summary>A similar text that is translated.</summary>
	public string? Similar { get; init; }
	public string? SimilarTranslation { get; init; }
	/// <summary>To be filled in.</summary>
	public string Translation { get; init; } = "";
}

/// <summary>The file with the <see cref="TranslationTodo"/>s of a language.</summary>
public sealed record TranslationTodoList(string Language, IReadOnlyList<TranslationTodo> Entries)
{
	static readonly JsonSerializerOptions Options = new() {
		WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, PropertyNamingPolicy = JsonNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
	};

	public string ToText() => JsonSerializer.Serialize(this, Options) + "\n";

	/// <exception cref="FormatException">The text is no such file.</exception>
	public static TranslationTodoList Parse(string text)
	{
		try {
			if (JsonSerializer.Deserialize<TranslationTodoList>(text, Options) is { Language: not null, Entries: not null } list && list.Entries.All(e => e is { Source: not null, Name: not null, Text: not null })) return list;
		} catch (JsonException ex) {
			throw new FormatException(ex.Message, ex);
		}
		throw new FormatException("The file needs \"language\" and \"entries\", and each entry \"source\", \"name\" and \"text\".");
	}
}

/// <summary>
/// The work on a translation project without an editor: what is to be translated, writing it into the XLIFF file, how far a
/// language is, and taking over pages that were translated by hand. Only XLIFF files are written.
/// </summary>
public sealed class TranslationTasks
{
	readonly TranslationWorkspace workspace;
	readonly string root, output;

	/// <param name="root">The folder that has all sources, and <paramref name="output"/> that of the culture files; see <see cref="CultureFiles.OutputPath"/>.</param>
	public TranslationTasks(TranslationWorkspace workspace, string root, string output)
	{
		if (workspace.XliffFolder == null) throw new FormatException("The project has no " + TranslationWorkspace.XliffFolderProperty + ".");
		if (!workspace.BuildsCultureFiles) throw new ArgumentException("The build of the project has to write the culture files.", nameof(workspace));
		this.workspace = workspace;
		this.root = root;
		this.output = output;
	}

	/// <summary>The folders with the XLIFF files of the program that the texts are about.</summary>
	public IReadOnlyList<string> InterfaceFolders { get; init; } = [];
	InterfaceNames NamesFor(string language) => InterfaceNames.Open(InterfaceFolders, workspace.SourceLanguage, language);
	static string Remark((string Name, IReadOnlyList<string> Shown) name) => $"The program shows \"{name.Name}\" as \"{string.Join("\" or \"", name.Shown)}\"";

	/// <summary>One language with its files.</summary>
	sealed record Opened(string Language, XliffFile Xliff, TranslatorModel Model, TranslationGlossary Glossary, IReadOnlyDictionary<string, TranslationSource> Sources);

	Opened Open(string language)
	{
		var known = workspace.Languages.FirstOrDefault(l => string.Equals(l, language, StringComparison.OrdinalIgnoreCase))
			?? throw new FormatException("The project has no language \"" + language + "\". It has " + string.Join(", ", workspace.Languages) + ".");
		var path = workspace.XliffPathFor(known)!;
		XliffFile xliff;
		try { xliff = workspace.OpenXliff(known)!; }
		catch (FormatException ex) { throw new BrokenFileException(path, ex); }
		var files = workspace.Sources.Where(s => !workspace.IsExcluded(s, known)).Select(source => {
			try { return workspace.OpenFile(source, known, xliff); }
			catch (FormatException ex) when (ex is not BrokenFileException) { throw new BrokenFileException(source.Path, ex); }
		}).ToList();
		var model = new TranslatorModel();
		model.Load(files);
		model.Glossary = workspace.OpenTermbase().GlossaryFor(known);
		return new Opened(known, xliff, model, model.Glossary, workspace.Sources.ToDictionary(s => s.Name, StringComparer.Ordinal));
	}

	void Save(Opened opened, IEnumerable<TranslationFile> changed)
	{
		foreach (var file in changed) {
			file.MarkSaved(); // the build writes it
			opened.Xliff.Take(file, workspace.OriginalOf(opened.Sources[file.Name]), opened.Glossary);
		}
		if (opened.Xliff.IsDirty) TranslationWorkspace.Write(workspace.XliffPathFor(opened.Language)!, opened.Xliff.ToText());
	}

	/// <summary>The texts that have no translation or one that is to be checked, in the order of the sources.</summary>
	/// <param name="only">A part of the name of the sources that count; "" for all.</param>
	/// <param name="maximum">How many texts to return.</param>
	/// <returns>The texts, and how many there are without the maximum.</returns>
	public (TranslationTodoList List, int Count) Todo(string language, string only = "", int maximum = 200)
	{
		var opened = Open(language);
		var rows = opened.Model.AllRows.Where(r => !r.IsReadOnly).ToList();
		var wanted = rows.Select((row, index) => (row, index)).Where(r => r.row.State is TranslationState.Untranslated or TranslationState.Fuzzy && r.row.File.Name.Contains(only, StringComparison.OrdinalIgnoreCase)).ToList();
		var done = rows.Where(r => r.State == TranslationState.Translated).Select(r => (Row: r, Words: MarkdownKeys.WordsOf(r.Source))).Where(r => r.Words.Count > 1).ToList();
		var interfaceNames = NamesFor(opened.Language);
		var entries = wanted.Take(maximum).AsParallel().AsOrdered().Select(w => {
			var (row, index) = w;
			var words = MarkdownKeys.WordsOf(row.Source);
			var similar = done.Select(d => (d.Row, Likeness: MarkdownKeys.LikenessOf(words, d.Words))).Where(d => d.Likeness >= 0.6).DefaultIfEmpty().MaxBy(d => d.Likeness).Row;
			var isOld = row.State == TranslationState.Fuzzy;
			var terms = row.Terms.Where(t => t.Suggested.Count > 0).DistinctBy(t => t.Source).ToDictionary(t => t.Source, t => string.Join(" | ", t.Suggested) + (t.Avoided.Count == 0 ? "" : " (not: " + string.Join(", ", t.Avoided) + ")"));
			var names = interfaceNames.In(row.Source).ToDictionary(n => n.Name, n => string.Join(" | ", n.Shown));
			return new TranslationTodo(row.File.Name, row.Context, row.Source) {
				Comment = NullIfEmpty(row.ExtractedComment), Old = isOld ? row.Translation : null,
				OldText = isOld ? NullIfEmpty(row.File.Reviews?.Find(row.Context, row.Translation)?.PreviousSource ?? "") : null,
				Terms = terms.Count == 0 ? null : terms, Names = names.Count == 0 ? null : names, Before = Neighbour(index - 1, row), After = Neighbour(index + 1, row), Similar = similar?.Source, SimilarTranslation = similar?.Translation
			};
		}).ToList();
		return (new TranslationTodoList(opened.Language, entries), wanted.Count);

		string? Neighbour(int index, TranslatorRow row) => index >= 0 && index < rows.Count && rows[index].File == row.File ? rows[index].Source : null;
		static string? NullIfEmpty(string text) => text.Length == 0 ? null : text;
	}

	/// <summary>Writes translations into the XLIFF file.</summary>
	/// <param name="origin">Who or what made them; null when only letters were repaired, so that the translation stays that of who made and checked it.</param>
	/// <returns>How many were written, and what was refused or is to be looked at.</returns>
	public (int Written, IReadOnlyList<string> Refused, IReadOnlyList<string> Remarks) Apply(TranslationTodoList list, TranslationOrigin? origin)
	{
		var opened = Open(list.Language);
		var rows = opened.Model.AllRows.Where(r => !r.IsReadOnly).ToDictionary(r => (r.File.Name, r.Context));
		var changed = new HashSet<TranslationFile>();
		List<string> refused = [], remarks = [];
		var interfaceNames = NamesFor(opened.Language);
		var written = 0;
		foreach (var entry in list.Entries.Where(e => !string.IsNullOrEmpty(e.Translation))) {
			var place = entry.Source + ", " + entry.Name + ": ";
			if (!rows.TryGetValue((entry.Source, entry.Name), out var row)) {
				refused.Add(place + "The project has no such text.");
				continue;
			}
			if (row.Source.Replace("\r\n", "\n") != entry.Text.Replace("\r\n", "\n")) {
				refused.Add(place + "The text has changed since the list was made.");
				continue;
			}
			var problems = opened.Model.CheckText(row.File, row.Source, entry.Translation);
			if (problems.FirstOrDefault(p => p.IsError) is { } error) {
				refused.Add(place + error.Kind + " " + error.Detail);
				continue;
			}
			if (origin == null && row.Translation.Length == 0) {
				refused.Add(place + "It has no translation yet, so it needs to be said who made this one.");
				continue;
			}
			remarks.AddRange(problems.Select(p => place + p.Kind + " " + p.Detail));
			remarks.AddRange(interfaceNames.Missing(row.Source, entry.Translation).Select(n => place + Remark(n)));
			Set(row, entry.Translation, origin);
			changed.Add(row.File);
			written++;
		}
		Save(opened, changed);
		return (written, refused, remarks);
	}

	static void Set(TranslatorRow row, string translation, TranslationOrigin? origin)
	{
		var reviews = row.File.Reviews!;
		var old = reviews.Find(row.Context, row.Entry.MsgStr);
		var isFuzzy = origin == null && row.State == TranslationState.Fuzzy;
		row.Entry.MsgStr = translation;
		reviews.Set(row.Context, row.Entry.MsgId, translation, isFuzzy, [], origin ?? old?.Origin, origin == null && old != null ? old.Level : ReviewLevel.None, origin == null && old != null ? old.Reviewer : "");
		row.File.IsDirty = true;
	}

	/// <summary>Takes over the translated pages that are in the output folder, for the texts that have no translation yet.</summary>
	/// <returns>How many texts were taken over, and the parts of pages that are not built like the source.</returns>
	public (int Written, IReadOnlyList<string> Skipped) Import(string language, TranslationOrigin origin)
	{
		var opened = Open(language);
		var changed = new HashSet<TranslationFile>();
		var skipped = new List<string>();
		var written = 0;
		foreach (var file in opened.Model.Files) {
			if (file.Format is not MarkdownFormat format) continue;
			var source = opened.Sources[file.Name];
			var path = CultureFiles.OutputPath(source, opened.Language, root, output);
			if (!File.Exists(path)) continue;
			var links = new MarkdownLinks(root, output, opened.Language, Path.GetRelativePath(root, source.Path), _ => false);
			var different = new List<string>();
			var texts = MarkdownImport.Match(format.Page, new MarkdownPage(File.ReadAllText(path)), different);
			skipped.AddRange(different.Select(place => file.Name + ", " + place));
			var rows = opened.Model.AllRows.Where(r => r.File == file).ToDictionary(r => r.Context, StringComparer.Ordinal);
			for (var i = 0; i < format.Keys.Count; i++) {
				if (!texts.TryGetValue(format.Page.Blocks[i], out var text) || text.Length == 0 || !rows.TryGetValue(format.Keys[i], out var row) || row.Translation.Length > 0) continue;
				Set(row, MarkdownPage.WithLinks(text, links.ToSource), origin);
				changed.Add(file);
				written++;
			}
		}
		Save(opened, changed);
		return (written, skipped);
	}

	/// <summary>The translations that name a menu, a window or a button otherwise than the program does, one line for each name.</summary>
	public IReadOnlyList<string> CheckNames(string language, string only = "")
	{
		var opened = Open(language);
		var names = NamesFor(opened.Language);
		return opened.Model.AllRows.Where(r => !r.IsReadOnly && r.Translation.Length > 0 && r.File.Name.Contains(only, StringComparison.OrdinalIgnoreCase))
			.SelectMany(r => names.Missing(r.Source, r.Translation).Select(n => $"{r.File.Name}, {r.Context}: {Remark(n)}: {r.Translation}")).ToList();
	}

	/// <summary>How far the languages are, one line for each; for one language also its sources that are not done.</summary>
	public IReadOnlyList<string> Status(string language = "")
	{
		var lines = new List<string>();
		foreach (var name in language.Length > 0 ? [language] : workspace.Languages) {
			var opened = Open(name);
			var model = opened.Model;
			var pages = model.Files.Where(f => f.Format is MarkdownFormat).ToList();
			var unwritten = pages.Where(p => !CultureFiles.IsWritten(workspace, p)).ToHashSet();
			lines.Add($"{opened.Language}: {model.TranslatedCount} of {model.Total} translated, {model.FuzzyCount} to check, {model.UntranslatedCount} missing, {model.ReviewedCount} reviewed"
				+ (pages.Count == 0 ? "" : $"; {pages.Count - unwritten.Count} of {pages.Count} pages are written"));
			if (language.Length == 0) continue;
			foreach (var file in model.AllRows.Where(r => r.State != TranslationState.Obsolete).GroupBy(r => r.File)) {
				int all = file.Count(), check = file.Count(r => r.State == TranslationState.Fuzzy), missing = file.Count(r => r.State == TranslationState.Untranslated);
				if (check + missing > 0) lines.Add($"  {file.Key.Name}: {missing} missing, {check} to check, of {all}" + (unwritten.Contains(file.Key) ? "; not written" : ""));
			}
		}
		return lines;
	}
}
