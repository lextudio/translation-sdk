using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace LeXtudio.Translation;

/// <summary>A neutral resource file of a translation project, and what the view calls it.</summary>
public sealed record TranslationSource(string Path, string Name)
{
	/// <summary>The culture file for a language, whether it exists or not. The casing of an existing one counts.</summary>
	public string FileFor(string language)
	{
		var folder = System.IO.Path.GetDirectoryName(Path)!;
		// A page is only written by the build, which has its own place for it: this is a name.
		if (MarkdownPage.IsPage(Path)) return System.IO.Path.Combine(folder, System.IO.Path.GetFileNameWithoutExtension(Path) + "." + language + MarkdownPage.FileExtension);
		if (JsonStringsFormat.IsStringsFile(Path)) {
			var name = System.IO.Path.GetFileName(Path);
			var existing = Directory.Exists(folder) ? Directory.EnumerateDirectories(folder).FirstOrDefault(d => string.Equals(System.IO.Path.GetFileName(d), language, StringComparison.OrdinalIgnoreCase)) : null;
			return System.IO.Path.Combine(existing ?? System.IO.Path.Combine(folder, language), name);
		}
		var file = System.IO.Path.GetFileNameWithoutExtension(Path) + "." + language + ".resx";
		return Directory.Exists(folder) && Directory.EnumerateFiles(folder, "*.resx").FirstOrDefault(f => string.Equals(System.IO.Path.GetFileName(f), file, StringComparison.OrdinalIgnoreCase)) is { } resx
			? resx : System.IO.Path.Combine(folder, file);
	}
}

/// <summary>A translation project that another one refers to, as a project or as a package: its terms are used, its texts are not.</summary>
public sealed record TranslationReference(string TermbasePath, string Languages = "")
{
	/// <summary>The name of its terms in an <see cref="XliffFile"/>.</summary>
	public string Name => Path.GetFileNameWithoutExtension(TermbasePath);
}

/// <summary>How far one source file is, over all languages.</summary>
public sealed record SourceProgress(string Name, string Path, int Entries, int Percent, string Incomplete, string Error);

/// <summary>
/// What a translation project (<c>.transproj</c>) says: the neutral files, the languages and the termbase. The files of one
/// language are one <see cref="TranslatorModel"/>, so that they are listed, searched and checked together, and each is saved
/// where it is. Pure: the caller gives it what MSBuild evaluated.
/// </summary>
public sealed class TranslationWorkspace
{
	/// <summary>The item type of the neutral files, and the properties of the project.</summary>
	public const string SourceItem = "TranslationSource", LanguagesProperty = "Languages", SourceLanguageProperty = "SourceLanguage", TermbaseProperty = "Termbase", XliffFolderProperty = "XliffFolder";
	/// <summary>The item type of the <see cref="References"/>: the path of a TBX file, with the languages as metadata.</summary>
	public const string ReferenceItem = "TranslationReference";
	public const string ProjectExtension = ".transproj";

	public TranslationWorkspace(string projectFile, IEnumerable<string> sources, string? languages, string? termbase, string? sourceLanguage = null, string? xliffFolder = null, IEnumerable<TranslationReference>? references = null)
	{
		// The same one may come as a project and as a package of another reference.
		References = (references ?? []).DistinctBy(r => r.Name, StringComparer.OrdinalIgnoreCase).ToList();
		ProjectFile = projectFile;
		SourceLanguage = string.IsNullOrWhiteSpace(sourceLanguage) ? "en" : sourceLanguage.Trim();
		var folder = Path.GetDirectoryName(projectFile) ?? "";
		// A pattern may also find the culture files.
		var files = sources.Select(s => Path.GetFullPath(Path.Combine(folder, s.Replace('\\', Path.DirectorySeparatorChar)))).Where(f => ResourceFormat.CultureOf(f) == null)
			.Where(f => JsonStringsFormat.IsStringsFile(f) || MarkdownPage.IsPage(f) || string.Equals(Path.GetExtension(f), ".resx", StringComparison.OrdinalIgnoreCase))
			.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
		var names = files.Select(f => MarkdownPage.IsPage(f) ? PageNameOf(Path.GetRelativePath(folder, f)) : NameOf(f)).ToList();
		Sources = files.Select((f, i) => new TranslationSource(f, names.Count(n => string.Equals(n, names[i], StringComparison.OrdinalIgnoreCase)) == 1 ? names[i] : Path.GetRelativePath(folder, f).Replace('\\', '/')))
			.OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase).ToList();
		var listed = Split(languages ?? "").Distinct(StringComparer.OrdinalIgnoreCase).ToList();
		if (listed.Count == 0) listed = References.SelectMany(r => Split(r.Languages)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
		Languages = listed.Count > 0 ? listed : Sources.SelectMany(LanguagesOf).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(l => l, StringComparer.OrdinalIgnoreCase).ToList();
		TermbasePath = Path.GetFullPath(Path.Combine(folder, string.IsNullOrWhiteSpace(termbase) ? Path.GetFileNameWithoutExtension(projectFile) + Termbase.FileExtension : termbase.Trim().Replace('\\', Path.DirectorySeparatorChar)));
		XliffFolder = string.IsNullOrWhiteSpace(xliffFolder) ? null : Path.GetFullPath(Path.Combine(folder, xliffFolder.Trim().Replace('\\', Path.DirectorySeparatorChar)));

		static string[] Split(string list) => list.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
	}

	/// <summary>The projects whose terms are used too, the first before the next.</summary>
	public IReadOnlyList<TranslationReference> References { get; }

	/// <summary>The termbases of the <see cref="References"/>.</summary>
	/// <exception cref="BrokenFileException">One is no TBX file.</exception>
	public IReadOnlyList<ReferencedTermbase> OpenReferences() => References.Select(r => {
		try { return new ReferencedTermbase(r.Name, new Termbase(File.ReadAllText(r.TermbasePath), SourceLanguage)); }
		catch (FormatException ex) { throw new BrokenFileException(r.TermbasePath, ex); }
	}).ToList();

	/// <summary>Where the <see cref="XliffFile"/>s are, one for each language; null when the project keeps none.</summary>
	public string? XliffFolder { get; }
	public string? XliffPathFor(string language) => XliffFolder == null ? null : Path.Combine(XliffFolder, language + XliffFile.FileExtension);

	/// <summary>The property that is true in a project of the translation SDK.</summary>
	public const string SdkProperty = "UsingLeXtudioTranslationSdk";

	/// <summary>
	/// Whether the build writes the culture files (<see cref="CultureFiles"/>). The XLIFF files are then the only place of the
	/// translations: a culture file beside its neutral file is neither read nor written.
	/// </summary>
	public bool BuildsCultureFiles { get => buildsCultureFiles && XliffFolder != null; init => buildsCultureFiles = value; }
	readonly bool buildsCultureFiles;

	/// <summary>The languages, separated by semicolons, that the build does not write a source in, by its path: they have a file of their own that is made by hand.</summary>
	public IEnumerable<(string Path, string Languages)> Exclusions { init => excluded = value.SelectMany(e => e.Languages.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries), (e, l) => FullPathOf(e.Path) + "|" + l).ToHashSet(StringComparer.OrdinalIgnoreCase); }
	readonly HashSet<string> excluded = [];
	public bool IsExcluded(TranslationSource source, string language) => excluded.Contains(source.Path + "|" + language);

	/// <summary>Pages that another tool writes in every language. They are no sources, but links lead to them.</summary>
	public IEnumerable<string> OtherPages { get => otherPages; init => otherPages = value.Select(FullPathOf).ToList(); }
	readonly IReadOnlyList<string> otherPages = [];
	string FullPathOf(string path) => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(ProjectFile) ?? "", path.Replace('\\', Path.DirectorySeparatorChar)));

	/// <summary>How an <see cref="XliffFile"/> names a neutral file.</summary>
	public string OriginalOf(TranslationSource source) => Path.GetRelativePath(XliffFolder!, source.Path).Replace('\\', '/');

	/// <summary>The XLIFF file of a language; null when the project keeps none. It has all that is in the file, also the <see cref="TextsWithoutSource"/>.</summary>
	/// <param name="text">Its text when it is not the one on disk.</param>
	/// <exception cref="FormatException">It is no XLIFF 2 file.</exception>
	public XliffFile? OpenXliff(string language, string? text = null)
	{
		if (XliffPathFor(language) is not { } path) return null;
		return new XliffFile(text ?? ReadIfExists(path), SourceLanguage, language) { TermbaseReference = Path.GetRelativePath(XliffFolder!, TermbasePath).Replace('\\', '/') };
	}

	/// <summary>
	/// The neutral files that an <see cref="XliffFile"/> has texts of and the project does not have, by the names in that file. One may
	/// only be missing here, as in a partial checkout, so the translations stay until <see cref="XliffFile.Keep"/> is called.
	/// </summary>
	public IReadOnlyList<string> TextsWithoutSource(XliffFile xliff) => xliff.Originals.Except(Sources.Select(OriginalOf), StringComparer.Ordinal).ToList();

	/// <summary>A warning for each of the <see cref="TextsWithoutSource"/>.</summary>
	public IReadOnlyList<ReadError> WarningsFor(XliffFile xliff) => TextsWithoutSource(xliff).Select(original => new ReadError(original, "The project does not have this source. Its translations stay in the XLIFF file.")).ToList();

	/// <summary>The file of one source in a language, together with what the XLIFF file has of it.</summary>
	/// <param name="text">The culture file's text when it is not the one on disk; without meaning when the build writes it.</param>
	public TranslationFile OpenFile(TranslationSource source, string language, XliffFile? xliff, XliffChanges? changes = null, string? text = null, TranslationOrigin? origin = null)
	{
		if (xliff == null) return OpenFile(source, language, text);
		var reviews = new TranslationReviews { KeepsOrigins = true };
		var isPage = MarkdownPage.IsPage(source.Path);
		var file = isPage ? OpenPage(source, language, xliff, reviews) : OpenFile(source, language, BuildsCultureFiles ? "" : text, reviews);
		if (BuildsCultureFiles || isPage) {
			var translations = xliff.TranslationsOf(OriginalOf(source));
			foreach (var entry in file.Catalog.Entries) entry.MsgStr = translations.GetValueOrDefault(entry.Context ?? "") ?? "";
		}
		var found = xliff.Merge(file, OriginalOf(source), origin);
		changes?.Add(found);
		return file;
	}

	/// <summary>
	/// Brings the XLIFF file of a language and the files the program reads together, and writes those that change. A file that
	/// cannot be read is left alone and named in <paramref name="errors"/>, and so is one that only the XLIFF file knows.
	/// </summary>
	/// <param name="writesProgramFiles">Whether translations that were changed in the XLIFF file are written into the program files.</param>
	/// <param name="origin">Who made the translations that the XLIFF file has not seen.</param>
	/// <returns>What was different, and the program files that were written.</returns>
	/// <exception cref="FormatException">The XLIFF file is broken.</exception>
	public (XliffChanges Changes, IReadOnlyList<string> Written) Synchronize(string language, Termbase? termbase, bool writesProgramFiles, ICollection<ReadError> errors, TranslationOrigin? origin = null)
	{
		var changes = new XliffChanges();
		var written = new List<string>();
		if (OpenXliff(language) is not { } xliff) return (changes, written);
		foreach (var warning in WarningsFor(xliff)) errors.Add(warning);
		var glossary = termbase?.GlossaryFor(language);
		foreach (var source in Sources) {
			TranslationFile file;
			try { file = OpenFile(source, language, xliff, changes, origin: origin); }
			catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException) {
				errors.Add(new ReadError(source.Name, ex.Message));
				continue;
			}
			if (file.IsDirty && writesProgramFiles) {
				Write(file.Path, file.ToText());
				file.MarkSaved();
				written.Add(file.Path);
			}
			xliff.Take(file, OriginalOf(source), glossary);
		}
		if (xliff.IsDirty) Write(XliffPathFor(language)!, xliff.ToText());
		return (changes, written);
	}

	/// <summary>How much of a page must be translated, in percent, before it is written: a reader is better off with the page in one language than with half of it.</summary>
	public int PageMinimum { get; init; } = 80;

	TranslationFile OpenPage(TranslationSource source, string language, XliffFile xliff, TranslationReviews reviews)
	{
		var text = File.ReadAllText(source.Path);
		return new TranslationFile(source.FileFor(language), source.Name, new MarkdownFormat(text, KeysOf(source, text, xliff), language, reviews), "");
	}

	/// <summary>The keys of a page's texts. They are the same in all languages, so they are looked for in the XLIFF files of all.</summary>
	/// <param name="xliff">One that is not saved yet.</param>
	internal IReadOnlyList<string> KeysOf(TranslationSource source, string text, XliffFile? xliff = null)
	{
		var original = OriginalOf(source);
		var texts = KnownTexts().SelectMany(f => f[original]);
		if (xliff != null) texts = texts.Concat(xliff.SourcesOf(original));
		return MarkdownKeys.Assign(new MarkdownPage(text), texts);
	}

	readonly Lock knownLock = new();
	readonly SortedDictionary<string, (DateTime Time, long Length, ILookup<string, (string, string)> Texts)> known = new(StringComparer.Ordinal);

	/// <summary>The keys and sources of each XLIFF file by the names of the program files; one is read again when it was written.</summary>
	List<ILookup<string, (string Key, string Text)>> KnownTexts()
	{
		lock (knownLock) {
			var files = Directory.Exists(XliffFolder) ? new DirectoryInfo(XliffFolder).GetFiles("*" + XliffFile.FileExtension) : [];
			foreach (var gone in known.Keys.Except(files.Select(f => f.Name), StringComparer.Ordinal).ToList()) known.Remove(gone);
			foreach (var file in files) {
				if (known.TryGetValue(file.Name, out var old) && old.Time == file.LastWriteTimeUtc && old.Length == file.Length) continue;
				try {
					var xliff = new XliffFile(File.ReadAllText(file.FullName), SourceLanguage, Path.GetFileNameWithoutExtension(file.Name));
					known[file.Name] = (file.LastWriteTimeUtc, file.Length, xliff.Originals.Where(MarkdownPage.IsPage).SelectMany(o => xliff.SourcesOf(o).Select(s => (o, s))).ToLookup(s => s.o, s => s.s, StringComparer.Ordinal));
				} catch (FormatException ex) {
					throw new BrokenFileException(file.FullName, ex);
				}
			}
			return known.Values.Select(k => k.Texts).ToList();
		}
	}

	/// <summary>Writes a text, with the byte order mark the file has.</summary>
	internal static void Write(string path, string text)
	{
		var mark = false;
		if (File.Exists(path)) {
			using var stream = File.OpenRead(path);
			mark = stream.ReadByte() == 0xEF && stream.ReadByte() == 0xBB && stream.ReadByte() == 0xBF;
		} else {
			Directory.CreateDirectory(Path.GetDirectoryName(path)!);
		}
		File.WriteAllText(path, text, new UTF8Encoding(mark));
	}

	public string ProjectFile { get; }
	public string Name => Path.GetFileNameWithoutExtension(ProjectFile);
	public string SourceLanguage { get; }
	public IReadOnlyList<TranslationSource> Sources { get; }
	/// <summary>The languages the project names, or those of its references, or those its files have.</summary>
	public IReadOnlyList<string> Languages { get; }
	public string TermbasePath { get; }

	static readonly HashSet<string> CommonFolders = new(StringComparer.OrdinalIgnoreCase) { "src", "source", "project", "properties", "resources" };

	/// <summary>A <c>.resx</c> by its own name; a <c>string-resources.json</c>, which are all called so, by the add-in's folder.</summary>
	static string NameOf(string path)
	{
		if (!JsonStringsFormat.IsStringsFile(path)) return Path.GetFileNameWithoutExtension(path);
		var folders = (Path.GetDirectoryName(path) ?? "").Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
		return folders.LastOrDefault(f => f.Length > 0 && f[0] != '.' && !CommonFolders.Contains(f)) ?? path;
	}

	/// <summary>A page by its path, without the way up to its folder.</summary>
	static string PageNameOf(string relative) => string.Join("/", relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).SkipWhile(p => p == ".."));

	static IEnumerable<string> LanguagesOf(TranslationSource source)
	{
		if (MarkdownPage.IsPage(source.Path)) return [];
		var folder = Path.GetDirectoryName(source.Path)!;
		if (!Directory.Exists(folder)) return [];
		return JsonStringsFormat.IsStringsFile(source.Path)
			? Directory.EnumerateDirectories(folder).Select(d => Path.Combine(d, Path.GetFileName(source.Path))).Where(File.Exists).Select(f => JsonStringsFormat.CultureOf(f)).OfType<string>()
			: Directory.EnumerateFiles(folder, "*.resx").Where(f => ResxFormat.CultureOf(f) != null && string.Equals(ResxFormat.NeutralPathOf(f), source.Path, StringComparison.OrdinalIgnoreCase)).Select(f => ResxFormat.CultureOf(f)!);
	}

	/// <summary>What of a language could not be read, by the file's name.</summary>
	public sealed record ReadError(string Name, string Message);

	/// <summary>The file of one source in a language. One that is missing is empty, so that its entries can be translated.</summary>
	/// <param name="text">The culture file's text when it is not the one on disk.</param>
	/// <param name="reviews">The review state when it is not the one on disk.</param>
	/// <exception cref="IOException">A file cannot be read.</exception>
	/// <exception cref="FormatException">A file is broken; shown without its texts it would be saved without them.</exception>
	public static TranslationFile OpenFile(TranslationSource source, string language, string? text = null, TranslationReviews? reviews = null)
	{
		if (MarkdownPage.IsPage(source.Path)) throw new FormatException("A Markdown page is translated in an XLIFF file. Set " + XliffFolderProperty + ".");
		var path = source.FileFor(language);
		var neutral = File.ReadAllText(source.Path);
		text ??= ReadIfExists(path);
		if (JsonStringsFormat.IsStringsFile(path)) {
			if (JsonStringsFormat.ErrorOf(neutral) is { Length: > 0 } neutralError) throw new FormatException(neutralError);
			if (JsonStringsFormat.ErrorOf(text) is { Length: > 0 } error) throw new FormatException(error);
		} else if (text.Length > 0) {
			ResxFormat.ThrowIfBroken(text);
		}
		reviews ??= TranslationReviews.Parse(ReadIfExists(path + TranslationReviews.FileExtension));
		var own = ReadIfExists(path + TranslationGlossary.FileExtension);
		return new TranslationFile(path, source.Name, ResourceFormat.For(path, neutral, language, reviews), text) { Glossary = own.Length == 0 ? null : new TranslationGlossary(own) };
	}

	static string ReadIfExists(string file) => File.Exists(file) ? File.ReadAllText(file) : "";

	/// <summary>The termbase as it is on disk; an empty one when there is none yet.</summary>
	/// <exception cref="BrokenFileException">It is no TBX file, or one that the project refers to is none.</exception>
	public Termbase OpenTermbase()
	{
		try { return new(ReadIfExists(TermbasePath), SourceLanguage) { References = OpenReferences() }; }
		catch (FormatException ex) when (ex is not BrokenFileException) { throw new BrokenFileException(TermbasePath, ex); }
	}

	/// <summary>Reads all files of a language. A file that cannot be read is left out and named in <paramref name="errors"/>.</summary>
	public TranslatorModel Open(string language, Termbase? termbase, ICollection<ReadError> errors)
	{
		var files = new List<TranslationFile>();
		XliffFile? xliff = null;
		try { xliff = OpenXliff(language); }
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException) { errors.Add(new ReadError(Path.GetFileName(XliffPathFor(language)!), ex.Message)); }
		if (xliff != null) foreach (var warning in WarningsFor(xliff)) errors.Add(warning);
		foreach (var source in Sources) {
			try { files.Add(OpenFile(source, language, xliff)); }
			catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException) { errors.Add(new ReadError(source.Name, ex.Message)); }
		}
		var model = new TranslatorModel();
		model.Load(files);
		if (termbase != null) model.Glossary = termbase.GlossaryFor(language);
		return model;
	}

	/// <summary>The progress of every language and of every source file.</summary>
	public (IReadOnlyList<LanguageProgress> Languages, IReadOnlyList<SourceProgress> Sources) Progress(CancellationToken cancellationToken = default)
	{
		Termbase? termbase = null;
		try { termbase = OpenTermbase(); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException) { } // the view of a language says so
		var read = Languages.AsParallel().AsOrdered().WithCancellation(cancellationToken).Select(language => {
			var errors = new List<ReadError>();
			var model = Open(language, termbase, errors);
			var progress = new LanguageProgress(ProjectFile, language, model.Total, model.TranslatedCount, model.UntranslatedCount, model.FuzzyCount, model.ProblemCount,
				string.Join("  ", errors.Select(e => e.Name + ": " + e.Message))) { Reviewed = model.HasOrigins ? model.ReviewedCount : null };
			var bySource = model.AllRows.Where(r => r.State != TranslationState.Obsolete).GroupBy(r => r.File.Name).ToDictionary(g => g.Key, g => (Total: g.Count(), Done: g.Count(r => r.State == TranslationState.Translated)));
			return (Language: language, Progress: progress, BySource: bySource, Errors: errors);
		}).ToList();
		var sources = Sources.Select(source => {
			var counts = read.Select(r => (r.Language, Count: r.BySource.GetValueOrDefault(source.Name))).ToList();
			int total = counts.Sum(c => c.Count.Total), done = counts.Sum(c => c.Count.Done);
			return new SourceProgress(source.Name, source.Path, counts.Select(c => c.Count.Total).DefaultIfEmpty().Max(), total == 0 ? 100 : (int)(100L * done / total),
				string.Join(", ", counts.Where(c => c.Count.Done < c.Count.Total).Select(c => c.Language)), string.Join("  ", read.SelectMany(r => r.Errors.Where(e => e.Name == source.Name)).Select(e => e.Message).Distinct()));
		}).ToList();
		return (read.Select(r => r.Progress).ToList(), sources);
	}
}
