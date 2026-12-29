using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace LeXtudio.Translation;

/// <summary>
/// What the menus, windows and buttons of a program are called in a language, from the XLIFF files that the program is translated
/// with. A manual names them in bold, <c>**Tools &gt; Options**</c>, and has to use the words that the reader sees.
/// </summary>
public sealed class InterfaceNames
{
	readonly Dictionary<string, List<string>> names = new(StringComparer.Ordinal);

	/// <param name="xliffs">The program's files of the language.</param>
	public InterfaceNames(IEnumerable<XliffFile> xliffs)
	{
		foreach (var xliff in xliffs)
			foreach (var original in xliff.Originals) {
				var translations = xliff.TranslationsOf(original);
				foreach (var (name, source) in xliff.SourcesOf(original)) {
					// A sentence is no name.
					if (source.Length > 80 || source.Contains('\n')) continue;
					var key = Plain(source);
					if (key.Length == 0) continue;
					// The program shows the source where it has no translation.
					var shown = Plain(translations.GetValueOrDefault(name) ?? source);
					if (!names.TryGetValue(key, out var known)) names[key] = known = new();
					if (shown.Length > 0 && !known.Contains(shown)) known.Add(shown);
				}
			}
	}

	/// <summary>The files of a language in some folders; a folder or a file that is missing is left out.</summary>
	/// <exception cref="BrokenFileException">One is no XLIFF file.</exception>
	public static InterfaceNames Open(IEnumerable<string> folders, string sourceLanguage, string language)
		=> new(folders.Where(Directory.Exists).SelectMany(f => Directory.GetFiles(f, "*" + XliffFile.FileExtension)).Where(f => string.Equals(Path.GetFileNameWithoutExtension(f), language, StringComparison.OrdinalIgnoreCase)).Select(f => {
			try { return new XliffFile(File.ReadAllText(f), sourceLanguage, language); }
			catch (FormatException ex) { throw new BrokenFileException(f, ex); }
		}));

	static readonly Regex Bold = new(@"\*\*(?=\S)(.+?)(?<=\S)\*\*", RegexOptions.Compiled);
	static readonly Regex AddedKey = new(@"\s*\([&_]\w\)", RegexOptions.Compiled);
	static readonly Regex AccessKey = new(@"&(?=\w)", RegexOptions.Compiled);

	/// <summary>A name without its access key and what stands behind it.</summary>
	static string Plain(string text)
	{
		text = AccessKey.Replace(AddedKey.Replace(text, "").Replace("&&", "\0"), "").Replace('\0', '&');
		if (text.Count(c => c == '_') == 1) text = text.Replace("_", "");
		return text.Trim().TrimEnd('.', '…', ':', '：').TrimEnd();
	}

	/// <summary>The names of the program in a text, each with what the program shows in the language.</summary>
	public IReadOnlyList<(string Name, IReadOnlyList<string> Shown)> In(string text)
		=> Bold.Matches(text).SelectMany(m => m.Groups[1].Value.Split([" > ", " → "], StringSplitOptions.TrimEntries)).Select(Plain).Distinct(StringComparer.Ordinal)
			.Where(names.ContainsKey).Select(n => (n, (IReadOnlyList<string>)names[n])).ToList();

	/// <summary>The names in a text that its translation does not have as the program shows them.</summary>
	public IEnumerable<(string Name, IReadOnlyList<string> Shown)> Missing(string text, string translation)
		=> In(text).Where(n => !n.Shown.Any(s => translation.Contains(s, StringComparison.OrdinalIgnoreCase)));
}
