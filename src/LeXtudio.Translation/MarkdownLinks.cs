using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace LeXtudio.Translation;

/// <summary>
/// The links of a translated page. The pages of a language are in a folder of their own, <c>de/manual/debugging.md</c> for
/// <c>manual/debugging.md</c>, so a link leads to the page there when it is written, and else to the one it was made from.
/// </summary>
/// <param name="root">The folder of the pages that are translated.</param>
/// <param name="output">The folder of the languages' folders.</param>
/// <param name="page">The path of the page below <paramref name="root"/>.</param>
/// <param name="isWritten">Whether a page, by its path below the root, is written in the language.</param>
public sealed class MarkdownLinks(string root, string output, string language, string page, Func<string, bool> isWritten)
{
	/// <summary>The folder with the pages of a language.</summary>
	public static string FolderOf(string language) => language.ToLowerInvariant();

	readonly string site = "/" + FolderOf(language);
	readonly string languageRoot = Path.Combine(output, FolderOf(language));
	readonly string folder = Path.GetDirectoryName(page) ?? "";
	static readonly Regex Outside = new(@"^(?:[A-Za-z][A-Za-z0-9+.-]*:|//|#|\?)", RegexOptions.Compiled);

	/// <summary>A link of the page as the translated page has it.</summary>
	public string ToTranslated(string link)
	{
		if (Outside.IsMatch(link)) return link;
		var (path, rest) = Split(link);
		if (path.StartsWith('/')) return !IsOfLanguage(path) && Pages(path.Trim('/')).Any(isWritten) ? site + path + rest : link;
		var target = Path.GetFullPath(Path.Combine(root, folder, path));
		if (RelativeTo(root, target) is not { } inRoot) return link;
		if (Pages(inRoot).Any(isWritten) || Exists(Path.Combine(languageRoot, inRoot), false) || !Exists(target, true)) return link;
		return Relative(Path.Combine(languageRoot, folder), target, path) + rest;
	}

	/// <summary>A link of the translated page as the page has it.</summary>
	public string ToSource(string link)
	{
		if (Outside.IsMatch(link)) return link;
		var (path, rest) = Split(link);
		if (path.StartsWith('/')) return !IsOfLanguage(path) ? link : (path.Length <= site.Length ? "/" : path[site.Length..]) + rest;
		var target = Path.GetFullPath(Path.Combine(languageRoot, folder, path));
		return RelativeTo(languageRoot, target) != null || RelativeTo(root, target) == null ? link : Relative(Path.Combine(root, folder), target, path) + rest;
	}

	bool IsOfLanguage(string path) => path.StartsWith(site, StringComparison.OrdinalIgnoreCase) && (path.Length == site.Length || path[site.Length] == '/');

	static (string Path, string Suffix) Split(string link)
	{
		var end = link.IndexOfAny(['#', '?']);
		return end < 0 ? (link, "") : (link[..end], link[end..]);
	}

	/// <summary>The pages that an address may mean.</summary>
	static IEnumerable<string> Pages(string path)
	{
		path = path.TrimEnd('/');
		if (MarkdownPage.IsPage(path)) return [path];
		if (path.EndsWith(".html", StringComparison.OrdinalIgnoreCase)) path = path[..^5];
		return path.Length == 0 ? ["index.md", "README.md"] : [path + ".md", path + "/index.md", path + "/README.md"];
	}

	static bool Exists(string path, bool orPage) => File.Exists(path) || orPage && (Directory.Exists(path) || Pages(path).Any(File.Exists));

	static string? RelativeTo(string folder, string path)
	{
		var relative = Path.GetRelativePath(folder, path).Replace('\\', '/');
		return relative == "." ? "" : relative == ".." || relative.StartsWith("../", StringComparison.Ordinal) || Path.IsPathRooted(relative) ? null : relative;
	}

	static string Relative(string from, string to, string old)
	{
		var relative = Path.GetRelativePath(from, to).Replace('\\', '/');
		if (old.StartsWith("./", StringComparison.Ordinal) && !relative.StartsWith('.')) relative = "./" + relative;
		return old.EndsWith('/') && !relative.EndsWith('/') ? relative + "/" : relative;
	}
}
